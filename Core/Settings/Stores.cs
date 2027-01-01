using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace EsperTweaks.Core.Settings;

interface ISettingsStore {
    string Loader { get; }
    T Get<T>(Setting<T> setting) where T : struct;
    void Set<T>(Setting<T> setting, T value) where T : struct;
    event Action? Changed;
}

sealed class SaveSoon {
    readonly System.Threading.Timer _timer;

    public SaveSoon(Action save) => _timer = new System.Threading.Timer(_ => {
        try { save(); } catch (Exception e) { EsperTweaks.LogWarning($"Settings: couldn't save settings ({e.Message})"); }
    });

    public void Request() => _timer.Change(1000, System.Threading.Timeout.Infinite);
}

static class SettingsImport {
    internal const string RmlFileName = "EsperTweaks.json";
    internal const string BepInExFileName = PluginInfo.Guid + ".cfg";

    internal static string RmlFile => Path.Combine(AppContext.BaseDirectory, "rml_config", RmlFileName);

    internal static string? BepInExFile {
        get {
            var paths = Type.GetType("BepInEx.Paths, BepInEx.Core");
            var folder = paths?.GetProperty("ConfigPath")?.GetValue(null) as string;
            return folder == null ? null : Path.Combine(folder, BepInExFileName);
        }
    }

    internal static Dictionary<string, string> FromRml() {
        var values = new Dictionary<string, string>();
        try {
            if (!File.Exists(RmlFile)) return values;
            using var json = JsonDocument.Parse(File.ReadAllText(RmlFile));
            if (!json.RootElement.TryGetProperty("values", out var stored)) return values;
            foreach (var property in stored.EnumerateObject())
                values[property.Name] = property.Value.ValueKind switch {
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => property.Value.GetRawText(),
                    _ => property.Value.ToString(),
                };
        } catch (Exception e) { EsperTweaks.LogWarning($"Settings: couldn't read RML settings ({e.Message})"); }
        return values;
    }

    internal static Dictionary<string, string> FromBepInEx() {
        var values = new Dictionary<string, string>();
        try {
            var file = BepInExFile;
            if (file == null || !File.Exists(file)) return values;
            foreach (var raw in File.ReadAllLines(file)) {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == '[') continue;
                var split = line.IndexOf('=');
                if (split > 0) values[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
            }
        } catch (Exception e) { EsperTweaks.LogWarning($"Settings: couldn't read BepInEx settings ({e.Message})"); }
        return values;
    }

    internal static void Apply(ISettingsStore store, Dictionary<string, string> values, string from) {
        if (values.Count == 0) return;
        var taken = 0;
        foreach (var setting in EsperTweaks.Options) {
            if (!values.TryGetValue(setting.Key, out var text)) continue;
            switch (setting) {
                case Setting<bool> b when bool.TryParse(text, out var on): store.Set(b, on); taken++; break;
                case Setting<float> f when float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number): store.Set(f, number); taken++; break;
            }
        }
        if (taken > 0) EsperTweaks.Log($"Settings: migrated {taken} settings from {from}.");
    }
}
