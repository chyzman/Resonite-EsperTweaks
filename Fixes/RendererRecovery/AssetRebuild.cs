using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Elements.Assets;
using EsperTweaks.Core.Patching;
using EsperTweaks.Fixes.Leaks;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class AssetRebuild {
    static readonly ConcurrentDictionary<AssetKey, TaskCompletionSource> Awaiting = new();

    internal sealed class Batch {
        readonly ConcurrentDictionary<string, int> _counts = new();
        readonly ConcurrentDictionary<AssetKey, Task> _expected = new();
        readonly ConcurrentDictionary<AssetKey, byte> _streaming = new();
        internal readonly List<Asset> Reloads = new();
        internal readonly List<Task> ThroughProviders = new();

        internal void Count(string what) => _counts.AddOrUpdate(what, 1, (_, n) => n + 1);

        internal string Summary() => string.Join(", ", _counts.Select(p => $"{p.Value} {p.Key}"));

        internal void Expect(AssetKey key, bool streaming = false) {
            _expected[key] = Awaiting.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            if (streaming) _streaming[key] = 0;
        }

        internal IReadOnlySet<AssetKey> Sent => _expected.Keys.ToHashSet();
        internal IEnumerable<Task> All => _expected.Values;
        internal IEnumerable<Task> Blocking => _expected.Where(p => !_streaming.ContainsKey(p.Key)).Select(p => p.Value);
        internal List<KeyValuePair<AssetKey, Task>> Unconfirmed(bool blockingOnly) =>
            _expected.Where(p => !p.Value.IsCompleted && !(blockingOnly && _streaming.ContainsKey(p.Key))).ToList();
    }

    internal static void Confirmed(RendererCommand reply) {
        if (Awaiting.IsEmpty) return;
        AssetKey? key = Textures.ReadResult(reply) is { } texture
            ? ((texture.Type & TextureUpdateResultType.FormatSet) != 0 ? texture.Key : null)
            : reply switch {
                MeshUploadResult r => new AssetKey(Family.Mesh, r.assetId),
                ShaderUploadResult r => new AssetKey(Family.Shader, r.assetId),
                GaussianSplatResult r => new AssetKey(Family.GaussianSplat, r.assetId),
                VideoTextureReady r => new AssetKey(Family.Video, r.assetId),
                RenderTextureResult r => new AssetKey(Family.RenderTexture, r.assetId),
                _ => null,
            };
        if (key is { } k) Forget(k);
    }

    static void Forget(AssetKey key) {
        if (Awaiting.TryRemove(key, out var waiter)) waiter.TrySetResult();
    }

    internal static async Task Run(RenderSystem rs, Batch batch, List<AssetKey> suspects, CancellationToken ct) {
        foreach (var key in Awaiting.Keys) Forget(key);
        var later = suspects.ToHashSet();
        Rebuild(rs, key => !later.Contains(key) && !Quarantine.Has(key), batch, ct);
        var summary = batch.Summary();
        EsperTweaks.Log($"Recovery: sending assets again: {(summary.Length > 0 ? summary : "none")}{(batch.Reloads.Count > 0 ? $", {batch.Reloads.Count} reloading from the cache" : "")}.");
        await Finish(batch, ct);
        await WaitFor(batch.Blocking, TimeSpan.FromSeconds(10), ct);
        var missing = batch.Unconfirmed(blockingOnly: true);
        if (missing.Count > 0)
            EsperTweaks.LogWarning($"Recovery: the new renderer didn't confirm {missing.Count} assets within 10s, going ahead anyway: {AssetKey.Describe(missing.Select(p => p.Key))}");
    }

    internal static void AfterResume(RenderSystem rs, Batch batch, List<AssetKey> suspects, int generation) {
        WatchStragglers(rs, batch, generation);
        SendSuspectsLater(rs, suspects, generation);
    }

    static readonly object SendingLock = new();
    static AssetKey? _sending;

    internal static void StrikeIfSending() {
        AssetKey key;
        lock (SendingLock) {
            if (_sending is not { } sending) return;
            key = sending;
            _sending = null;
        }
        var strikes = Quarantine.Strike(key);
        EsperTweaks.LogWarning(strikes >= 2
            ? $"Recovery: {key} killed the renderer again, just gonna not send it again"
            : $"Recovery: the renderer died while {key} was being sent. Holding it back for {Quarantine.Timeout.TotalMinutes:0} minutes.");
    }

    static void SendSuspectsLater(RenderSystem rs, List<AssetKey> keys, int generation) {
        Task.Run(async () => {
            try {
                if (keys.Count > 0) {
                    await SendOneAtATime(rs, keys, generation);
                    if (Recovery.Generation == generation) EsperTweaks.Log($"Recovery: the {keys.Count} assets that were loading at the crash went through fine.");
                }
                while (Recovery.Generation == generation && Quarantine.NextRetry() is { } next) {
                    var wait = next - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait);
                    if (Recovery.Generation != generation) return;
                    var due = Quarantine.TakeDueForRetry();
                    if (due.Count == 0) continue;
                    EsperTweaks.Log($"Recovery: giving {AssetKey.Describe(due)} another chance.");
                    await SendOneAtATime(rs, due, generation);
                }
            } catch (Exception e) { EsperTweaks.LogWarning($"Recovery: sending quarantined assets broke: {e.GetBaseException().Message}"); }
        });
    }

    static async Task SendOneAtATime(RenderSystem rs, List<AssetKey> keys, int generation) {
        foreach (var key in keys) {
            if (Recovery.Generation != generation || Recovery.Phase != Phase.Healthy) return;
            lock (SendingLock) _sending = key;
            var one = new Batch();
            Rebuild(rs, k => k == key, one, CancellationToken.None);
            await Finish(one, CancellationToken.None);
            await WaitFor(one.All, TimeSpan.FromSeconds(10), CancellationToken.None);
            lock (SendingLock) _sending = null;
        }
    }

    static async Task Finish(Batch batch, CancellationToken ct) {
        await ReloadWhenIdle(batch, ct);
        await Task.WhenAll(batch.ThroughProviders).WaitAsync(ct);
    }

    static async Task WaitFor(IEnumerable<Task> confirmations, TimeSpan timeout, CancellationToken ct) {
        try { await Task.WhenAll(confirmations.ToList()).WaitAsync(timeout, ct); } catch (TimeoutException) { }
    }

    static void Rebuild(RenderSystem rs, Func<AssetKey, bool> include, Batch batch, CancellationToken ct) {
        void Try(string what, object asset, Action rebuild) {
            try { rebuild(); } catch (Exception e) { EsperTweaks.LogWarning($"Recovery: couldn't send {what} {asset} again: {e.GetBaseException().Message}"); }
        }

        foreach (var shader in Internals.Live(rs.Shaders)) {
            var key = new AssetKey(Family.Shader, shader.AssetId);
            if (!include(key) || Internals.UploadPending(shader)) continue;
            if (StateCache.ShaderFiles.TryGetValue(shader.AssetId, out var file)) {
                Try("shader", shader, () => {
                    batch.Expect(key);
                    Internals.SendAssetUpdate(rs, new ShaderUpload { assetId = shader.AssetId, file = file });
                    batch.Count("shaders");
                });
            }
            else if (shader.AssetURL != null && shader.LoadedVariant is { VariantManager: false }) batch.Reloads.Add(shader);
        }

        foreach (var (key, texture) in Textures.Live(rs)) {
            if (!include(key)) continue;
            if (TextureData(texture) is { BufferExists: true, Buffer: SharedMemoryBlockLease<byte> })
                Try("texture", texture, () => {
                    if (UploadData(texture, key, batch, ct, done => UploadTexture(texture, done))) batch.Count("textures");
                });
            else if (texture.AssetURL != null) batch.Reloads.Add(texture);
        }

        foreach (var target in Internals.Live(rs.RenderTextures)) {
            var key = new AssetKey(Family.RenderTexture, target.AssetId);
            if (!include(key) || !StateCache.RenderTextures.TryGetValue(target.AssetId, out var format)) continue;
            Try("render texture", target, () => {
                batch.Expect(key);
                Internals.SendAssetUpdate(rs, format);
                batch.Count("render textures");
            });
        }

        foreach (var desktop in Internals.Live(rs.DesktopTextures)) {
            if (!include(new AssetKey(Family.Desktop, desktop.AssetId)) || !StateCache.Desktops.TryGetValue(desktop.AssetId, out var display)) continue;
            Try("desktop view", desktop, () => {
                Internals.SendAssetUpdate(rs, new SetDesktopTextureProperties { assetId = desktop.AssetId, displayIndex = display });
                batch.Count("desktop views");
            });
        }

        foreach (var video in Internals.Live(rs.VideoTextures)) {
            var key = new AssetKey(Family.Video, video.AssetId);
            if (!include(key) || !StateCache.VideoLoads.TryGetValue(video.AssetId, out var load)) continue;
            Try("video", video, () => {
                Internals.VideoTrackIndex.Set(video, -1);
                batch.Expect(key, streaming: true);
                Internals.SendAssetUpdate(rs, load);
                if (StateCache.VideoProperties.TryGetValue(video.AssetId, out var properties)) Internals.SendAssetUpdate(rs, properties);
                batch.Count("videos");
            });
        }

        foreach (var mesh in Internals.Live(rs.Meshes)) {
            var key = new AssetKey(Family.Mesh, mesh.AssetId);
            if (!include(key)) continue;
            if (mesh.Data != null)
                Try("mesh", mesh, () => {
                    if (UploadData(mesh, key, batch, ct, done => UploadMesh(mesh, done))) batch.Count("meshes");
                });
            else if (mesh.AssetURL != null) batch.Reloads.Add(mesh);
        }

        foreach (var splat in Internals.Live(rs.GaussianSplats)) {
            var key = new AssetKey(Family.GaussianSplat, splat.AssetId);
            if (include(key) && splat.AssetURL != null) batch.Reloads.Add(splat);
        }
    }

    static Bitmap? TextureData(Asset texture) => texture switch {
        Texture2D t => t.Data,
        Texture3D t => t.Data,
        Cubemap t => t.Data,
        _ => null,
    };

    static void UploadTexture(Asset texture, AssetIntegrated done) {
        switch (texture) {
            case Texture2D t:
                var s2 = StateCache.Texture2D(t.AssetId);
                t.SetFromBitmap2D(t.Data, new TextureUploadHint { readable = s2.Readable }, s2.Filter, s2.Aniso, s2.WrapU, s2.WrapV, s2.Bias, done);
                break;
            case Texture3D t:
                var s3 = StateCache.Texture3D(t.AssetId);
                t.SetFromBitmap3D(t.Data, new Texture3DUploadHint(s3.Readable), s3.Filter, s3.Aniso, s3.WrapU, s3.WrapV, s3.WrapW, done);
                break;
            case Cubemap t:
                var sc = StateCache.Cubemap(t.AssetId);
                t.SetFromBitmapCube(t.Data, sc.Filter, sc.Aniso, done);
                break;
        }
    }

    static bool UploadData(Asset asset, AssetKey key, Batch batch, CancellationToken ct, Action<AssetIntegrated> upload) {
        if (asset.Owner is Component owner && PatchTools.GenericBase(owner.GetType(), ProceduralProviders.Open) != null) {
            batch.ThroughProviders.Add(UploadThroughProvider(owner, key, batch, upload, ct));
            return true;
        }
        if (Internals.UploadPending(asset)) return false;
        batch.Expect(key);
        upload(_ => { });
        return true;
    }

    static async Task UploadThroughProvider(Component owner, AssetKey key, Batch batch, Action<AssetIntegrated> upload, CancellationToken ct) {
        var members = ProceduralProviders.Of(owner.GetType());
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        TimeSpan Left() => DateTime.UtcNow < deadline ? deadline - DateTime.UtcNow : TimeSpan.Zero;
        try {
            while (!owner.IsRemoved) {
                var finished = ProceduralProviders.NextUpdateFinished(owner);
                var done = await Claim(owner, members, Left(), ct);
                if (done != null) {
                    try {
                        batch.Expect(key);
                        upload(done);
                    } catch (Exception e) {
                        Forget(key);
                        done(true);
                        EsperTweaks.LogWarning($"Recovery: couldn't send {key} again: {e.GetBaseException().Message}");
                    }
                    return;
                }
                await finished.WaitAsync(Left(), ct);
            }
        } catch (TimeoutException) {
            EsperTweaks.LogWarning($"Recovery: gave up on sending {key} again, its component never finished its own update in 60s.");
        } finally {
            ProceduralProviders.StopWaiting(owner);
        }
    }

    static async Task<AssetIntegrated?> Claim(Component owner, ProceduralProviders.Members members, TimeSpan timeout, CancellationToken ct) {
        var state = 0; // 0 = new, 1 = ran (or running), 2 = abandoned
        var result = new TaskCompletionSource<AssetIntegrated?>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.World.RunSynchronously(() => {
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
            try {
                if (owner.IsRemoved || members.Running.GetValue(owner) is true) result.TrySetResult(null);
                else {
                    members.Running.SetValue(owner, true);
                    result.TrySetResult((AssetIntegrated)Delegate.CreateDelegate(typeof(AssetIntegrated), owner, members.Integrated));
                }
            } catch (Exception e) { result.TrySetException(e); }
        });
        try {
            return await result.Task.WaitAsync(timeout, ct);
        } catch (Exception e) when (e is TimeoutException or OperationCanceledException) {
            if (Interlocked.CompareExchange(ref state, 2, 0) == 0) throw;
            (await result.Task)?.Invoke(false);
            throw;
        }
    }

    static void UploadMesh(Mesh mesh, AssetIntegrated done) {
        mesh.RequestRead(_ => {
            var data = mesh.Data;
            if (data == null) {
                done(false);
                return;
            }
            var hint = default(MeshUploadHint);
            hint.SetFromMesh(data);
            if (StateCache.Meshes.TryGetValue(mesh.AssetId, out var s)) {
                hint[MeshUploadHint.Flag.Dynamic] = s.Dynamic;
                hint[MeshUploadHint.Flag.Readable] = s.Readable;
            }
            Internals.FreeMeshBuffer(mesh);
            mesh.SetFromMeshX(data, hint, null, changed => {
                if (mesh.AssetURL != null) Internals.FreeMeshBuffer(mesh);
                done(changed);
            });
        });
    }

    static async Task ReloadWhenIdle(Batch batch, CancellationToken ct) {
        var assets = batch.Reloads;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (assets.Count > 0 && DateTime.UtcNow < deadline) {
            for (var i = assets.Count - 1; i >= 0; i--) {
                var asset = assets[i];
                if (Internals.IsLoading(asset)) continue;
                assets.RemoveAt(i);
                if (asset.LoadState is AssetLoadState.Failed or AssetLoadState.Unloaded) continue;
                try {
                    switch (asset) {
                        case Texture2D or Texture3D or Cubemap: ReloadTexture(batch, asset); break;
                        case Mesh m when m.Data != null:
                            if (Internals.UploadPending(m)) break;
                            batch.Expect(new(Family.Mesh, m.AssetId));
                            UploadMesh(m, _ => { });
                            break;
                        case Mesh m: batch.Expect(new(Family.Mesh, m.AssetId)); Internals.ForceAssetUpdate(m); break;
                        case Shader s: batch.Expect(new(Family.Shader, s.AssetId)); Internals.ForceAssetUpdate(s); break;
                        case GaussianSplat g: batch.Expect(new(Family.GaussianSplat, g.AssetId)); Internals.ForceAssetUpdate(g); break;
                    }
                } catch (Exception e) {
                    EsperTweaks.LogWarning($"Recovery: couldn't reload {asset}: {e.GetBaseException().Message}");
                }
            }
            if (assets.Count > 0) await Task.Delay(100, ct);
        }
        if (assets.Count > 0) EsperTweaks.LogWarning($"Recovery: {assets.Count} assets were still loading after 60s, so they didn't get reloaded: {AssetKey.Describe(assets)}");
    }

    static void ReloadTexture(Batch batch, Asset texture) {
        var key = new AssetKey(texture switch { Texture2D => Family.Texture2D, Texture3D => Family.Texture3D, _ => Family.Cubemap }, ((IRendererAsset)texture).AssetId);
        if (FormatGuard.IsFormatted(key)) return;
        Internals.ForgetTextureData(texture);
        batch.Expect(key, streaming: true);
        Internals.ForceAssetUpdate(texture);
    }

    static void WatchStragglers(RenderSystem rs, Batch batch, int generation) {
        var waiting = batch.Unconfirmed(blockingOnly: false);
        if (waiting.Count == 0) return;
        Task.Run(async () => {
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
            var remaining = waiting.Select(p => p.Value).ToList();
            var lastWave = DateTime.UtcNow;
            var waves = 0;
            while (remaining.Count > 0 && Recovery.Generation == generation) {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                try { await Task.WhenAny(remaining).WaitAsync(left); } catch (TimeoutException) { break; }
                var gap = lastWave + TimeSpan.FromSeconds(1.5) - DateTime.UtcNow;
                if (gap > TimeSpan.Zero) await Task.Delay(gap);
                remaining.RemoveAll(t => t.IsCompleted);
                if (remaining.Count == 0 || Recovery.Generation != generation) break;
                SceneResync.RefreshMaterials(rs, null);
                (lastWave, waves) = (DateTime.UtcNow, waves + 1);
            }
            if (Recovery.Generation != generation) return;
            var never = waiting.Where(p => !p.Value.IsCompleted).Select(p => p.Key).ToList();
            SceneResync.RefreshMaterials(rs, $"{waiting.Count - never.Count} assets came in after drawing resumed, {waves + 1} waves");
            if (never.Count > 0) EsperTweaks.LogWarning($"Recovery: the new renderer never confirmed {never.Count} assets, they might look broken: {AssetKey.Describe(never)}");
            foreach (var key in never) Forget(key);
        });
    }
}
