using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class InFlight {
    internal sealed record Crash(HashSet<AssetKey> Suspects, List<(int RequestId, List<string> Names)> PropertyRequests) {
        internal Crash After(Crash next, IReadOnlySet<AssetKey> rebuildSent) =>
            new(Suspects.Concat(next.Suspects.Where(k => !rebuildSent.Contains(k))).ToHashSet(), next.PropertyRequests);
    }

    internal static Crash Freeze(RenderSystem rs, bool releaseFrames) {
        Internals.SetState(rs, RendererState.StartingUp);
        Messaging.Unblock(Internals.Host(rs));

        var suspects = new HashSet<AssetKey>();
        var replies = new List<RendererCommand>();

        foreach (var (key, texture) in Textures.Live(rs))
            if (Internals.TextureResultFlags(texture) is var flags and not 0) {
                suspects.Add(key);
                replies.Add(Textures.Result(key, (TextureUpdateResultType)flags, instanceChanged: true));
            }
        foreach (var m in Internals.Live(rs.Meshes))
            if (Internals.UploadPending(m)) {
                suspects.Add(new(Family.Mesh, m.AssetId));
                replies.Add(new MeshUploadResult { assetId = m.AssetId, instanceChanged = true });
            }
        foreach (var s in Internals.Live(rs.Shaders))
            if (Internals.UploadPending(s)) {
                suspects.Add(new(Family.Shader, s.AssetId));
                replies.Add(new ShaderUploadResult { assetId = s.AssetId, instanceChanged = true });
            }
        foreach (var g in Internals.Live(rs.GaussianSplats))
            if (Internals.UploadPending(g)) {
                suspects.Add(new(Family.GaussianSplat, g.AssetId));
                replies.Add(new GaussianSplatResult { assetId = g.AssetId, instanceChanged = true });
            }
        foreach (var v in Internals.Live(rs.VideoTextures))
            if (Internals.VideoOpening(v))
                suspects.Add(new(Family.Video, v.AssetId));
        foreach (var r in Internals.Live(rs.RenderTextures))
            if (Internals.UploadPending(r))
                replies.Add(new RenderTextureResult { assetId = r.AssetId, instanceChanged = true });

        foreach (var b in Internals.Live(rs.PointBuffers))
            if (Internals.UploadPending(b)) replies.Add(new PointRenderBufferConsumed { assetId = b.AssetId });
        foreach (var b in Internals.Live(rs.TrailBuffers))
            if (Internals.UploadPending(b)) replies.Add(new TrailRenderBufferConsumed { assetId = b.AssetId });
        foreach (var l in Internals.Live(rs.LightBuffers))
            if (Internals.UploadPending(l)) replies.Add(new LightsBufferRendererConsumed { globalUniqueId = l.GlobalUniqueId });

        var materials = rs.Materials;
        var running = (Dictionary<int, MaterialUpdateData>)Internals.MaterialUpdates.Get(materials)!;
        lock (running) replies.AddRange(running.Keys.Select(id => (RendererCommand)new MaterialsUpdateBatchResult { updateBatchId = id }));
        var propertyRequests = new List<(int, List<string>)>();
        var initRequests = (Dictionary<int, MaterialPropertyInitHandler>)Internals.PropertyRequests.Get(materials)!;
        lock (initRequests)
            foreach (var (id, handler) in initRequests)
                if (Internals.PropertyRequestNames.Get(handler) is List<MaterialProperty> props)
                    propertyRequests.Add((id, props.Select(p => p.Name).ToList()));

        var readbacks = rs.TextureReadbackManager;
        lock (Internals.ReadbacksLock.Get(readbacks)!) {
            var queued = ((List<TextureReadbackTask>)Internals.ReadbacksQueued.Get(readbacks)!).Select(t => t.readbackTaskId).ToHashSet();
            foreach (int id in ((IDictionary)Internals.ReadbacksSent.Get(readbacks)!).Keys)
                if (!queued.Contains(id)) replies.Add(new TextureReadbackResult { readbackTaskId = id, success = false });
        }
        var probeTasks = (IDictionary)Internals.ProbeRenders.Get(rs.ReflectionProbeRenderManager)!;
        lock (probeTasks)
            foreach (int id in probeTasks.Keys) replies.Add(new ReflectionProbeRenderResult { renderTaskId = id, success = false });
        var icons = Internals.WindowIconRequests(rs);
        lock (icons) replies.AddRange(icons.Keys.Select(id => (RendererCommand)new SetWindowIconResult { requestId = id, success = false }));

        PostponeAmbientProbes(rs.Engine);
        Internals.Answer(rs, replies);
        if (releaseFrames) Internals.FrameStartEvent(rs).Set(); // the engine is stuck waiting for a frame

        if (replies.Count > 0) EsperTweaks.Log($"Recovery: answered {replies.Count} requests the dead renderer left hanging.");
        if (suspects.Count > 0) EsperTweaks.Log($"Recovery: these were loading when it died, one of them might be the culprit, so they go last: {AssetKey.Describe(suspects)}");
        return new Crash(suspects, propertyRequests);
    }
    
    internal static void PostponeAmbientProbes(Engine engine) {
        var worlds = new List<World>();
        engine.WorldManager.GetWorlds(worlds);
        foreach (var world in worlds) {
            try {
                var manager = world.Render.ReflectionProbeSH2s;
                if (Internals.AmbientProbeTasks.Get(manager) is not SharedMemoryBlockLease<ReflectionProbeSH2Task> tasks) continue;
                var span = tasks.Data;
                for (var i = 0; i < span.Length && span[i].renderableIndex >= 0; i++)
                    if (span[i].result == ComputeResult.Scheduled) span[i].result = ComputeResult.Postpone;
            } catch (Exception e) {
                EsperTweaks.LogWarning($"Recovery: couldn't reschedule the ambient light probes in {world.Name}: {e.GetBaseException().Message}");
            }
        }
    }
}
