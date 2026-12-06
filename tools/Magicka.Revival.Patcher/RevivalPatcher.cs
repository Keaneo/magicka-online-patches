using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Magicka.Revival.Patcher;

public sealed class PatchReport
{
    public string Kind { get; set; } = "Magicka.Revival.Experimental";
    public string Version { get; set; } = "0.1.0";
    public string InputSha256 { get; set; } = "";
    public string RuntimeSha256 { get; set; } = "";
    public string OutputSha256 { get; set; } = "";
    public string[] Hooks { get; set; } = Array.Empty<string>();
    public bool GameplayValidated { get; set; } = false;
}

/// <summary>Local transformations of a pinned owned installation; never executes game code.</summary>
public static class RevivalPatcher
{
    public const string SupportedInputSha256 = "f9457611b5407f40a21548c979c7856d8bc4ef43c9fddcf5c4570494029e347d";
    private const string RuntimeName = "Magicka.Revival.Runtime";
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

    public static string Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static PatchReport PatchFiles(string inputFile, string runtimeFile, string outputFile)
    {
        string input = Path.GetFullPath(inputFile), runtime = Path.GetFullPath(runtimeFile), output = Path.GetFullPath(outputFile);
        if (String.Equals(output, input, StringComparison.OrdinalIgnoreCase) || String.Equals(output, runtime, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Output must be a new file, separate from both inputs.");
        if (File.Exists(output) || File.Exists(output + ".patch-report.json")) throw new IOException("Output already exists; choose a fresh staging directory.");
        string inputHash = Hash(input);
        if (inputHash != SupportedInputSha256) throw new InvalidOperationException("Expected the pinned unmodified Community Patch 0.0.60 executable. Vanilla, Endless and already transformed builds are unsupported.");
        string runtimeHash = Hash(runtime);
        using AssemblyDefinition game = AssemblyDefinition.ReadAssembly(input, Reader());
        using AssemblyDefinition library = AssemblyDefinition.ReadAssembly(runtime, Reader());
        ValidateRuntime(library);
        if (game.Name.Name != "Magicka" || game.MainModule.Architecture != TargetArchitecture.I386 || game.MainModule.Runtime != TargetRuntime.Net_2_0)
            throw new InvalidOperationException("Expected the native 32-bit CLR 2 Magicka assembly.");
        if (game.MainModule.AssemblyReferences.Any(r => r.Name == RuntimeName)) throw new InvalidOperationException("Revival is already present.");
        string[] initialReferences = game.MainModule.AssemblyReferences.Select(r => r.FullName).OrderBy(n => n).ToArray();
        List<string> labels = new List<string>();
        List<MethodDefinition> changed = new List<MethodDefinition>();
        ApplyActionHooks(game.MainModule, library.MainModule, changed, labels);
        ApplyQuickJoinHook(game.MainModule, library.MainModule, changed, labels);
        ApplyPacketHooks(game.MainModule, library.MainModule, changed, labels);
        foreach (MethodDefinition method in changed) { LongBranches(method); ValidateMethod(method); }
        Dictionary<string, string[]> calls = CaptureCalls(game.MainModule);
        string directory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".revival-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool committed = false;
        try
        {
            game.Write(temporary);
            using (AssemblyDefinition readback = AssemblyDefinition.ReadAssembly(temporary, Reader()))
            {
                ModuleDefinition module = readback.MainModule;
                if (module.Runtime != TargetRuntime.Net_2_0 || module.Architecture != TargetArchitecture.I386 ||
                    !module.AssemblyReferences.Where(r => r.Name != RuntimeName).Select(r => r.FullName).OrderBy(n => n).SequenceEqual(initialReferences) ||
                    module.AssemblyReferences.Count(r => r.Name == RuntimeName) != 1)
                    throw new InvalidOperationException("Framework or assembly reference drift after rewrite.");
                Dictionary<string, string[]> actual = CaptureCalls(module);
                if (!actual.Keys.OrderBy(n => n).SequenceEqual(calls.Keys.OrderBy(n => n)) || calls.Any(p => !p.Value.SequenceEqual(actual[p.Key])))
                    throw new InvalidOperationException("Runtime hook map changed after write/readback.");
                foreach (MethodDefinition original in changed)
                {
                    MethodDefinition method = AllTypes(module.Types).SelectMany(t => t.Methods).Single(m => m.FullName == original.FullName);
                    ValidateMethod(method);
                }
            }
            if (Hash(input) != inputHash || Hash(runtime) != runtimeHash) throw new IOException("An input changed during preparation.");
            PatchReport report = new PatchReport { InputSha256 = inputHash, RuntimeSha256 = runtimeHash, OutputSha256 = Hash(temporary), Hooks = labels.ToArray() };
            File.WriteAllText(temporary + ".json", JsonSerializer.Serialize(report, JsonOptions) + Environment.NewLine);
            File.Move(temporary, output); committed = true;
            File.Move(temporary + ".json", output + ".patch-report.json");
            return report;
        }
        catch
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (File.Exists(temporary + ".json")) File.Delete(temporary + ".json");
            if (committed && File.Exists(output)) File.Delete(output);
            throw;
        }
    }

    private static ReaderParameters Reader() => new ReaderParameters { ReadSymbols = false, ReadingMode = ReadingMode.Immediate };

    private static void ValidateRuntime(AssemblyDefinition library)
    {
        if (library.Name.Name != RuntimeName || library.MainModule.Runtime != TargetRuntime.Net_2_0 ||
            library.MainModule.AssemblyReferences.Any(r => r.Name == "System.Private.CoreLib" || r.Name.StartsWith("Magicka.Endless", StringComparison.Ordinal) || r.Name == "Magicka" || (r.Name == "mscorlib" && r.Version.Major != 2)))
            throw new InvalidOperationException("Expected the standalone net35 / CLR 2 Revival runtime.");
    }

    private static void ApplyActionHooks(ModuleDefinition game, ModuleDefinition runtime, List<MethodDefinition> changed, List<string> labels)
    {
        MethodReference policy = game.ImportReference(Method(Type(runtime, RuntimeName + ".NetworkActionGuard"), "AllowIncomingAction", "System.Boolean", true,
            "System.Object", "System.Object", "System.UInt64", "System.Int32", "System.Int32", "System.Int32", "System.Double"));
        MethodReference id = AllTypes(game.Types).SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
            .Select(i => i.Operand).OfType<MethodReference>().First(m => m.DeclaringType.FullName == "SteamWrapper.SteamID" && m.Name == "get_AsUInt64" && m.HasThis && m.Parameters.Count == 0 && m.ReturnType.FullName == "System.UInt64");
        TypeDefinition message = Type(game, "Magicka.Network.CharacterActionMessage");
        FieldDefinition action = Field(message, "Action", "Magicka.Network.ActionType"), p0 = Field(message, "Param0I", "System.Int32"),
            p3 = Field(message, "Param3I", "System.Int32"), timestamp = Field(message, "TimeStamp", "System.Double");
        foreach (bool server in new[] { true, false })
        {
            MethodDefinition receive = Method(Type(game, "Magicka.Network.Network" + (server ? "Server" : "Client")), "ReadMessage", "System.Void", false, "System.IO.BinaryReader", "SteamWrapper.SteamID");
            VariableDefinition character = receive.Body.Variables[server ? 114 : 71], body = receive.Body.Variables[server ? 112 : 70];
            Instruction anchor = At(receive, server ? 0x1aa3 : 0x11c8, OpCodes.Ldloc_S);
            if (anchor.Operand != character || character.VariableType.FullName != "Magicka.GameLogic.Entities.Character" || body.VariableType.FullName != message.FullName ||
                anchor.Next.OpCode != OpCodes.Ldloca_S || anchor.Next.Operand != body || anchor.Next.Next.Operand is not MethodReference call || call.Name != "NetworkAction")
                throw new InvalidOperationException("Native character action path differs.");
            Instruction resume = Instruction.Create(OpCodes.Nop);
            List<Instruction> guard = new List<Instruction> {
                Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldloc, character),
                Instruction.Create(OpCodes.Ldarga, receive.Parameters[1]), Instruction.Create(OpCodes.Call, id),
                Instruction.Create(OpCodes.Ldloca, body), Instruction.Create(OpCodes.Ldfld, action), Instruction.Create(OpCodes.Conv_I4),
                Instruction.Create(OpCodes.Ldloca, body), Instruction.Create(OpCodes.Ldfld, p0),
                Instruction.Create(OpCodes.Ldloca, body), Instruction.Create(OpCodes.Ldfld, p3),
                Instruction.Create(OpCodes.Ldloca, body), Instruction.Create(OpCodes.Ldfld, timestamp), Instruction.Create(OpCodes.Call, policy),
                Instruction.Create(OpCodes.Brtrue, resume)
            };
            guard.Add(server ? Instruction.Create(OpCodes.Leave, At(receive, 0x1e93, OpCodes.Ret)) : Instruction.Create(OpCodes.Ret));
            guard.Add(resume);
            InsertBeforeRetargeted(receive, anchor, guard.ToArray());
            changed.Add(receive); labels.Add((server ? "Server" : "Client") + " character action ownership and payload guard");
        }
    }

    private static void ApplyQuickJoinHook(ModuleDefinition game, ModuleDefinition runtime, List<MethodDefinition> changed, List<string> labels)
    {
        MethodDefinition join = Method(Type(game, "Magicka.GameLogic.GameStates.Menu.Main.SubMenuOnline"), "OnRequestedLobbyList_QuickJoin", "System.Void", false, "SteamWrapper.LobbyMatchList");
        Instruction anchor = At(join, 0x94, OpCodes.Ldc_I4_0);
        if (anchor.Next.Operand is not MethodReference getter || getter.FullName != "SteamWrapper.SteamID SteamWrapper.SteamMatchmaking::GetLobbyByIndex(System.Int32)")
            throw new InvalidOperationException("Native Quick Join lookup differs.");
        FieldReference count = At(join, 0xf, OpCodes.Ldfld).Operand as FieldReference;
        if (count == null || count.FullName != "System.Int32 SteamWrapper.LobbyMatchList::mLobbiesMatching") throw new InvalidOperationException("Lobby count field differs.");
        MethodReference select = game.ImportReference(Method(Type(runtime, RuntimeName + ".MatchmakingPolicy"), "SelectQuickJoinLobbyIndex", "System.Int32", true, "System.Int32"));
        Instruction retryJoinable = At(join, 0x58, OpCodes.Ldc_I4_0);
        if (retryJoinable.Previous.OpCode != OpCodes.Ldstr || (string)retryJoinable.Previous.Operand != "joinable" ||
            retryJoinable.Next.OpCode != OpCodes.Ldc_I4_0 || retryJoinable.Next.Next.Operand is not MethodReference filter ||
            filter.FullName != "System.Void SteamWrapper.SteamMatchmaking::AddRequestLobbyListNumericalFilter(System.String,System.Int32,SteamWrapper.LobbyComparison)")
            throw new InvalidOperationException("Quick Join retry filter differs.");
        retryJoinable.OpCode = OpCodes.Ldc_I4_1;
        // Keep the original instruction object: the native nonempty-list branch must enter our scan.
        anchor.OpCode = OpCodes.Ldarga; anchor.Operand = join.Parameters[0];
        InsertAfter(join, anchor, Instruction.Create(OpCodes.Ldfld, count), Instruction.Create(OpCodes.Call, select));
        changed.Add(join); labels.Add("Quick Join scans published servers in bounded Steam result order");
        labels.Add("Quick Join distance retries request joinable lobbies");
    }

    // Packet hook implementation follows the exact receive and constructor contracts below.
    private static void ApplyPacketHooks(ModuleDefinition game, ModuleDefinition runtime, List<MethodDefinition> changed, List<string> labels)
    {
        PacketHooks.Apply(game, runtime, changed, labels);
    }

    internal static TypeDefinition Type(ModuleDefinition module, string name) => AllTypes(module.Types).Single(t => t.FullName == name);
    internal static MethodDefinition Method(TypeDefinition type, string name, string returns, bool isStatic, params string[] parameters) =>
        type.Methods.Single(m => m.Name == name && m.IsStatic == isStatic && m.ReturnType.FullName == returns && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));
    internal static FieldDefinition Field(TypeDefinition type, string name, string fieldType) => type.Fields.Single(f => f.Name == name && f.FieldType.FullName == fieldType);
    internal static Instruction At(MethodDefinition method, int offset, OpCode opcode)
    {
        Instruction instruction = method.Body.Instructions.Single(i => i.Offset == offset);
        if (instruction.OpCode != opcode) throw new InvalidOperationException("Unexpected patch site in " + method.FullName + " at " + offset.ToString("x"));
        return instruction;
    }
    internal static void InsertBeforeRetargeted(MethodDefinition method, Instruction anchor, params Instruction[] additions)
    {
        Instruction original = Instruction.Create(OpCodes.Nop); original.OpCode = anchor.OpCode; original.Operand = anchor.Operand;
        anchor.OpCode = additions[0].OpCode; anchor.Operand = additions[0].Operand;
        InsertAfter(method, anchor, additions.Skip(1).Concat(new[] { original }).ToArray());
    }
    internal static void InsertAfter(MethodDefinition method, Instruction anchor, params Instruction[] additions)
    {
        foreach (Instruction addition in additions) { method.Body.GetILProcessor().InsertAfter(anchor, addition); anchor = addition; }
    }
    private static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> roots)
    {
        foreach (TypeDefinition type in roots) { yield return type; foreach (TypeDefinition child in AllTypes(type.NestedTypes)) yield return child; }
    }
    private static Dictionary<string, string[]> CaptureCalls(ModuleDefinition module) => AllTypes(module.Types).SelectMany(t => t.Methods).Where(m => m.HasBody)
        .Select(m => new { Method = m, Calls = m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Where(c => c.DeclaringType.Namespace == RuntimeName).Select(c => c.FullName).ToArray() })
        .Where(p => p.Calls.Length > 0).ToDictionary(p => p.Method.FullName, p => p.Calls);
    private static void ValidateMethod(MethodDefinition method)
    {
        HashSet<Instruction> members = new HashSet<Instruction>(method.Body.Instructions);
        foreach (Instruction i in members)
        {
            if (i.Operand is Instruction target && !members.Contains(target) || i.Operand is Instruction[] targets && targets.Any(t => !members.Contains(t)))
                throw new InvalidOperationException("External branch target in " + method.FullName);
        }
        ILStackVerifier.Validate(method);
    }
    private static void LongBranches(MethodDefinition method)
    {
        foreach (Instruction i in method.Body.Instructions) i.OpCode = i.OpCode.Code switch {
            Code.Br_S => OpCodes.Br, Code.Brfalse_S => OpCodes.Brfalse, Code.Brtrue_S => OpCodes.Brtrue, Code.Beq_S => OpCodes.Beq,
            Code.Bge_S => OpCodes.Bge, Code.Bge_Un_S => OpCodes.Bge_Un, Code.Bgt_S => OpCodes.Bgt, Code.Bgt_Un_S => OpCodes.Bgt_Un,
            Code.Ble_S => OpCodes.Ble, Code.Ble_Un_S => OpCodes.Ble_Un, Code.Blt_S => OpCodes.Blt, Code.Blt_Un_S => OpCodes.Blt_Un,
            Code.Bne_Un_S => OpCodes.Bne_Un, Code.Leave_S => OpCodes.Leave, _ => i.OpCode };
    }
}
