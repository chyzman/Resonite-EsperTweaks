using System;
using System.Collections.Generic;
using System.IO;
using Elements.Core;
using EsperTweaks.Core.Settings;
using ResoniteModLoader;

namespace EsperTweaks.Core.Loaders;

public class EsperTweaksRml : ResoniteMod {
    public override string Name => PluginInfo.Name;
    public override string Author => PluginInfo.Author;
    public override string Version => PluginInfo.Version;

    readonly Dictionary<Setting, ModConfigurationKey> _keys = new();

    public override void DefineConfiguration(ModConfigurationDefinitionBuilder builder) {
        string? section = null;
        var gap = "";
        foreach (var setting in EsperTweaks.Options) {
            if (setting.Section != section) {
                if (section != null) {
                    gap += "\u200B"; // rml config is so cool this isn't jank at all
                    builder.Key(new ModConfigurationKey<dummy>(gap, ""));
                }
                section = setting.Section;
                builder.Key(new ModConfigurationKey<dummy>(section, ""));
            }
            ModConfigurationKey key = setting switch {
                Setting<bool> b => new ModConfigurationKey<bool>(b.Key, b.Description, () => b.Default),
                Setting<float> f => new ModConfigurationKey<float>(f.Key, f.Description, () => f.Default),
                _ => throw new NotSupportedException(setting.GetType().Name),
            };
            _keys[setting] = key;
            builder.Key(key);
        }
    }

    public override void OnEngineInit() {
        var hadFile = File.Exists(SettingsImport.RmlFile);
        var store = new RmlStore(GetConfiguration()!, _keys);
        if (!hadFile) SettingsImport.Apply(store, SettingsImport.FromBepInEx(), "BepInEx");
        EsperTweaks.Start(store);
    }

    sealed class RmlStore : ISettingsStore {
        readonly ModConfiguration _config;
        readonly Dictionary<Setting, ModConfigurationKey> _keys;
        readonly SaveSoon _save;

        public RmlStore(ModConfiguration config, Dictionary<Setting, ModConfigurationKey> keys) {
            _config = config;
            _keys = keys;
            _save = new SaveSoon(() => config.Save());
            config.OnThisConfigurationChanged += _ => Changed?.Invoke();
        }

        public string Loader => "RML";
        public event Action? Changed;

        public T Get<T>(Setting<T> setting) where T : struct => _config.GetValue((ModConfigurationKey<T>)_keys[setting]);

        public void Set<T>(Setting<T> setting, T value) where T : struct {
            _config.Set((ModConfigurationKey<T>)_keys[setting], value);
            _save.Request();
        }
    }
}
