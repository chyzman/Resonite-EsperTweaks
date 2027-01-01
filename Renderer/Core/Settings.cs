using System;
using System.Collections.Generic;
using System.IO;
using EsperTweaks.Shared;

namespace EsperTweaks.Renderer;

static class Settings {
    internal static bool LessLag;

    internal static bool Foveation;

    internal static bool VrHotswap;

    internal static bool Load(string folder) {
        var path = Path.Combine(folder, RendererLink.SettingsFile);
        if (!File.Exists(path)) return false;
        var values = new Dictionary<string, string>();
        foreach (var raw in File.ReadAllLines(path)) {
            var line = raw.Trim();
            var split = line.IndexOf('=');
            if (line.Length == 0 || line[0] == '#' || split < 0) continue;
            values[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
        }
        if (!values.TryGetValue(RendererLink.Engine, out var engine) || !File.Exists(engine)) return false;
        LessLag = On(RendererLink.LessLag);
        Foveation = On(RendererLink.Foveation);
        VrHotswap = On(RendererLink.VrHotswap);
        return true;

        bool On(string key) => values.TryGetValue(key, out var value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }
}
