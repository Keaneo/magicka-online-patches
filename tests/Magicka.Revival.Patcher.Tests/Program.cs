using System;
using System.IO;
using System.Linq;
using Magicka.Revival.Patcher;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    private static int assertions;
    private static int Main(string[] args)
    {
        string directory = Path.Combine(Path.GetTempPath(), "magicka-revival-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string unknown = Path.Combine(directory, "unknown.exe"); File.WriteAllText(unknown, "Owned test fixture");
            string hash = RevivalPatcher.Hash(unknown);
            Reject(() => RevivalPatcher.PatchFiles(unknown, "missing.dll", unknown));
            Reject(() => RevivalPatcher.PatchFiles(unknown, "missing.dll", Path.Combine(directory, "new.exe")));
            Check(RevivalPatcher.Hash(unknown) == hash && !File.Exists(Path.Combine(directory, "new.exe")), "unsupported input untouched");
            string exists = Path.Combine(directory, "exists.exe"); File.WriteAllText(exists, "keep me");
            Reject(() => RevivalPatcher.PatchFiles(unknown, "missing.dll", exists));
            Check(File.ReadAllText(exists) == "keep me", "existing output untouched");
            if (args.Length == 2)
            {
                string runtimeHash = RevivalPatcher.Hash(args[1]), inputHash = RevivalPatcher.Hash(args[0]);
                string output = Path.Combine(directory, "Magicka.exe");
                PatchReport report = RevivalPatcher.PatchFiles(args[0], args[1], output);
                Check(!report.GameplayValidated && report.Kind == "Magicka.Revival.Experimental", "experimental manifest");
                Check(report.InputSha256 == inputHash && report.RuntimeSha256 == runtimeHash && report.OutputSha256 == RevivalPatcher.Hash(output), "output and input hashes");
                Check(RevivalPatcher.Hash(args[0]) == inputHash && RevivalPatcher.Hash(args[1]) == runtimeHash, "real inputs unchanged");
                Check(report.Hooks.Length >= 8 && report.Hooks.Distinct().Count() == report.Hooks.Length, "distinct semantic hooks");
                using AssemblyDefinition game = AssemblyDefinition.ReadAssembly(output);
                ModuleDefinition module = game.MainModule;
                Check(module.Runtime == TargetRuntime.Net_2_0 && module.Architecture == TargetArchitecture.I386, "CLR2 and native architecture");
                Check(!module.AssemblyReferences.Any(r => r.Name.StartsWith("Magicka.Endless", StringComparison.Ordinal) || r.Name == "System.Private.CoreLib"), "standalone runtime");
                foreach (string role in new[] { "Server", "Client" })
                {
                    TypeDefinition type = module.GetType("Magicka.Network.Network" + role);
                    MethodDefinition receive = type.Methods.Single(m => m.Name == "ReadMessage");
                    Instruction policy = receive.Body.Instructions.Single(i => IsCall(i, "NetworkActionGuard", "AllowIncomingAction"));
                    Check(policy.Previous.Operand is FieldReference time && time.Name == "TimeStamp" && time.FieldType.FullName == "System.Double", role + " timestamp argument");
                    Check(policy.Next.OpCode == OpCodes.Brtrue && policy.Next.Next.OpCode == (role == "Server" ? OpCodes.Leave : OpCodes.Ret), role + " denial exits native dispatch");
                    Instruction resume = (Instruction)policy.Next.Operand;
                    Check(resume.OpCode == OpCodes.Nop && resume.Next.Next.Next.Operand is MethodReference nativeAction &&
                        nativeAction.FullName == "System.Void Magicka.GameLogic.Entities.Character::NetworkAction(Magicka.Network.CharacterActionMessage&)", role + " policy enters guarded native action");
                    MethodDefinition ctor = type.Methods.Single(m => m.IsConstructor && !m.IsStatic);
                    Check(ctor.Body.Instructions.Count(i => IsCall(i, "PacketReaderGuard", "CreateReader")) == 1, role + " bounded reader created once");
                    MethodDefinition update = type.Methods.Single(m => m.Name == "Update");
                    Check(update.Body.Instructions.Count(i => IsCall(i, "PacketReaderGuard", "PreparePacket")) == 1, role + " exact packet boundary before parse");
                    Check(!update.Body.Instructions.Any(i => i.Operand is MethodReference c && c.Name == "ReadMessage"), role + " calls guarded dispatcher");
                    MethodDefinition dispatch = type.Methods.Single(m => m.Name == "RevivalReadPacket");
                    Check(dispatch.Body.ExceptionHandlers.Any(h => h.CatchType?.FullName == "System.IO.EndOfStreamException"), role + " narrow truncation catch");
                    Check(dispatch.Body.ExceptionHandlers.Any(h => h.CatchType?.FullName == "System.FormatException"), role + " malformed string length catch");
                    Check(!dispatch.Body.ExceptionHandlers.Any(h => h.CatchType?.FullName == "System.Exception"), role + " unrelated game exceptions preserved");
                }
                MethodDefinition quick = module.GetType("Magicka.GameLogic.GameStates.Menu.Main.SubMenuOnline").Methods.Single(m => m.Name == "OnRequestedLobbyList_QuickJoin");
                Instruction selection = quick.Body.Instructions.Single(i => IsCall(i, "MatchmakingPolicy", "SelectQuickJoinLobbyIndex"));
                Check(selection.Previous.OpCode == OpCodes.Ldfld && selection.Previous.Previous.OpCode == OpCodes.Ldarga, "Quick Join uses callback count");
                Check(quick.Body.Instructions.Any(i => i.Operand is Instruction target && ReferenceEquals(target, selection.Previous.Previous)), "native branch enters Quick Join policy");
                Instruction key = quick.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "joinable");
                Check(key.Next.OpCode == OpCodes.Ldc_I4_1 && key.Next.Next.OpCode == OpCodes.Ldc_I4_0, "joinable equals one retry filter");
                Check(selection.Next.Operand is MethodReference get && get.Name == "GetLobbyByIndex", "native lookup preserved");
                Reject(() => RevivalPatcher.PatchFiles(args[0], args[1], output));
                string reapply = Path.Combine(directory, "reapply.exe");
                Reject(() => RevivalPatcher.PatchFiles(output, args[1], reapply));
                Check(!File.Exists(reapply), "reject already modified binary");
                string badRuntime = Path.Combine(directory, "wrong-runtime.dll");
                using (AssemblyDefinition modern = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Magicka.Revival.Runtime", new Version(1, 0)), "test", ModuleKind.Dll))
                { modern.MainModule.Runtime = TargetRuntime.Net_4_0; modern.Write(badRuntime); }
                Reject(() => RevivalPatcher.PatchFiles(args[0], badRuntime, reapply));
                Check(!File.Exists(reapply), "reject modern runtime before output");
                Console.WriteLine("Pinned executable rewritten and read back; game not loaded or executed.");
            }
            else Console.WriteLine("Pinned-binary checks skipped; pass <CP-0.0.60-Magicka.exe> <net35-Revival.Runtime.dll> to include them.");
            Console.WriteLine("Revival patcher checks passed: " + assertions + " assertions.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { Directory.Delete(directory, true); }
    }
    private static bool IsCall(Instruction instruction, string type, string name) => instruction.Operand is MethodReference called && called.DeclaringType.Name == type && called.Name == name;
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(Action action)
    {
        try { action(); } catch { assertions++; return; }
        throw new InvalidOperationException("Unsafe input unexpectedly accepted.");
    }
}
