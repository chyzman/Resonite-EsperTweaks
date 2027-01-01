using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FrooxEngine;
using EsperTweaks.Core.Patching;
using EsperTweaks.Fixes.Leaks;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

enum Phase { Healthy, Down, Rebuilding }

static class Recovery {
    static volatile Phase _phase = Phase.Healthy;
    internal static Phase Phase => _phase;

    internal static readonly object Gate = new();

    static int _generation;
    internal static int Generation => Volatile.Read(ref _generation);

    internal static volatile bool GivenUp;

    static int _resumeRequested;
    static int _restartAsked;
    static Attempt? _attempt;
    static readonly Queue<DateTime> RecentCrashes = new();
    static DateTime _beganAt;
    static List<AssetKey> _pendingSuspects = new();

    const int MaxCrashes = 3;
    static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(5);

    internal static bool Enabled => EsperTweaks.On(EsperTweaks.RendererRecovery);

    internal static bool Engaged => _phase != Phase.Healthy || (Enabled && !GivenUp);

    static void SetPhase(Phase phase) {
        lock (Gate) _phase = phase;
    }

    internal sealed class Attempt {
        public readonly CancellationTokenSource Cancel = new();
        public Process? Process;
        public string? FailReason;
        public bool Finished;
        public AssetRebuild.Batch? Assets;

        public void Fail(string reason) {
            if (Finished || Cancel.IsCancellationRequested) return;
            FailReason = reason;
            Cancel.Cancel();
        }
    }

    static bool? _ready;
    static bool Ready() {
        if (_ready is bool known) return known;
        var needed = new[] {
            AccessTools.Method(typeof(RenderSystem), nameof(RenderSystem.WaitForFrameBegin)),
            AccessTools.Method(typeof(RenderSystem), nameof(RenderSystem.SubmitFrame)),
            AccessTools.Method(typeof(RenderManager), "ComputeRenderUpdate"),
            AccessTools.Method(typeof(RenderiteMessagingHost), nameof(RenderiteMessagingHost.SendCommand)),
            AccessTools.Method(typeof(Engine), nameof(Engine.ForceCrash)),
            Internals.HandleCommandMethod,
            Internals.HandleFailureMethod,
            ProviderIntegrated(),
        };
        var unpatched = needed.Count(m => m == null || Harmony.GetPatchInfo(m)?.Owners.Contains(PluginInfo.Guid) != true);
        if (unpatched > 0)
            EsperTweaks.LogError($"Recovery: off, {unpatched} of the game methods it hooks couldn't be patched (probably a game update). The game will just close when the renderer dies, like normal.");
        _ready = unpatched == 0 && Internals.Missing.Count == 0;
        return _ready.Value;
    }

    static MethodInfo? ProviderIntegrated() {
        try { return SharedCode.Method(ProceduralProviders.Open, "AssetIntegrated"); } catch (Exception) { return null; }
    }

    internal static bool Begin(RenderSystem rs, string reason) {
        bool giveUp;
        lock (Gate) {
            if (_phase != Phase.Healthy) return true;
            if (GivenUp || !Enabled || rs.Engine.ShutdownRequested) return false;
            if (!Ready() || !Internals.InitDone(rs)) return false;
            var now = DateTime.UtcNow;
            while (RecentCrashes.Count > 0 && now - RecentCrashes.Peek() > CrashWindow) RecentCrashes.Dequeue();
            var asked = Interlocked.Exchange(ref _restartAsked, 0) != 0;
            if (!asked) RecentCrashes.Enqueue(now);
            giveUp = !asked && RecentCrashes.Count > MaxCrashes;
            if (!giveUp) {
                HeldInput.Prepare();
                _phase = Phase.Down;
                Interlocked.Increment(ref _generation);
                _beganAt = now;
            }
        }
        if (giveUp) {
            GiveUp(rs, $"the renderer died {MaxCrashes + 1} times in {CrashWindow.TotalMinutes:0} minutes");
            return true;
        }
        EsperTweaks.LogWarning($"Recovery: the renderer died ({reason}). Bringing it back...");
        CrashOverlay.Show(rs);
        Task.Run(() => RunAsync(rs));
        return true;
    }

    internal static void RendererExited(RenderSystem rs, Process process) {
        var reason = Internals.ExitDescription(process);
        if (_phase == Phase.Healthy) {
            if (ReferenceEquals(process, rs.RendererProcess)) Begin(rs, reason);
            return;
        }
        var attempt = _attempt;
        if (attempt == null || !ReferenceEquals(process, attempt.Process)) return;
        if (!attempt.Finished) {
            Messaging.Unblock(Internals.Host(rs));
            attempt.Fail($"the new renderer died too ({reason})");
            return;
        }
        if (Interlocked.Exchange(ref _resumeRequested, 0) != 0) {
            SetPhase(Phase.Healthy);
            Begin(rs, $"the new renderer died before it even started drawing ({reason})");
        }
    }

    internal static bool ConnectionFailed(RenderSystem rs, Exception exception) {
        if (GivenUp || rs.Engine.ShutdownRequested) return false;
        if (_phase != Phase.Healthy) {
            _attempt?.Fail($"the connection to the new renderer broke ({exception.GetBaseException().Message})");
            return true;
        }
        EsperTweaks.LogWarning($"Recovery: the connection to the renderer broke ({exception.GetBaseException().Message}), so it's getting replaced.");
        Internals.TryKill(rs.RendererProcess);
        return Begin(rs, "its connection broke");
    }

    static async Task RunAsync(RenderSystem rs) {
        try {
            AssetRebuild.StrikeIfSending();
            var crash = InFlight.Freeze(rs, releaseFrames: true);
            var failures = 0;
            while (true) {
                if (rs.Engine.ShutdownRequested) {
                    EsperTweaks.Log("Recovery: the game's closing, so never mind.");
                    return;
                }
                var attempt = new Attempt();
                _attempt = attempt;
                try {
                    await RunAttempt(rs, attempt, crash);
                    return;
                } catch (Exception e) {
                    attempt.Finished = true;
                    Internals.TryKill(attempt.Process);
                    SetPhase(Phase.Down);
                    if (rs.Engine.ShutdownRequested) return;
                    failures++;
                    EsperTweaks.LogWarning($"Recovery: attempt {failures} failed: {attempt.FailReason ?? e.GetBaseException().Message}");
                    if (failures >= 2) {
                        GiveUp(rs, "it failed twice in a row");
                        return;
                    }
                    crash = crash.After(InFlight.Freeze(rs, releaseFrames: false), attempt.Assets?.Sent ?? new HashSet<AssetKey>());
                }
            }
        } catch (Exception e) {
            EsperTweaks.LogError($"Recovery: broke itself: {e}");
            GiveUp(rs, "recovery itself broke");
        }
    }

    static async Task RunAttempt(RenderSystem rs, Attempt attempt, InFlight.Crash crash) {
        var ct = attempt.Cancel.Token;
        var clock = Stopwatch.StartNew();

        var host = Connection.Replace(rs);
        var process = attempt.Process = await Connection.StartRenderer(rs, host, ct);
        Internals.SetProcess(rs, process);
        var swappedAt = DateTime.UtcNow;
        Detection.Watch(rs, process);
        Messaging.SendOwn(host, Connection.InitData(rs), false);
        Messaging.SendOwn(host, new RendererInitProgressUpdate {
            progress = 1f,
            phase = "Renderer recovery",
            subPhase = "A mink is recovering your renderer :3",
            forceShow = true,
        }, false);
        EsperTweaks.Log($"Recovery: started a new renderer (process {process.Id}), waiting for it to wake up.");
        await Connection.WaitForStartup(rs, process, ct);
        CrashOverlay.Hide();
        Messaging.SendOwn(host, new RendererInitFinalizeData(), false);
        EsperTweaks.Log($"Recovery: the new renderer is up after {clock.Elapsed.TotalSeconds:0.0} s, rebuilding it.");

        await PropertyRemap.Run(host, ct);
        PropertyRemap.ResendLost(host, crash.PropertyRequests);
        int flushed;
        lock (Gate) {
            flushed = Messaging.FlushDeferred(rs, host);
            _phase = Phase.Rebuilding;
        }
        if (flushed > 0) EsperTweaks.Log($"Recovery: sent {flushed} commands the game made while there was no renderer.");
        Connection.ResendSettings(rs);

        var suspects = crash.Suspects.Where(k => !Quarantine.Has(k)).ToList();
        attempt.Assets = new AssetRebuild.Batch();
        await AssetRebuild.Run(rs, attempt.Assets, suspects, ct);
        _pendingSuspects = suspects;

        var settle = swappedAt + TimeSpan.FromSeconds(4) - DateTime.UtcNow;
        if (settle > TimeSpan.Zero) await Task.Delay(settle, ct);
        ct.ThrowIfCancellationRequested();

        attempt.Finished = true;
        Interlocked.Exchange(ref _resumeRequested, 1);
    }

    internal static bool TryResume(RenderSystem rs) {
        if (Interlocked.Exchange(ref _resumeRequested, 0) == 0) return false;
        InFlight.PostponeAmbientProbes(rs.Engine);
        SceneResync.MarkAllWorlds(rs.Engine);
        SetPhase(Phase.Healthy);
        if (rs.FrameIndex >= 120) Messaging.SendOwn(Internals.Host(rs), new RendererEngineReady(), false);
        SceneResync.RefreshMaterials(rs, "after recovery");
        EsperTweaks.Log($"Recovery: back to drawing {(DateTime.UtcNow - _beganAt).TotalSeconds:0.0}s after the renderer died. Fuck yeah.");
        AssetRebuild.AfterResume(rs, _attempt!.Assets!, Interlocked.Exchange(ref _pendingSuspects, new List<AssetKey>()), Generation);
        return true;
    }

    internal static void RestartForSettings() {
        var rs = Engine.Current?.RenderSystem;
        if (rs == null || !Enabled || GivenUp || _phase != Phase.Healthy) return;
        EsperTweaks.Log("Recovery: restarting the renderer so its settings apply.");
        Interlocked.Exchange(ref _restartAsked, 1);
        Internals.TryKill(rs.RendererProcess);
    }

    internal static void GiveUp(RenderSystem rs, string reason) {
        if (GivenUp) return;
        GivenUp = true;
        CrashOverlay.Hide();
        EsperTweaks.LogError($"Recovery: giving up because {reason}. Closing the game like it would've anyway. Oh well...");
        rs.Engine.ForceCrash();
    }
}
