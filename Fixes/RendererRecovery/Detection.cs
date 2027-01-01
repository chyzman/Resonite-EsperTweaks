using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.RendererRecovery;

// Noticing that the renderer died.
static class Detection {
    internal static void Watch(RenderSystem rs, Process? process) {
        if (process == null) return;
        var reported = 0;
        void Exited() {
            if (Interlocked.Exchange(ref reported, 1) == 0) Recovery.RendererExited(rs, process);
        }
        try {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => Exited();
        } catch (Exception e) {
            EsperTweaks.LogWarning($"Recovery: can't watch renderer process {process.Id}, so it'll only notice it dying when the game's watchdog does: {e.GetBaseException().Message}");
            return;
        }
        if (process.HasExited) Exited();
    }

    [HarmonyPatch(typeof(RenderSystem), "SendInitDone")]
    static class WatchFirstRenderer {
        static void Postfix(RenderSystem __instance) {
            Internals.LookUp();
            Watch(__instance, __instance.RendererProcess);
        }

        static void Prepare(MethodBase? original) {
            if (original != null || Engine.Current?.RenderSystem is not { } rs) return;
            Internals.LookUp();
            if (Internals.InitDone != null && Internals.InitDone(rs)) Watch(rs, rs.RendererProcess);
        }
    }

    [HarmonyPatch(typeof(Engine), nameof(Engine.ForceCrash))]
    static class KeepGameOnRendererExit {
        static bool Prefix(Engine __instance) {
            if (!FromWatchdog()) return true;
            StartHeartbeat(__instance);
            if (Recovery.GivenUp || __instance.ShutdownRequested || !Recovery.Engaged) return true;
            if (Recovery.Phase != Phase.Healthy) return false;
            var rs = __instance.RenderSystem;
            return !Recovery.Begin(rs, Internals.ExitDescription(rs.RendererProcess!));
        }

        static bool FromWatchdog() =>
            Internals.Watchdog != null && new StackTrace(false).GetFrames().Any(f => f.GetMethod() is { } m && m.Name == Internals.Watchdog.Name && m.DeclaringType == typeof(RenderSystem));
    }

    [HarmonyPatch(typeof(RenderSystem), "HandleFailure")]
    static class ReplaceOnConnectionFailure {
        static bool Prefix(RenderSystem __instance, Exception exception) =>
            !Recovery.Engaged || !Recovery.ConnectionFailed(__instance, exception);
    }

    static Timer? _heartbeat;

    static void StartHeartbeat(Engine engine) {
        if (engine.BootstrapperManager == null) return;
        var timer = new Timer(_ => {
            if (!engine.ShutdownRequested && !Recovery.GivenUp) engine.BootstrapperManager.SendHeartbeat();
        });
        if (Interlocked.CompareExchange(ref _heartbeat, timer, null) == null) timer.Change(TimeSpan.Zero, TimeSpan.FromSeconds(5));
        else timer.Dispose();
    }
}
