using System.Threading;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class Suspension {
    [HarmonyPatch(typeof(RenderSystem), nameof(RenderSystem.WaitForFrameBegin))]
    static class FramesWithoutRenderer {
        static bool Prefix(RenderSystem __instance, ref FrameStartData? __result) {
            if (Recovery.Phase == Phase.Healthy || Recovery.TryResume(__instance)) return true;
            HeldInput.Replay(__instance.Engine.InputInterface);
            __result = null;
            Thread.Sleep(16);
            return false;
        }
    }

    [HarmonyPatch(typeof(RenderSystem), nameof(RenderSystem.SubmitFrame))]
    static class NoFramesWithoutRenderer {
        static bool Prefix() => Recovery.Phase == Phase.Healthy;
    }

    [HarmonyPatch(typeof(RenderManager), "ComputeRenderUpdate")]
    static class NoSceneChangesWithoutRenderer {
        static bool Prefix(RenderManager __instance) {
            if (Recovery.Phase != Phase.Healthy) {
                Internals.StagedUpdate(__instance) = null!;
                return false;
            }
            if (Recovery.Generation > 0) SceneResync.EnsureCurrent(__instance);
            return true;
        }
    }
}
