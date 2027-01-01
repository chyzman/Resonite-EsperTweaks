using HarmonyLib;

namespace EsperTweaks.Renderer.Fixes;

[HarmonyPatch(typeof(SetMotionVectors), "Start")]
static class SkipMotionVectors {
    static bool Prepare() => Settings.LessLag;

    static bool Prefix() => false;
}
