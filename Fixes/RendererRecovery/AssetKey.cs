using System.Collections.Generic;
using System.Linq;

namespace EsperTweaks.Fixes.RendererRecovery;

enum Family { Texture2D, Texture3D, Cubemap, Mesh, Shader, GaussianSplat, Video, RenderTexture, Desktop }

readonly record struct AssetKey(Family Family, int Id) {
    public override string ToString() => $"{Family} {Id}";

    internal static string Describe<T>(IEnumerable<T> items) {
        var list = items.ToList();
        return string.Join(", ", list.Take(20)) + (list.Count > 20 ? $", and {list.Count - 20} more" : "");
    }
}
