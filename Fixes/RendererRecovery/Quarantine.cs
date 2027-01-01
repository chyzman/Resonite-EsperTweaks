using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class Quarantine {
    sealed record Entry(int Strikes, DateTime Until, bool Retried);

    static readonly ConcurrentDictionary<AssetKey, Entry> Keys = new();

    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    internal static bool Has(AssetKey key) =>
        !Keys.IsEmpty && Keys.TryGetValue(key, out var held) && (held.Strikes >= 2 || DateTime.UtcNow < held.Until);

    internal static int Strike(AssetKey key) {
        var strikes = Keys.TryGetValue(key, out var held) ? held.Strikes + 1 : 1;
        Keys[key] = new(strikes, DateTime.UtcNow + Timeout, false);
        return strikes;
    }

    internal static DateTime? NextRetry() {
        DateTime? next = null;
        foreach (var entry in Keys.Values)
            if (entry is { Strikes: 1, Retried: false } && (next == null || entry.Until < next)) next = entry.Until;
        return next;
    }

    internal static List<AssetKey> TakeDueForRetry() {
        var now = DateTime.UtcNow;
        var due = new List<AssetKey>();
        foreach (var (key, entry) in Keys)
            if (entry is { Strikes: 1, Retried: false } && now >= entry.Until && Keys.TryUpdate(key, entry with { Retried = true }, entry))
                due.Add(key);
        return due;
    }

    internal static bool TryBlock(RenderSystem rs, RendererCommand command) {
        if (Keys.IsEmpty) return false;
        (AssetKey? key, RendererCommand? reply) found = Textures.Read(command) switch {
            (var key, Textures.Kind.Format, _) => (key, Textures.Result(key, TextureUpdateResultType.FormatSet, instanceChanged: true)),
            (var key, Textures.Kind.Data, _) => (key, Textures.Result(key, TextureUpdateResultType.DataUpload)),
            (var key, Textures.Kind.Properties, var wantsReply) => (key, wantsReply ? Textures.Result(key, TextureUpdateResultType.PropertiesSet) : null),
            _ => command switch {
                MeshUploadData c => (new(Family.Mesh, c.assetId), new MeshUploadResult { assetId = c.assetId, instanceChanged = true }),
                ShaderUpload c => (new(Family.Shader, c.assetId), new ShaderUploadResult { assetId = c.assetId, instanceChanged = true }),
                GaussianSplatUpload c => (new(Family.GaussianSplat, c.assetId), new GaussianSplatResult { assetId = c.assetId, instanceChanged = true }),
                VideoTextureLoad c => (new(Family.Video, c.assetId), null),
                VideoTextureUpdate c => (new(Family.Video, c.assetId), null),
                VideoTextureProperties c => (new(Family.Video, c.assetId), null),
                VideoTextureStartAudioTrack c => (new(Family.Video, c.assetId), null),
                _ => (null, null),
            },
        };
        if (found.key is not AssetKey held || !Has(held)) return false;
        if (found.reply != null) Internals.Answer(rs, found.reply);
        return true;
    }
}
