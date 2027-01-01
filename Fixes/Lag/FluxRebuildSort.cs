using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EsperTweaks.Core;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch]
static class FluxRebuildSort {
    [ThreadStatic] static Dictionary<Slot, int>? _positions;

    static readonly MethodInfo ChildIndexGetter = AccessTools.PropertyGetter(typeof(Slot), nameof(Slot.ChildIndex));

    static IEnumerable<MethodBase> TargetMethods() {
        var found = PatchTools.Lambdas(typeof(ProtoFluxNodeGroup), "<Rebuild>").Where(m => PatchTools.Calls(m, ChildIndexGetter)).ToList();
        if (found.Count == 0) throw new MissingMethodException(nameof(ProtoFluxNodeGroup), "Rebuild's node sort");
        return found;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code, ChildIndexGetter, AccessTools.Method(typeof(FluxRebuildSort), nameof(Position)));

    static int Position(Slot slot) {
        var positions = _positions;
        if (positions == null || slot.Parent == null) return slot.ChildIndex;
        if (positions.TryGetValue(slot, out var index)) return index;
        var parent = slot.Parent;
        for (var i = 0; i < parent.ChildrenCount; i++) positions[parent[i]] = i;
        return positions.TryGetValue(slot, out index) ? index : -1;
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.Rebuild))]
    static class During {
        static void Prefix(out Dictionary<Slot, int>? __state) {
            __state = _positions;
            _positions = EsperTweaks.On(EsperTweaks.LessLag) ? new Dictionary<Slot, int>(ByRefID<Slot>.Instance) : null;
        }

        static void Finalizer(Dictionary<Slot, int>? __state) => _positions = __state;
    }
}
