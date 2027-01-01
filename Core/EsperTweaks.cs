using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Elements.Core;
using EsperTweaks.Core.Settings;
using HarmonyLib;

namespace EsperTweaks;

static class EsperTweaks {
    internal static readonly List<Setting> Options = new();

    const string FixesSection = "Fixes";

    public static readonly Setting<bool> LessLag = Bool(FixesSection, "less_lag", "Less lag", true,
        "U read the title", renderer: true);
    public static readonly Setting<bool> BetterGC = Bool(FixesSection, "better_gc", "Better garbage collection", true,
        "Less hitching during GC. (Requires Restart)");
    public static readonly Setting<bool> CrashGuard = Bool(FixesSection, "crash_guard", "Crash guard", true,
        "Prevent various things from crashing the game");
    public static readonly Setting<bool> RendererRecovery = Bool(FixesSection, "renderer_recovery", "Renderer recovery", true);

    public static readonly Setting<bool> NoLinkTimer = Bool("Worlds", "no_link_timer", "No countdown when opening links", true);
    public static readonly Setting<bool> StayPresent = Bool("Worlds", "stay_present", "Stay present", false);

    public static readonly Setting<bool> AnyonesItems = Bool("Inventory", "anyones_items", "Allow favoriting and spawning facets you don't own", false,
        "Do note, other people's items can be updated while u have them favorited");

    public static readonly Setting<bool> VrHotswap = Bool("VR", "vr_hotswap", "VR can come and go", true,
        "Full VR hotswapping", renderer: true);

    public static readonly Setting<bool> Foveation = Bool("Foveation", "foveation", "Foveate that shit", true,
        "Foveate that rendering (Requires renderer restart)", renderer: true);
    public static readonly Setting<bool> FoveationEyeTracking = Bool("Foveation", "foveation_eye_tracking", "Track Eyes", true,
        "Use eye tracking for foveation (requires eye tracking (duh))", shownWhen: Foveation);

    public static readonly Setting<bool> StickScroll = Bool("Stick scrolling", "stick_scroll", "Scroll UIs with your sticks", true);
    public static readonly Setting<float> StickScrollSpeed = Float("Stick scrolling", "stick_scroll_speed", "Scroll speed", 7200f, 1000f, 20000f, "F0",
        "canvas units per second", shownWhen: StickScroll);
    public static readonly Setting<bool> IndexJoystick = Bool("Stick scrolling", "index_joystick", "Use the joystick instead of the touchpad (Index controllers)", false,
        "on Index controllers", shownWhen: StickScroll);
    public static readonly Setting<bool> WalkWithStickTools = Bool("Stick scrolling", "walk_with_stick_tools", "Allow movement while holding tools", true);

    public static readonly Setting<bool> GizmoSizeCap = Bool("Gizmos", "gizmo_size_cap", "Don't let gizmos get stupidly large", true);
    public static readonly Setting<bool> DeselectAllOwnOnly = Bool("Gizmos", "deselect_all_own_only", "Deselect all only kills your own gizmos", false);

    public static readonly Setting<bool> ApplyNumbersOnEnter = Bool("Inspector", "apply_numbers_on_enter", "Apply number fields when you're done typing", true,
        "instead of on every keystroke");

    public static readonly Setting<float> TwoHandScaleSnap = Float("Grabbing", "two_hand_scale_snap", "Snap two-hand scaling back to original size", 3f, 0f, 10f, "F1",
        "within this many percent");

    public static readonly Setting<bool> FacetSpawnEditMode = Bool("Dash", "facet_spawn_edit_mode", "Turn on edit mode when spawning facets", true);
    public static readonly Setting<bool> FacetEditButton = Bool("Dash", "facet_edit_button", "Edit mode toggle when holding facets", true,
        "(in the context menu)");

    static Setting<bool> Bool(string section, string key, string label, bool value, string? note = null, bool renderer = false, Setting<bool>? shownWhen = null) =>
        Add(new Setting<bool> { Section = section, Key = key, Label = label, Note = note, Default = value, Value = value, RendererRestart = renderer, ShownWhen = Shown(shownWhen) });

    static Setting<float> Float(string section, string key, string label, float value, float min, float max, string format, string? note = null, Setting<bool>? shownWhen = null) =>
        Add(new Setting<float> { Section = section, Key = key, Label = label, Note = note, Default = value, Value = value, Min = min, Max = max, Format = format, ShownWhen = Shown(shownWhen) });

    static Setting<bool>[] Shown(Setting<bool>? when) => when == null ? Array.Empty<Setting<bool>>() : new[] { when };

    static T Add<T>(T setting) where T : Setting {
        Options.Add(setting);
        return setting;
    }

    static ISettingsStore? _store;
    internal static ISettingsStore? Store => _store;

    internal static bool On(Setting<bool> setting) => setting.Value;
    internal static float Get(Setting<float> setting) => setting.Value;

    internal const string Tag = "[EsperTweaks] ";
    enum Level { Info, Warning, Error }
    static List<(Level, string)>? _early = new();
    static readonly FieldInfo LogListeners = AccessTools.Field(typeof(UniLog), nameof(UniLog.OnLog));

    internal static void Log(string message) => Write(Level.Info, message);
    internal static void LogWarning(string message) => Write(Level.Warning, message);
    internal static void LogError(string message) => Write(Level.Error, message);

    static void Write(Level level, string message) {
        if (_early != null)
            lock (LogListeners) {
                if (_early != null && LogListeners.GetValue(null) == null) {
                    _early.Add((level, message));
                    return;
                }
                LogFileOpened.Flush();
            }
        Emit(level, message);
    }

    static void Emit(Level level, string message) {
        if (level == Level.Info) UniLog.Log(Tag + message);
        else if (level == Level.Warning) UniLog.Warning(Tag + message, stackTrace: false);
        else UniLog.Error(Tag + message, stackTrace: false);
    }

    [HarmonyPatch]
    static class LogFileOpened {
        static MethodBase? TargetMethod() => AccessTools.TypeByName("UniLogFileLogger") is { } t ? AccessTools.Constructor(t, new[] { typeof(string) }) : null;

        static bool Prepare() => TargetMethod() != null;

        static void Postfix() {
            lock (LogListeners) Flush();
        }

        internal static void Flush() {
            var early = _early;
            _early = null;
            if (early != null) foreach (var (level, message) in early) Emit(level, message);
        }
    }


    internal static void Start(ISettingsStore store) {
        var running = AppDomain.CurrentDomain.GetData("EsperTweaks.Running") as string;
        if (running != null) {
            LogWarning($"Already running as a {running} mod. Why do you have multiple?");
            return;
        }
        AppDomain.CurrentDomain.SetData("EsperTweaks.Running", store.Loader);

        _store = store;
        foreach (var setting in Options) setting.Load(store);
        store.Changed += () => {
            foreach (var setting in Options) setting.Load(store);
        };
        Log($"Starting up as a {store.Loader} mod.");

        BetterGC.Changed += Fixes.Lag.BetterGC.Apply;
        foreach (var setting in new Setting[] { LessLag, Foveation, VrHotswap }) setting.Changed += Core.RendererSide.Installer.WriteSettings;
        Foveation.Changed += Tweaks.Foveation.GazeSender.Apply;
        FoveationEyeTracking.Changed += Tweaks.Foveation.GazeSender.Apply;
        StayPresent.Changed += Tweaks.Worlds.StayPresent.Apply;

        Fixes.Lag.BetterGC.Apply();
        Core.RendererSide.Installer.Apply();
        Tweaks.Foveation.GazeSender.Apply();

        PatchAll();
    }

    static void PatchAll() {
        var harmony = new Harmony(PluginInfo.Guid);
        Type[] types;
        try { types = Assembly.GetExecutingAssembly().GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
        var patched = 0;
        var failed = new List<string>();
        foreach (var type in types.Where(t => t.GetCustomAttributes<HarmonyPatch>().Any())) {
            try {
                harmony.CreateClassProcessor(type).Patch();
                patched++;
            } catch (Exception e) {
                failed.Add(PatchName(type));
                LogError($"Couldn't patch {PatchName(type)}: {(e.InnerException ?? e).Message}\n{e}");
            }
        }
        if (failed.Count == 0) Log($"Patched all {patched} things.");
        else LogError($"Patched {patched} things, but {failed.Count} broke (probably a game update): {string.Join(", ", failed)}");
    }

    static string PatchName(Type type) => type.DeclaringType == null ? type.Name : $"{PatchName(type.DeclaringType)}.{type.Name}";
}
