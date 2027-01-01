using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cloudtoid.Interprocess;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class Messaging {
    [ThreadStatic] static bool _ownSend;

    static readonly List<(RendererCommand Command, bool Background)> Deferred = new();

    static RenderSystem CurrentRenderSystem => Engine.Current.RenderSystem;

    internal static void SendOwn(RenderiteMessagingHost host, RendererCommand command, bool background) {
        var previous = _ownSend;
        _ownSend = true;
        try { host.SendCommand(command, background); } finally { _ownSend = previous; }
    }

    [HarmonyPatch(typeof(RenderiteMessagingHost), nameof(RenderiteMessagingHost.SendCommand))]
    static class Outgoing {
        static bool Prefix(RenderiteMessagingHost __instance, RendererCommand command, bool isBackground) {
            if (_ownSend || command == null || !Recovery.Engaged) return true;
            StateCache.Remember(command);
            if (Recovery.Phase == Phase.Healthy && Recovery.Generation == 0) return true;
            var rs = CurrentRenderSystem;
            if (Quarantine.TryBlock(rs, command)) return false;
            lock (Recovery.Gate) {
                if (Recovery.Phase == Phase.Down) {
                    if (command is MaterialsUpdateBatch held) CompleteDropped(rs, held);
                    else if (!DropWhileDown(command)) Deferred.Add((command, isBackground));
                    return false;
                }
            }
            if (Recovery.Phase == Phase.Rebuilding && command is MaterialsUpdateBatch batch) {
                CompleteDropped(rs, batch);
                return false;
            }
            if (!FormatGuard.Allow(rs, command)) return false;
            var current = Internals.Host(rs);
            if (!ReferenceEquals(__instance, current)) {
                SendOwn(current, command, isBackground);
                return false;
            }
            return true;
        }
    }

    static bool DropWhileDown(RendererCommand command) =>
        command is FrameSubmitData or FreeSharedMemoryView or VideoTextureStartAudioTrack;

    static void CompleteDropped(RenderSystem rs, MaterialsUpdateBatch batch) =>
        Internals.Answer(rs, new MaterialsUpdateBatchResult { updateBatchId = batch.updateBatchId });

    internal static int FlushDeferred(RenderSystem rs, RenderiteMessagingHost host) {
        var sent = 0;
        var meshes = new Dictionary<int, Mesh>();
        foreach (var mesh in Internals.Live(rs.Meshes)) meshes[mesh.AssetId] = mesh;
        var answered = new HashSet<int>();
        foreach (var (command, background) in Deferred) {
            if (command is RendererInitProgressUpdate or RendererInitFinalizeData or RendererInitData) continue;
            if (command is MeshUploadData upload) {
                if (meshes.TryGetValue(upload.assetId, out var mesh) && Internals.UploadPending(mesh) && answered.Add(upload.assetId))
                    Internals.Answer(rs, new MeshUploadResult { assetId = upload.assetId, instanceChanged = true });
                continue;
            }
            if (Quarantine.TryBlock(rs, command) || !FormatGuard.Allow(rs, command)) continue;
            SendOwn(host, command, background);
            sent++;
        }
        Deferred.Clear();
        return sent;
    }

    internal static void Unblock(RenderiteMessagingHost host) {
        foreach (var manager in new[] { Internals.Primary(host), Internals.Background(host) }) {
            var real = Interlocked.Exchange(ref Internals.Publisher(manager), DropPublisher.Instance);
            if (real != null && real != DropPublisher.Instance)
                Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => { try { real.Dispose(); } catch { } });
        }
    }

    internal static void Retire(RenderiteMessagingHost host) {
        Unblock(host);
        foreach (var manager in new[] { Internals.Primary(host), Internals.Background(host) }) {
            manager.FailureHandler = null!;
            manager.CommandHandler = null!;
            try { manager.Dispose(); } catch { }
        }
    }

    sealed class DropPublisher : IPublisher {
        public static readonly DropPublisher Instance = new();
        public bool TryEnqueue(ReadOnlySpan<byte> message) => true;
        public void Dispose() { }
    }

    [HarmonyPatch(typeof(RenderSystem), "HandleCommand")]
    static class Incoming {
        static bool Prefix(RendererCommand command) {
            if (command is FrameStartData { inputs: { } inputs } && Recovery.Engaged) HeldInput.Seen(inputs);
            if (Recovery.Generation == 0 || command == null) return true;
            if (command is MaterialPropertyIdResult ids && PropertyRemap.TryComplete(ids)) return false;
            AssetRebuild.Confirmed(command);
            return true;
        }

        static int _skipped;
        static Exception? Finalizer(Exception? __exception, RendererCommand command) {
            if (__exception == null || Recovery.Generation == 0) return __exception;
            if (Interlocked.Increment(ref _skipped) <= 10)
                EsperTweaks.LogWarning($"Recovery: the game choked on a renderer reply ({command?.GetType().Name}: {__exception.GetBaseException().Message}), skipped it instead of letting it close the game.");
            return null;
        }
    }
}
