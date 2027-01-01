using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Grabbing;

[HarmonyPatch(typeof(Grabber), nameof(Grabber.Update))]
static class TwoHandScaleSnap {
    static readonly AccessTools.FieldRef<Grabber, SyncRef<Grabber>> Other = AccessTools.FieldRefAccess<Grabber, SyncRef<Grabber>>("_scaleReference");
    static readonly AccessTools.FieldRef<Grabber, Sync<float3>> BaseScale = AccessTools.FieldRefAccess<Grabber, Sync<float3>>("_baseScale");
    static readonly AccessTools.FieldRef<Grabber, Sync<float>> BaseDistance = AccessTools.FieldRefAccess<Grabber, Sync<float>>("_baseDistance");
    static readonly ConditionalWeakTable<Grabber, StrongBox<bool>> Snapped = new();

    static void Postfix(Grabber __instance) {
        var other = Other(__instance).Target;
        var percent = EsperTweaks.Get(EsperTweaks.TwoHandScaleSnap);
        if (other == null || percent <= 0f || BaseDistance(__instance).Value <= 0f) return;
        var band = MathX.Min(percent, 90f) / 100f;
        var ratio = MathX.Distance(__instance.HolderSlot.GlobalPosition, other.HolderSlot.GlobalPosition) / BaseDistance(__instance).Value;
        var inside = MathX.Abs(ratio - 1f) <= band;
        var adjusted = inside ? 1f : ratio > 1f ? ratio / (1f + band) : ratio / (1f - band);
        other.HolderSlot.LocalScale = BaseScale(__instance).Value * adjusted;

        var snapped = Snapped.GetOrCreateValue(__instance);
        if (inside && !snapped.Value) __instance.HolderSlot.TryVibrateShort();
        snapped.Value = inside;
    }
}
