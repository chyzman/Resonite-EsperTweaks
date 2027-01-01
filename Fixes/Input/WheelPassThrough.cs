using Elements.Core;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Fixes.Input;

[HarmonyPatch(typeof(ScrollRect), nameof(ScrollRect.ProcessAxis))]
static class WheelPassThrough {
    static readonly AccessTools.FieldRef<ScrollRect, Rect> ContentRect =
        AccessTools.FieldRefAccess<ScrollRect, Rect>("_cachedContentRect");
    static readonly AccessTools.FieldRef<ScrollRect, Rect> ViewRect =
        AccessTools.FieldRefAccess<ScrollRect, Rect>("_cachedViewportRect");

    internal static bool2 CanScroll(ScrollRect r) => ContentRect(r).size - ViewRect(r).size > 0.001f;

    static bool Prefix(ScrollRect __instance, float2 axis, ref bool __result) {
        var can = CanScroll(__instance);
        if ((can.x && axis.x != 0f) || (can.y && axis.y != 0f)) return true;
        __result = false;
        return false;
    }
}
