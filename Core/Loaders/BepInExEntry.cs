using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.NET.Common;
using Elements.Core;
using EsperTweaks.Core.Settings;

namespace EsperTweaks.Core.Loaders;

[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency("ResoniteModding.BepisModSettings", BepInDependency.DependencyFlags.SoftDependency)]
public class EsperTweaksBepInEx : BasePlugin {
    public override void Load() {
        var hadFile = File.Exists(Config.ConfigFilePath);
        var store = new BepInExStore(Config);
        if (!hadFile) SettingsImport.Apply(store, SettingsImport.FromRml(), "RML");
        EsperTweaks.Start(store);
    }

    sealed class BepInExStore : ISettingsStore {
        readonly Dictionary<Setting, ConfigEntryBase> _entries = new();

        public BepInExStore(ConfigFile config) {
            foreach (var setting in EsperTweaks.Options) {
                ConfigEntryBase entry = setting switch {
                    Setting<bool> b => config.Bind(b.Section, b.Key, b.Default, new ConfigDescription(b.Description, null, "Hidden")),
                    Setting<float> f => config.Bind(f.Section, f.Key, f.Default, new ConfigDescription(f.Description, new AcceptableValueRange<float>(f.Min, f.Max), "Hidden")),
                    _ => throw new NotSupportedException(setting.GetType().Name),
                };
                _entries[setting] = entry;
            }
            try {
                foreach (var section in SettingsPage.Sections())
                    config.Bind(section, "Page", default(dummy), new ConfigDescription(section, null, SettingsPage.SectionPage(section)));
            } catch (Exception e) {
                EsperTweaks.LogWarning($"Settings: couldn't create BepisModSettings page ({e.Message})");
            }
            config.SaveOnConfigSet = false;
            var save = new SaveSoon(config.Save);
            config.SettingChanged += (_, _) => {
                save.Request();
                Changed?.Invoke();
            };
        }

        public string Loader => "BepInEx";
        public event Action? Changed;

        public T Get<T>(Setting<T> setting) where T : struct => ((ConfigEntry<T>)_entries[setting]).Value;

        public void Set<T>(Setting<T> setting, T value) where T : struct => ((ConfigEntry<T>)_entries[setting]).Value = value;
    }
}
