using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace EsperTweaks.Core.Patching;

static class PatchTools {
    internal static Type? GenericBase(Type? type, Type open) {
        for (; type != null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == open) return type;
        return null;
    }

    internal static IEnumerable<MethodInfo> Lambdas(Type owner, string namePrefix) =>
        owner.GetNestedTypes(AccessTools.all)
            .SelectMany(t => t.GetMethods(AccessTools.all))
            .Where(m => m.Name.StartsWith(namePrefix, StringComparison.Ordinal));

    internal static bool Calls(MethodBase method, Func<MethodInfo, bool> target) {
        try { return PatchProcessor.ReadMethodBody(method).Any(i => i.Value is MethodInfo m && target(m)); } catch { return false; }
    }

    internal static bool Calls(MethodBase method, MethodInfo target) => Calls(method, m => m == target);

    internal static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> code, Func<MethodInfo, bool> from, Func<MethodInfo, MethodInfo> to, int? expected = null) {
        var list = code.ToList();
        var found = 0;
        foreach (var i in list) {
            if ((i.opcode != OpCodes.Call && i.opcode != OpCodes.Callvirt) || i.operand is not MethodInfo m || !from(m)) continue;
            i.opcode = OpCodes.Call;
            i.operand = to(m);
            found++;
        }
        Check(found, expected, "calls to replace");
        return list;
    }

    internal static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> code, MethodInfo from, MethodInfo to, int? expected = null) =>
        ReplaceCalls(code, m => m == from, _ => to, expected);

    internal static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> code, Func<List<CodeInstruction>, int, bool> at, MethodInfo to, int? expected = null) {
        var list = code.ToList();
        var found = 0;
        for (var i = 0; i < list.Count; i++) {
            var c = list[i];
            if ((c.opcode != OpCodes.Call && c.opcode != OpCodes.Callvirt) || c.operand is not MethodInfo || !at(list, i)) continue;
            c.opcode = OpCodes.Call;
            c.operand = to;
            found++;
        }
        Check(found, expected, "calls to replace");
        return list;
    }

    internal static IEnumerable<CodeInstruction> InsertAfter(IEnumerable<CodeInstruction> code, Func<List<CodeInstruction>, int, bool> at, CodeInstruction[] insert, int? expected = null) {
        var list = code.ToList();
        var found = 0;
        for (var i = list.Count - 1; i >= 0; i--) {
            if (!at(list, i)) continue;
            list.InsertRange(i + 1, insert.Select(c => c.Clone()));
            found++;
        }
        Check(found, expected, "places to insert at");
        return list;
    }

    static void Check(int found, int? expected, string what) {
        if (found == 0 || (expected != null && found != expected))
            throw new InvalidOperationException($"expected {expected?.ToString() ?? "some"} {what}, found {found}");
    }
}
