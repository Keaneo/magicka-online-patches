using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Magicka.Revival.Patcher;

internal static class PacketHooks
{
    private const string GuardName = "Magicka.Revival.Runtime.PacketReaderGuard";
    internal const int MaximumPacketsPerUpdate = 256;

    internal static void Apply(ModuleDefinition game, ModuleDefinition runtime, List<MethodDefinition> changed, List<string> labels)
    {
        TypeDefinition guard = RevivalPatcher.Type(runtime, GuardName);
        MethodReference create = game.ImportReference(RevivalPatcher.Method(guard, "CreateReader", "System.IO.BinaryReader", true, "System.Byte[]"));
        MethodReference prepare = game.ImportReference(RevivalPatcher.Method(guard, "PreparePacket", "System.Boolean", true, "System.IO.BinaryReader", "System.UInt32"));
        MethodReference discard = game.ImportReference(RevivalPatcher.Method(guard, "DiscardPacket", "System.Void", true, "System.IO.BinaryReader"));

        foreach (bool server in new[] { true, false })
        {
            string role = server ? "Server" : "Client";
            TypeDefinition type = RevivalPatcher.Type(game, "Magicka.Network.Network" + role);
            MethodDefinition ctor = server ? RevivalPatcher.Method(type, ".ctor", "System.Void", false, "Magicka.GameLogic.GameStates.GameType", "System.Boolean") :
                RevivalPatcher.Method(type, ".ctor", "System.Void", false, "SteamWrapper.SteamID", "System.Action`1<Magicka.Network.ConnectionStatus>");
            FieldDefinition reader = RevivalPatcher.Field(type, "mReader", "System.IO.BinaryReader");
            FieldDefinition buffer = RevivalPatcher.Field(type, "mRxBuffer", "System.Byte[]");
            Instruction streamCtor = RevivalPatcher.At(ctor, server ? 0x307 : 0x9e, OpCodes.Newobj);
            Instruction readerCtor = RevivalPatcher.At(ctor, server ? 0x30c : 0xa3, OpCodes.Newobj);
            if (streamCtor.Operand is not MethodReference streamCall || streamCall.FullName != "System.Void System.IO.MemoryStream::.ctor(System.Byte[])" ||
                readerCtor.Operand is not MethodReference readerCall || readerCall.FullName != "System.Void System.IO.BinaryReader::.ctor(System.IO.Stream)" ||
                streamCtor.Previous.Operand is not FieldReference source || source.FullName != buffer.FullName ||
                readerCtor.Next.Operand is not FieldReference target || target.FullName != reader.FullName)
                throw new InvalidOperationException("Native receive reader construction differs.");
            streamCtor.OpCode = OpCodes.Call; streamCtor.Operand = create;
            readerCtor.OpCode = OpCodes.Nop; readerCtor.Operand = null;
            changed.Add(ctor); labels.Add(role + " reusable packet-bounded receive reader");

            MethodDefinition update = RevivalPatcher.Method(type, "Update", "System.Void", false);
            MethodDefinition read = RevivalPatcher.Method(type, "ReadMessage", "System.Void", false, "System.IO.BinaryReader", "SteamWrapper.SteamID");
            if (!server)
            {
                BoundCheckpointAllocation(game, read);
                labels.Add("Client checkpoint byte count checked before allocation");
            }
            Instruction reset = RevivalPatcher.At(update, server ? 0x1f2 : 0x184, OpCodes.Ldarg_0);
            Instruction available = RevivalPatcher.At(update, server ? 0x229 : 0x1bb, OpCodes.Ldloca_S);
            VariableDefinition length = update.Body.Variables[server ? 6 : 8];
            if (length.VariableType.FullName != "System.UInt32" || reset.Next.Operand is not FieldReference currentReader || currentReader.FullName != reader.FullName ||
                available.Operand != length || available.Next.Operand is not MethodReference poll || poll.Name != "IsP2PPacketAvailable")
                throw new InvalidOperationException("Native packet receive bounds contract differs.");
            RevivalPatcher.InsertBeforeRetargeted(update, reset,
                Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, reader), Instruction.Create(OpCodes.Ldloc, length),
                Instruction.Create(OpCodes.Call, prepare), Instruction.Create(OpCodes.Brfalse, available));
            labels.Add(role + " exact received-byte boundary before decoding");

            Instruction dispatch = update.Body.Instructions.Single(i => i.Operand is MethodReference called && called.FullName == read.FullName);
            MethodReference getStream = update.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.FullName == "System.IO.Stream System.IO.BinaryReader::get_BaseStream()");
            MethodReference getPosition = update.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.FullName == "System.Int64 System.IO.Stream::get_Position()");
            MethodDefinition thunk = MakeDispatch(game, type, read, discard, getStream, getPosition);
            dispatch.Operand = thunk;
            changed.Add(thunk); labels.Add(role + " truncated packet and decoder progress recovery");

            // Defer queued packets to the next normal update instead of draining an
            // unbounded stream of traffic before the game can render another frame.
            // The budget counts attempts, covering a transport that repeatedly says
            // a packet is available but fails ReadP2PPacket as well.
            Instruction receive = RevivalPatcher.At(update, server ? 0x1e1 : 0x168, OpCodes.Ldarg_0);
            Instruction exit = server ? RevivalPatcher.At(update, 0x232, OpCodes.Ldarg_0) : update.Body.Instructions.Last();
            if (!server && exit.OpCode != OpCodes.Ret) throw new InvalidOperationException("Native receive loop exit differs.");
            if (update.Body.ExceptionHandlers.Count != 0) throw new InvalidOperationException("Unexpected receive update exception regions.");
            VariableDefinition attempts = new VariableDefinition(game.TypeSystem.Int32);
            update.Body.Variables.Add(attempts); update.Body.InitLocals = true;
            Instruction first = update.Body.Instructions[0];
            update.Body.GetILProcessor().InsertBefore(first, Instruction.Create(OpCodes.Ldc_I4_0));
            update.Body.GetILProcessor().InsertBefore(first, Instruction.Create(OpCodes.Stloc, attempts));
            RevivalPatcher.InsertBeforeRetargeted(update, receive,
                Instruction.Create(OpCodes.Ldloc, attempts), Instruction.Create(OpCodes.Ldc_I4, MaximumPacketsPerUpdate), Instruction.Create(OpCodes.Bge, exit),
                Instruction.Create(OpCodes.Ldloc, attempts), Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.Add), Instruction.Create(OpCodes.Stloc, attempts));
            changed.Add(update); labels.Add(role + " receive pump defers after 256 packet attempts per update");
        }
    }

    private static void BoundCheckpointAllocation(ModuleDefinition game, MethodDefinition read)
    {
        VariableDefinition count = read.Body.Variables[119], bytes = read.Body.Variables[120];
        Instruction[] block = read.Body.Instructions.Where(i => i.Offset >= 0x1e46 && i.Offset <= 0x1e5a).ToArray();
        OpCode[] expected = { OpCodes.Ldloc_S, OpCodes.Newarr, OpCodes.Stloc_S, OpCodes.Ldarg_1, OpCodes.Ldloc_S,
            OpCodes.Ldc_I4_0, OpCodes.Ldloc_S, OpCodes.Callvirt, OpCodes.Pop };
        if (count.VariableType.FullName != "System.Int32" || bytes.VariableType.FullName != "System.Byte[]" || block.Length != expected.Length ||
            !block.Select(i => i.OpCode).SequenceEqual(expected) || block[0].Operand != count || block[2].Operand != bytes ||
            block[4].Operand != bytes || block[6].Operand != count || block[1].Operand is not TypeReference element || element.FullName != "System.Byte" ||
            block[7].Operand is not MethodReference readBytes || readBytes.FullName != "System.Int32 System.IO.BinaryReader::Read(System.Byte[],System.Int32,System.Int32)")
            throw new InvalidOperationException("Native checkpoint allocation path differs.");
        HashSet<Instruction> interior = new HashSet<Instruction>(block.Skip(1));
        if (read.Body.Instructions.Any(i => i.Operand is Instruction target && interior.Contains(target) ||
            i.Operand is Instruction[] targets && targets.Any(interior.Contains)) ||
            read.Body.ExceptionHandlers.Any(h => interior.Contains(h.TryStart) || interior.Contains(h.TryEnd) ||
                interior.Contains(h.HandlerStart) || interior.Contains(h.HandlerEnd) || interior.Contains(h.FilterStart)))
            throw new InvalidOperationException("Unexpected entry into native checkpoint allocation block.");
        MethodReference boundedRead = new MethodReference("ReadBytes", new ArrayType(game.TypeSystem.Byte), readBytes.DeclaringType) { HasThis = true };
        boundedRead.Parameters.Add(new ParameterDefinition(game.TypeSystem.Int32));
        // Preserve all instruction identities, including the native switch target.
        // The PacketReader override checks remaining bytes before allocating.
        block[0].OpCode = OpCodes.Ldarg_1; block[0].Operand = null;
        block[1].OpCode = OpCodes.Ldloc; block[1].Operand = count;
        block[2].OpCode = OpCodes.Callvirt; block[2].Operand = boundedRead;
        block[3].OpCode = OpCodes.Stloc; block[3].Operand = bytes;
        foreach (Instruction instruction in block.Skip(4)) { instruction.OpCode = OpCodes.Nop; instruction.Operand = null; }
    }

    private static MethodDefinition MakeDispatch(ModuleDefinition game, TypeDefinition owner, MethodDefinition read, MethodReference discard, MethodReference getStream, MethodReference getPosition)
    {
        if (owner.Methods.Any(m => m.Name == "RevivalReadPacket")) throw new InvalidOperationException("Packet dispatch thunk already exists.");
        MethodDefinition thunk = new MethodDefinition("RevivalReadPacket", MethodAttributes.Private | MethodAttributes.HideBySig, game.TypeSystem.Void);
        foreach (ParameterDefinition parameter in read.Parameters) thunk.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes, parameter.ParameterType));
        owner.Methods.Add(thunk);
        VariableDefinition before = new VariableDefinition(game.TypeSystem.Int64);
        thunk.Body.Variables.Add(before); thunk.Body.InitLocals = true;
        ILProcessor il = thunk.Body.GetILProcessor();
        il.Append(Instruction.Create(OpCodes.Ldarg_1)); il.Append(Instruction.Create(OpCodes.Callvirt, getStream)); il.Append(Instruction.Create(OpCodes.Callvirt, getPosition));
        il.Append(Instruction.Create(OpCodes.Stloc, before));
        Instruction start = Instruction.Create(OpCodes.Ldarg_0), success = Instruction.Create(OpCodes.Ldarg_1), end = Instruction.Create(OpCodes.Ret);
        il.Append(start); il.Append(Instruction.Create(OpCodes.Ldarg_1)); il.Append(Instruction.Create(OpCodes.Ldarg_2)); il.Append(Instruction.Create(OpCodes.Call, read));
        il.Append(Instruction.Create(OpCodes.Leave, success));
        Instruction truncated = Instruction.Create(OpCodes.Pop);
        il.Append(truncated); il.Append(Instruction.Create(OpCodes.Ldarg_1)); il.Append(Instruction.Create(OpCodes.Call, discard)); il.Append(Instruction.Create(OpCodes.Leave, end));
        Instruction malformed = Instruction.Create(OpCodes.Pop);
        il.Append(malformed); il.Append(Instruction.Create(OpCodes.Ldarg_1)); il.Append(Instruction.Create(OpCodes.Call, discard)); il.Append(Instruction.Create(OpCodes.Leave, end));
        il.Append(success); il.Append(Instruction.Create(OpCodes.Callvirt, getStream)); il.Append(Instruction.Create(OpCodes.Callvirt, getPosition));
        il.Append(Instruction.Create(OpCodes.Ldloc, before)); il.Append(Instruction.Create(OpCodes.Bgt, end));
        il.Append(Instruction.Create(OpCodes.Ldarg_1)); il.Append(Instruction.Create(OpCodes.Call, discard)); il.Append(end);
        thunk.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) {
            CatchType = new TypeReference("System.IO", "EndOfStreamException", game, game.TypeSystem.CoreLibrary),
            TryStart = start, TryEnd = truncated, HandlerStart = truncated, HandlerEnd = malformed
        });
        thunk.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) {
            CatchType = new TypeReference("System", "FormatException", game, game.TypeSystem.CoreLibrary),
            TryStart = start, TryEnd = truncated, HandlerStart = malformed, HandlerEnd = success
        });
        return thunk;
    }
}
