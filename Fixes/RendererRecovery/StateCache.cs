using System.Collections.Concurrent;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class StateCache {
    internal readonly record struct Texture2DState(TextureFilterMode Filter, int Aniso, TextureWrapMode WrapU, TextureWrapMode WrapV, float Bias, bool Readable);
    internal readonly record struct Texture3DState(TextureFilterMode Filter, int Aniso, TextureWrapMode WrapU, TextureWrapMode WrapV, TextureWrapMode WrapW, bool Readable);
    internal readonly record struct CubemapState(TextureFilterMode Filter, int Aniso);
    internal readonly record struct MeshState(bool Dynamic, bool Readable);

    static readonly Texture2DState Default2D = new(TextureFilterMode.Bilinear, 8, TextureWrapMode.Repeat, TextureWrapMode.Repeat, 0f, false);
    static readonly Texture3DState Default3D = new(TextureFilterMode.Bilinear, 8, TextureWrapMode.Repeat, TextureWrapMode.Repeat, TextureWrapMode.Repeat, false);
    static readonly CubemapState DefaultCubemap = new(TextureFilterMode.Bilinear, 8);

    static readonly ConcurrentDictionary<int, Texture2DState> Textures2D = new();
    static readonly ConcurrentDictionary<int, Texture3DState> Textures3D = new();
    static readonly ConcurrentDictionary<int, CubemapState> Cubemaps = new();
    internal static readonly ConcurrentDictionary<int, MeshState> Meshes = new();
    internal static readonly ConcurrentDictionary<int, string> ShaderFiles = new();
    internal static readonly ConcurrentDictionary<int, SetRenderTextureFormat> RenderTextures = new();
    internal static readonly ConcurrentDictionary<int, int> Desktops = new();
    internal static readonly ConcurrentDictionary<int, VideoTextureLoad> VideoLoads = new();
    internal static readonly ConcurrentDictionary<int, VideoTextureProperties> VideoProperties = new();

    internal static Texture2DState Texture2D(int id) => Textures2D.TryGetValue(id, out var s) ? s : Default2D;
    internal static Texture3DState Texture3D(int id) => Textures3D.TryGetValue(id, out var s) ? s : Default3D;
    internal static CubemapState Cubemap(int id) => Cubemaps.TryGetValue(id, out var s) ? s : DefaultCubemap;

    internal static void Remember(RendererCommand command) {
        switch (command) {
            case SetTexture2DProperties p:
                Textures2D[p.assetId] = Texture2D(p.assetId) with { Filter = p.filterMode, Aniso = p.anisoLevel, WrapU = p.wrapU, WrapV = p.wrapV, Bias = p.mipmapBias };
                break;
            case SetTexture2DData d: Textures2D[d.assetId] = Texture2D(d.assetId) with { Readable = d.hint.readable }; break;
            case UnloadTexture2D u: Textures2D.TryRemove(u.assetId, out _); break;

            case SetTexture3DProperties p:
                Textures3D[p.assetId] = Texture3D(p.assetId) with { Filter = p.filterMode, Aniso = p.anisoLevel, WrapU = p.wrapU, WrapV = p.wrapV, WrapW = p.wrapW };
                break;
            case SetTexture3DData d: Textures3D[d.assetId] = Texture3D(d.assetId) with { Readable = d.hint.readable }; break;
            case UnloadTexture3D u: Textures3D.TryRemove(u.assetId, out _); break;

            case SetCubemapProperties p: Cubemaps[p.assetId] = new(p.filterMode, p.anisoLevel); break;
            case UnloadCubemap u: Cubemaps.TryRemove(u.assetId, out _); break;

            case MeshUploadData m:
                Meshes[m.assetId] = new(m.uploadHint[MeshUploadHint.Flag.Dynamic], m.uploadHint[MeshUploadHint.Flag.Readable]);
                break;
            case MeshUnload u: Meshes.TryRemove(u.assetId, out _); break;

            case ShaderUpload s: ShaderFiles[s.assetId] = s.file; break;
            case ShaderUnload u: ShaderFiles.TryRemove(u.assetId, out _); break;

            case SetRenderTextureFormat r:
                RenderTextures[r.assetId] = new SetRenderTextureFormat {
                    assetId = r.assetId, size = r.size, depth = r.depth, filterMode = r.filterMode,
                    anisoLevel = r.anisoLevel, wrapU = r.wrapU, wrapV = r.wrapV,
                };
                break;
            case UnloadRenderTexture u: RenderTextures.TryRemove(u.assetId, out _); break;

            case SetDesktopTextureProperties d: Desktops[d.assetId] = d.displayIndex; break;
            case UnloadDesktopTexture u: Desktops.TryRemove(u.assetId, out _); break;

            case VideoTextureLoad v:
                VideoLoads[v.assetId] = new VideoTextureLoad {
                    assetId = v.assetId, source = v.source, additionalSource = v.additionalSource,
                    overrideEngine = v.overrideEngine, mimeType = v.mimeType, isStream = v.isStream,
                    audioSystemSampleRate = v.audioSystemSampleRate,
                };
                break;
            case VideoTextureProperties v:
                VideoProperties[v.assetId] = new VideoTextureProperties {
                    assetId = v.assetId, filterMode = v.filterMode, anisoLevel = v.anisoLevel, wrapU = v.wrapU, wrapV = v.wrapV,
                };
                break;
            case UnloadVideoTexture u:
                VideoLoads.TryRemove(u.assetId, out _);
                VideoProperties.TryRemove(u.assetId, out _);
                break;
        }
    }
}
