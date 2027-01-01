using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.NET.Common;
using EsperTweaks.Core.Settings;
using HarmonyLib;

namespace EsperTweaks.Core.Loaders;

[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency("ResoniteModding.BepisModSettings", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("ResoniteModding.BepisLocaleLoader", BepInDependency.DependencyFlags.SoftDependency)]
public class EsperTweaksBepInEx : BasePlugin {
    public override void Load() {
        var hadFile = File.Exists(Config.ConfigFilePath);
        var store = new BepInExStore(Config, NetChainloader.Instance.Plugins.TryGetValue(PluginInfo.Guid, out var info) ? info : null);
        if (!hadFile) SettingsImport.Apply(store, SettingsImport.FromRml(), "RML");
        EsperTweaks.Start(store);
    }

    sealed class BepInExStore : ISettingsStore {
        readonly Dictionary<Setting, ConfigEntryBase> _entries = new();

        public BepInExStore(ConfigFile config, BepInEx.PluginInfo? plugin) {
            var names = new Names(plugin);
            foreach (var setting in EsperTweaks.Options) {
                ConfigEntryBase entry = setting switch {
                    Setting<bool> b => config.Bind(b.Section, b.Key, b.Default, new ConfigDescription(b.Description, null, names.Tags(b))),
                    Setting<float> f => config.Bind(f.Section, f.Key, f.Default, new ConfigDescription(f.Description, new AcceptableValueRange<float>(f.Min, f.Max), names.Tags(f))),
                    _ => throw new NotSupportedException(setting.GetType().Name),
                };
                _entries[setting] = entry;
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
sealed class Names {
        readonly ConstructorInfo? _tag;
        readonly MethodInfo? _add;

        public Names(BepInEx.PluginInfo? plugin) {
            var tag = AccessTools.TypeByName("BepisLocaleLoader.ConfigLocale");
            var loader = AccessTools.TypeByName("BepisLocaleLoader.LocaleLoader");
            if (tag == null || loader == null) return;
            var plugins = AccessTools.Field(loader, "PluginsWithLocales")?.GetValue(null) as HashSet<BepInEx.PluginInfo>;
            _tag = tag.GetConstructor(new[] { typeof(string), typeof(string) });
            _add = AccessTools.Method(loader, "AddLocaleString", new[] { typeof(string), typeof(string), typeof(bool), typeof(string) });
            if (plugin == null || plugins == null || _tag == null || _add == null) {
                EsperTweaks.LogWarning("Settings: BepisLocaleLoader not available or failed to initialize.");
                _tag = null;
                return;
            }
            plugins.Add(plugin);
        }

        public object[] Tags(Setting setting) {
            if (_tag == null) return Array.Empty<object>();
            var name = $"Settings.{PluginInfo.Guid}.{setting.Section}.{setting.Key}";
            _add!.Invoke(null, new object?[] { name, setting.Label, true, PluginInfo.Author });
            _add.Invoke(null, new object?[] { name + ".Description", setting.Note ?? "", true, PluginInfo.Author });
            return new[] { _tag.Invoke(new object[] { name, name + ".Description" }) };
        }
    }
}
