using System.Collections.Concurrent;
using System.Collections.Generic;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class FormatGuard {
    static readonly ConcurrentDictionary<AssetKey, byte> Formatted = new();
    static readonly ConcurrentDictionary<int, byte> MeshesLaidOut = new();

    internal static void Reset() {
        Formatted.Clear();
        MeshesLaidOut.Clear();
    }

    internal static bool IsFormatted(AssetKey key) => Formatted.ContainsKey(key);

    internal static bool Allow(RenderSystem rs, RendererCommand command) {
        if (Textures.Read(command) is var (key, kind, _)) {
            switch (kind) {
                case Textures.Kind.Format: Formatted[key] = 0; break;
                case Textures.Kind.Unload: Formatted.TryRemove(key, out _); break;
                case Textures.Kind.Data when !Formatted.ContainsKey(key):
                    Internals.Answer(rs, Textures.Result(key, TextureUpdateResultType.DataUpload));
                    return false;
            }
            return true;
        }
        switch (command) {
            case MeshUploadData m:
                if (MeshesLaidOut.TryAdd(m.assetId, 0)) m.uploadHint = Full(m);
                break;
            case MeshUnload u: MeshesLaidOut.TryRemove(u.assetId, out _); break;
        }
        return true;
    }

    static MeshUploadHint Full(MeshUploadData upload) {
        var hint = upload.uploadHint;
        hint[MeshUploadHint.Flag.VertexLayout] = true;
        hint[MeshUploadHint.Flag.SubmeshLayout] = true;
        hint[MeshUploadHint.Flag.Geometry] = true;
        if (upload.buffer.IsEmpty || upload.vertexCount <= 0) return hint;
        foreach (var attribute in upload.vertexAttributes ?? new List<VertexAttributeDescriptor>()) {
            var flag = attribute.attribute switch {
                VertexAttributeType.Position => MeshUploadHint.Flag.Positions,
                VertexAttributeType.Normal => MeshUploadHint.Flag.Normals,
                VertexAttributeType.Tangent => MeshUploadHint.Flag.Tangents,
                VertexAttributeType.Color => MeshUploadHint.Flag.Colors,
                VertexAttributeType.UV0 => MeshUploadHint.Flag.UV0s,
                VertexAttributeType.UV1 => MeshUploadHint.Flag.UV1s,
                VertexAttributeType.UV2 => MeshUploadHint.Flag.UV2s,
                VertexAttributeType.UV3 => MeshUploadHint.Flag.UV3s,
                VertexAttributeType.UV4 => MeshUploadHint.Flag.UV4s,
                VertexAttributeType.UV5 => MeshUploadHint.Flag.UV5s,
                VertexAttributeType.UV6 => MeshUploadHint.Flag.UV6s,
                VertexAttributeType.UV7 => MeshUploadHint.Flag.UV7s,
                _ => (MeshUploadHint.Flag)0,
            };
            if (flag != 0) hint[flag] = true;
        }
        if (upload.boneWeightCount > 0) hint[MeshUploadHint.Flag.BoneWeights] = true;
        if (upload.boneCount > 0) hint[MeshUploadHint.Flag.BindPoses] = true;
        if (upload.blendshapeBuffers is { Count: > 0 }) hint[MeshUploadHint.Flag.Blendshapes] = true;
        return hint;
    }
}
