using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsperTweaks.Fixes.Lag;

static class BetterGC {
    const string Key = "System.GC.Server";
    static readonly string[] Files = { "Renderite.Host.runtimeconfig.json", "BepisLoader.runtimeconfig.json" };

    public static void Apply() {
        var want = EsperTweaks.On(EsperTweaks.BetterGC);
        foreach (var name in Files) {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            try {
                if (!File.Exists(path)) continue;
                var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
                if (root?["runtimeOptions"] is not JsonObject options) continue;
                if (options["configProperties"] is not JsonObject props)
                    options["configProperties"] = props = new JsonObject();
                var has = props[Key]?.GetValue<bool>() == true;
                if (has == want) continue;
                if (want) props[Key] = true;
                else props.Remove(Key);
                File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                EsperTweaks.Log($"Better GC: {(want ? "enabled" : "disabled")} in {name}");
            } catch (Exception e) {
                EsperTweaks.LogWarning($"Better GC: couldn't edit {name} ({e.Message})");
            }
        }
    }
}
