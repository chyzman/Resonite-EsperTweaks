using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Renderite.Unity;

namespace EsperTweaks.Renderer;

static class Loader {
    static string _folder = "";

    static readonly object Lock = new object();
    static bool _renderiteLoaded, _unityLoaded, _hooked;

    internal static void Start() {
        try {
            var location = typeof(Loader).Assembly.Location;
            if (string.IsNullOrEmpty(location)) location = Environment.GetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH") ?? "";
            _folder = Path.GetDirectoryName(location) ?? "";
            if (!Settings.Load(_folder)) {
                Log.Info("Renderer patches: EsperTweaks' game side is gone (or never wrote its settings).");
                Log.SaveToFile(_folder);
                return;
            }
            AppDomain.CurrentDomain.AssemblyResolve += ResolveHarmony;
            AppDomain.CurrentDomain.AssemblyLoad += (_, args) => Seen(args.LoadedAssembly);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) Seen(assembly);
        } catch (Exception e) {
            Log.Error($"Renderer patches: couldn't even start: {e}");
            Log.SaveToFile(_folder);
        }
    }

    static Assembly? ResolveHarmony(object sender, ResolveEventArgs args) {
        if (new AssemblyName(args.Name).Name != "0Harmony") return null;
        return Assembly.LoadFrom(Path.Combine(_folder, "0Harmony.dll"));
    }

    static void Seen(Assembly assembly) {
        var name = assembly.GetName().Name;
        lock (Lock) {
            if (_hooked) return;
            if (name == "Renderite.Unity") _renderiteLoaded = true;
            else if (name == "UnityEngine.CoreModule") _unityLoaded = true;
            else return;
            if (!_renderiteLoaded || !_unityLoaded) return;
            _hooked = true;
        }
        try {
            Hook();
        } catch (Exception e) {
            Log.Error($"Renderer patches: couldn't hook the renderer: {e}");
            Log.SaveToFile(_folder);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Hook() => Patcher.HookAwake();
}

static class Patcher {
    static Harmony? _harmony;
    static bool _applied;

    internal static void HookAwake() {
        _harmony = new Harmony("esper.EsperTweaks.Renderer");
        var awake = AccessTools.Method(typeof(RenderingManager), "Awake") ?? throw new MissingMethodException("RenderingManager.Awake");
        _harmony.Patch(awake, prefix: new HarmonyMethod(typeof(Patcher), nameof(OnAwake)));
    }

    static void OnAwake() {
        Log.UnityReady();
        if (_applied) return;
        _applied = true;
        Log.Info($"Renderer patches: loaded (less lag {OnOff(Settings.LessLag)}, foveation {OnOff(Settings.Foveation)}, " +
                 $"VR hotswap {OnOff(Settings.VrHotswap)}).");
        ApplyAll(_harmony!);
    }

    static string OnOff(bool on) => on ? "on" : "off";

    static void ApplyAll(Harmony harmony) {
        var patches = typeof(Patcher).Assembly.GetTypes().Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0);
        var patched = 0;
        var failed = new List<string>();
        foreach (var patch in patches) {
            try {
                for (var t = patch; t != null; t = t.DeclaringType) RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                if (harmony.CreateClassProcessor(patch).Patch().Count > 0) patched++;
            } catch (Exception e) {
                failed.Add(PatchName(patch));
                Log.Error($"Renderer patches: couldn't patch {PatchName(patch)}: {(e.InnerException ?? e).Message}\n{e}");
            }
        }
        if (failed.Count == 0) Log.Info($"Renderer patches: patched all {patched} things.");
        else Log.Error($"Renderer patches: patched {patched} things, but {failed.Count} broke (probably a game update): {string.Join(", ", failed)}");
    }

    static string PatchName(Type type) => type.DeclaringType == null ? type.Name : $"{PatchName(type.DeclaringType)}.{type.Name}";
}
