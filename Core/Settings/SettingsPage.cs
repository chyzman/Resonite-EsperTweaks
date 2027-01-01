using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Core.Settings;
static class SettingsPage {

    static string RmlId => ("rml." + PluginInfo.Author + "." + PluginInfo.Name).ToLowerInvariant().Replace(" ", ".");

    [HarmonyPatch(typeof(SettingsDataFeed), nameof(SettingsDataFeed.Enumerate),
        typeof(IReadOnlyList<string>), typeof(IReadOnlyList<string>), typeof(string), typeof(object))]
    static class OurPage {
        static bool Prepare() => AccessTools.TypeByName("BepisModSettings.Plugin") != null;

        [HarmonyPriority(HarmonyLib.Priority.Last)]
        static void Postfix(IReadOnlyList<string> path, ref IAsyncEnumerable<DataFeedItem> __result) {
            var store = EsperTweaks.Store!;
            if (path == null) return;
            var at = -1;
            for (var i = 0; i < path.Count; i++) if (path[i] == "BepInEx") at = i;
            if (at < 0 || at + 2 != path.Count) return;
            var page = path[at + 1];
            if (store.Loader == "RML" && page == RmlId && AccessTools.TypeByName("RMLModSettings.Plugin") != null)
                __result = VisibleLast(Named(Items(path)));
            else if (store.Loader == "BepInEx" && page == PluginInfo.Guid)
                __result = VisibleLast(__result);
        }
    }

    static async IAsyncEnumerable<DataFeedItem> VisibleLast(IAsyncEnumerable<DataFeedItem> items) {
        await foreach (var item in items) {
            if (ShownWhen(item.ItemKey) is { Length: > 0 } shownWhen) {
                var before = item.SetupVisible;
                item.InitVisible(field => {
                    before?.Invoke(field);
                    BindVisible(field, shownWhen);
                });
            }
            yield return item;
        }
    }

    static Setting<bool>[]? ShownWhen(string? itemKey) {
        if (itemKey == null || !itemKey.StartsWith(KeyPrefix, StringComparison.Ordinal)) return null;
        if (itemKey.StartsWith(RestartKey, StringComparison.Ordinal)) return new[] { EsperTweaks.RendererRecovery };
        return EsperTweaks.Options.FirstOrDefault(s => KeyPrefix + s.Key == itemKey)?.ShownWhen;
    }

    static async IAsyncEnumerable<DataFeedItem> Named(IAsyncEnumerable<DataFeedItem> items) {
        var initSlotName = AccessTools.TypeByName("BepisModSettings.DataFeeds.DataFeedHelpers") is { } helpers
            ? AccessTools.Method(helpers, "InitSlotName", new[] { typeof(DataFeedItem) })
            : null;
        await foreach (var item in items) {
            initSlotName?.Invoke(null, new object[] { item });
            yield return item;
        }
    }


    static IAsyncEnumerable<DataFeedItem> Items(IReadOnlyList<string> path) =>
        AsAsync(Sections().SelectMany(section => SectionItems(path, new[] { GroupKey(section) }, section)
            .Prepend(Group(path, Array.Empty<string>(), section))));

    internal static Func<IReadOnlyList<string>, IReadOnlyList<string>, IAsyncEnumerable<DataFeedItem>> SectionPage(string section) =>
        (path, grouping) => AsAsync(SectionItems(path, grouping, section));

    static async IAsyncEnumerable<DataFeedItem> AsAsync(IEnumerable<DataFeedItem> items) {
        await Task.CompletedTask;
        foreach (var item in items) yield return item;
    }

    internal static IEnumerable<string> Sections() => EsperTweaks.Options.Select(s => s.Section).Distinct();

    static IEnumerable<DataFeedItem> SectionItems(IReadOnlyList<string> path, IReadOnlyList<string> grouping, string section) {
        foreach (var setting in EsperTweaks.Options.Where(s => s.Section == section)) {
            switch (setting) {
                case Setting<bool> b: yield return Toggle(path, grouping, b); break;
                case Setting<float> f: yield return Slider(path, grouping, f); break;
            }
        }
        if (EsperTweaks.Options.Any(s => s.Section == section && s.RendererRestart)) yield return RestartRenderer(path, grouping, section);
    }

    const string KeyPrefix = "ET.";
    const string RestartKey = KeyPrefix + "RestartRenderer.";

    static string GroupKey(string section) => KeyPrefix + section.Replace(" ", "");

    static DataFeedGroup Group(IReadOnlyList<string> path, IReadOnlyList<string> grouping, string section) {
        var group = new DataFeedGroup();
        group.InitBase(GroupKey(section), path, grouping, section);
        return group;
    }

    static void Base(DataFeedItem item, IReadOnlyList<string> path, IReadOnlyList<string> grouping, Setting setting) {
        if (setting.Note != null) item.InitBase(KeyPrefix + setting.Key, path, grouping, setting.Label, Capitalize(setting.Note));
        else item.InitBase(KeyPrefix + setting.Key, path, grouping, setting.Label);
    }

    static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    static DataFeedToggle Toggle(IReadOnlyList<string> path, IReadOnlyList<string> grouping, Setting<bool> setting) {
        var item = new DataFeedToggle();
        Base(item, path, grouping, setting);
        item.InitSetupValue(field => Bind(field, setting));
        return item;
    }

    static DataFeedSlider<float> Slider(IReadOnlyList<string> path, IReadOnlyList<string> grouping, Setting<float> setting) {
        var item = new DataFeedSlider<float>();
        Base(item, path, grouping, setting);
        item.InitSetup(f => Bind(f, setting), setting.Min, setting.Max);
        item.InitFormatting(setting.Format);
        return item;
    }

    static DataFeedAction RestartRenderer(IReadOnlyList<string> path, IReadOnlyList<string> grouping, string section) {
        var item = new DataFeedAction();
        item.InitBase(RestartKey + GroupKey(section), path, grouping, "Restart the renderer now");
        item.InitAction(action => {
            if (action?.Slot.GetComponent<Button>() is { } button)
                button.LocalPressed += (_, _) => Task.Run(Fixes.RendererRecovery.Recovery.RestartForSettings);
        });
        return item;
    }

    static void Bind<T>(IField<T> field, Setting<T> setting) where T : struct {
        var store = EsperTweaks.Store;
        if (store == null) return;
        var applying = false;
        field.Value = store.Get(setting);
        Action<IChangeable> changed = _ => {
            if (applying) return;
            if (!EqualityComparer<T>.Default.Equals(store.Get(setting), field.Value)) store.Set(setting, field.Value);
        };
        Action storeChanged = () => field.World?.RunSynchronously(() => {
            var value = store.Get(setting);
            if (EqualityComparer<T>.Default.Equals(field.Value, value)) return;
            applying = true;
            try { field.Value = value; } finally { applying = false; }
        });
        Watch(field, changed, storeChanged);
    }

    static void BindVisible(IField<bool> field, Setting<bool>[] shownWhen) {
        var store = EsperTweaks.Store;
        if (store == null) return;
        bool Shown() => shownWhen.All(s => store.Get(s));
        field.Value = Shown();
        Watch(field, null, () => field.World?.RunSynchronously(() => field.Value = Shown()));
    }

    static void Watch(IField field, Action<IChangeable>? changed, Action storeChanged) {
        var store = EsperTweaks.Store!;
        IDestroyable? owner = field.FindNearestParent<Component>() ?? (IDestroyable?)field.FindNearestParent<Slot>();
        if (owner == null) return;
        if (changed != null) field.Changed += changed;
        store.Changed += storeChanged;
        void Cleanup(IDestroyable _) {
            owner.Destroyed -= Cleanup;
            if (changed != null) field.Changed -= changed;
            store.Changed -= storeChanged;
        }
        owner.Destroyed += Cleanup;
    }
}
