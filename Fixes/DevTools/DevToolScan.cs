using EsperTweaks.Core.Patching;
using System.Collections.Generic;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.DevTools;

[HarmonyPatch(typeof(DevTool), "TryOpenGizmo")]
static class DevToolScan {
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code, AccessTools.PropertyGetter(typeof(Slot), nameof(Slot.GlobalPosition)), AccessTools.Method(typeof(DevToolScan), nameof(PositionOrFar)));

    // A broken slot has infinite position, so just ignore it?
    static float3 PositionOrFar(Slot slot) {
        for (var s = slot; !s.IsRootSlot; s = s.Parent)
            if (s.Parent == null) return new float3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        return slot.GlobalPosition;
    }
}
