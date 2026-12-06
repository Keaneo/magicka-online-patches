using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Magicka.Revival.Patcher;

// Verifies evaluation-stack depth and branch joins. This is intentionally narrower than
// CLR type verification: native libraries and XNA are never loaded or executed here.
internal static class ILStackVerifier
{
    internal static void Validate(MethodDefinition method)
    {
        Dictionary<Instruction, int> depths = new Dictionary<Instruction, int>();
        Queue<Instruction> pending = new Queue<Instruction>();
        void Enqueue(Instruction target, int depth)
        {
            if (target == null) throw Failure(method, "Control falls off method.");
            if (depths.TryGetValue(target, out int existing))
            {
                if (existing != depth) throw Failure(method, "Inconsistent stack at " + target + ": " + existing + " versus " + depth + ".");
                return;
            }
            depths.Add(target, depth); pending.Enqueue(target);
        }
        Enqueue(method.Body.Instructions[0], 0);
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (handler.FilterStart != null) Enqueue(handler.FilterStart, 1);
            Enqueue(handler.HandlerStart, handler.HandlerType == ExceptionHandlerType.Catch || handler.HandlerType == ExceptionHandlerType.Filter ? 1 : 0);
        }
        while (pending.Count > 0)
        {
            Instruction instruction = pending.Dequeue();
            int before = depths[instruction];
            int pops = PopCount(method, instruction, before);
            if (before < pops) throw Failure(method, "Stack underflow at " + instruction + ".");
            int after = before - pops + PushCount(instruction);
            if (instruction.OpCode.Code == Code.Ret)
            {
                if (after != 0) throw Failure(method, "Nonempty return stack at " + instruction + ".");
                continue;
            }
            if (instruction.OpCode.Code == Code.Jmp || instruction.OpCode.FlowControl == FlowControl.Return || instruction.OpCode.FlowControl == FlowControl.Throw) continue;
            if (instruction.OpCode.Code == Code.Leave || instruction.OpCode.Code == Code.Leave_S) after = 0;
            if (instruction.Operand is Instruction target) Enqueue(target, after);
            if (instruction.Operand is Instruction[] targets)
                foreach (Instruction switchTarget in targets) Enqueue(switchTarget, after);
            if (instruction.OpCode.FlowControl != FlowControl.Branch) Enqueue(instruction.Next, after);
        }
    }

    private static int PopCount(MethodDefinition owner, Instruction instruction, int before)
    {
        StackBehaviour behaviour = instruction.OpCode.StackBehaviourPop;
        if (behaviour == StackBehaviour.Pop0) return 0;
        if (behaviour == StackBehaviour.PopAll) return before;
        if (behaviour != StackBehaviour.Varpop) return behaviour.ToString().Split('_').Length;
        if (instruction.OpCode.Code == Code.Ret) return owner.ReturnType.MetadataType == MetadataType.Void ? 0 : 1;
        if (instruction.Operand is MethodReference called)
            return called.Parameters.Count + (called.HasThis && instruction.OpCode.Code != Code.Newobj ? 1 : 0);
        if (instruction.Operand is CallSite site) return site.Parameters.Count + (site.HasThis ? 1 : 0) + 1;
        throw Failure(owner, "Unsupported variable-pop instruction: " + instruction);
    }
    private static int PushCount(Instruction instruction)
    {
        StackBehaviour behaviour = instruction.OpCode.StackBehaviourPush;
        if (behaviour == StackBehaviour.Push0) return 0;
        if (behaviour != StackBehaviour.Varpush) return behaviour.ToString().Split('_').Length;
        if (instruction.OpCode.Code == Code.Newobj) return 1;
        if (instruction.Operand is MethodReference called) return called.ReturnType.MetadataType == MetadataType.Void ? 0 : 1;
        if (instruction.Operand is CallSite site) return site.ReturnType.MetadataType == MetadataType.Void ? 0 : 1;
        throw new InvalidOperationException("Unsupported variable-push instruction: " + instruction);
    }
    private static InvalidOperationException Failure(MethodDefinition method, string text) =>
        new InvalidOperationException("Static IL stack check failed for " + method.FullName + ": " + text);
}
