using System.Collections.Generic;
using System.Linq;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class Textures {
    internal enum Kind { Format, Data, Properties, Unload }

    internal static (AssetKey Key, Kind Kind, bool WantsReply)? Read(RendererCommand command) => command switch {
        SetTexture2DFormat c => (new(Family.Texture2D, c.assetId), Kind.Format, true),
        SetTexture2DData c => (new(Family.Texture2D, c.assetId), Kind.Data, true),
        SetTexture2DProperties c => (new(Family.Texture2D, c.assetId), Kind.Properties, c.applyImmediatelly),
        UnloadTexture2D c => (new(Family.Texture2D, c.assetId), Kind.Unload, false),
        SetTexture3DFormat c => (new(Family.Texture3D, c.assetId), Kind.Format, true),
        SetTexture3DData c => (new(Family.Texture3D, c.assetId), Kind.Data, true),
        SetTexture3DProperties c => (new(Family.Texture3D, c.assetId), Kind.Properties, c.applyImmediatelly),
        UnloadTexture3D c => (new(Family.Texture3D, c.assetId), Kind.Unload, false),
        SetCubemapFormat c => (new(Family.Cubemap, c.assetId), Kind.Format, true),
        SetCubemapData c => (new(Family.Cubemap, c.assetId), Kind.Data, true),
        SetCubemapProperties c => (new(Family.Cubemap, c.assetId), Kind.Properties, c.applyImmediatelly),
        UnloadCubemap c => (new(Family.Cubemap, c.assetId), Kind.Unload, false),
        _ => null,
    };

    internal static RendererCommand Result(AssetKey key, TextureUpdateResultType type, bool instanceChanged = false) => key.Family switch {
        Family.Texture2D => new SetTexture2DResult { assetId = key.Id, type = type, instanceChanged = instanceChanged },
        Family.Texture3D => new SetTexture3DResult { assetId = key.Id, type = type, instanceChanged = instanceChanged },
        _ => new SetCubemapResult { assetId = key.Id, type = type, instanceChanged = instanceChanged },
    };

    internal static (AssetKey Key, TextureUpdateResultType Type)? ReadResult(RendererCommand reply) => reply switch {
        SetTexture2DResult r => (new(Family.Texture2D, r.assetId), r.type),
        SetTexture3DResult r => (new(Family.Texture3D, r.assetId), r.type),
        SetCubemapResult r => (new(Family.Cubemap, r.assetId), r.type),
        _ => null,
    };

    internal static IEnumerable<(AssetKey Key, Asset Texture)> Live(RenderSystem rs) =>
        Internals.Live(rs.Texture2Ds).Select(t => (new AssetKey(Family.Texture2D, t.AssetId), (Asset)t))
            .Concat(Internals.Live(rs.Texture3Ds).Select(t => (new AssetKey(Family.Texture3D, t.AssetId), (Asset)t)))
            .Concat(Internals.Live(rs.Cubemaps).Select(t => (new AssetKey(Family.Cubemap, t.AssetId), (Asset)t)));
}
