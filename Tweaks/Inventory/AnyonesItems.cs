using System.Collections.Generic;
using System.Reflection;
using EsperTweaks.Core.Patching;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Inventory;

[HarmonyPatch(typeof(InventoryBrowser), "OnItemSelected")]
static class AnyonesItems {
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code, ComparesOwner, AccessTools.Method(typeof(AnyonesItems), nameof(SameOwner)), expected: 2);

    static bool ComparesOwner(List<CodeInstruction> code, int at) {
        if (code[at].operand is not MethodInfo { Name: "op_Equality" } m || m.DeclaringType != typeof(string)) return false;
        for (var i = at - 1; i >= 0 && i >= at - 6; i--)
            if (code[i].operand is MethodInfo { Name: "get_OwnerId" }) return true;
        return false;
    }

    static bool SameOwner(string? owner, string? you) => owner == you || EsperTweaks.On(EsperTweaks.AnyonesItems);
}
