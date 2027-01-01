using System;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch(typeof(ProtoFluxTool))]
static class FluxHoverHighlight {
    static readonly AccessTools.FieldRef<ProtoFluxTool, SyncRef<ProtoFluxNodeVisual>> Highlighted =
        AccessTools.FieldRefAccess<ProtoFluxTool, SyncRef<ProtoFluxNodeVisual>>("_currentHighlightedNode");
    static readonly Func<Tool, RaycastHit?> GetHit = AccessTools.MethodDelegate<Func<Tool, RaycastHit?>>(AccessTools.Method(typeof(Tool), "GetHit"));

    static bool _keep;

    [HarmonyPatch(nameof(ProtoFluxTool.Update))]
    [HarmonyPrefix]
    static void Before(ProtoFluxTool __instance) {
        _keep = false;
        if (!EsperTweaks.On(EsperTweaks.LessLag)) return;
        var current = Highlighted(__instance).Target;
        if (current == null || !current.IsHighlighted.Value) return;
        _keep = GetHit(__instance)?.Collider?.Slot.GetComponent<ProtoFluxNodeVisual>() == current;
    }

    [HarmonyPatch(nameof(ProtoFluxTool.Update))]
    [HarmonyFinalizer]
    static void After() => _keep = false;

    [HarmonyPatch("RemoveHighlight")]
    [HarmonyPrefix]
    static bool RemoveHighlight() => !_keep;
}
