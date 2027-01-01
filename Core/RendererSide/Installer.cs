using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using EsperTweaks.Core.Settings;
using EsperTweaks.Shared;

namespace EsperTweaks.Core.RendererSide;
static class Installer {
    const string LoaderName = "EsperTweaks.Renderer";
    const string CoreFolder = @"BepInEx\core";
    const string Target = CoreFolder + @"\BepInEx.Preloader.dll";
    const string DoorstopConfigFile = "doorstop_config.ini";

    static readonly (string Resource, string Path)[] LoaderFiles = {
        ("RendererSide.EsperTweaks.Renderer.dll", Target),
        ("RendererSide.0Harmony.dll", CoreFolder + @"\0Harmony.dll"),
    };

    static readonly (string Resource, string Path)[] DoorstopFiles = {
        ("RendererSide.Doorstop.winhttp.dll", "winhttp.dll"),
        ("RendererSide.Doorstop.doorstop_version", ".doorstop_version"),
    };

    const string DoorstopConfig = "[General]\r\nenabled=true\r\ntarget_assembly=" + Target + "\r\n";

    static string? _folder;

    internal static void Apply() {
        try {
            var folder = Path.Combine(AppContext.BaseDirectory, "Renderer");
            if (!File.Exists(Path.Combine(folder, "Renderite.Renderer.exe"))) return;
            if (OtherBepInEx(folder) is string reason) {
                EsperTweaks.LogWarning($"Renderer patches: not installing, {reason}.");
                return;
            }
            var files = LoaderFiles.Select(f => (f.Path, Data: Resource(f.Resource))).ToList();
            if (!CheckDoorstop(folder)) return;
            foreach (var (path, data) in files) Put(folder, path, data);
            _folder = folder;
            WriteSettings();
            CleanUp(folder);
        } catch (Exception e) {
            EsperTweaks.LogWarning($"Renderer patches: install failed ({e.Message})");
        }
    }

    internal static void WriteSettings() {
        var folder = _folder;
        if (folder == null) return;
        try {
            var text = "# Written by EsperTweaks\r\n" +
                    Line(RendererLink.LessLag, EsperTweaks.LessLag) +
                    Line(RendererLink.Foveation, EsperTweaks.Foveation) +
                    Line(RendererLink.VrHotswap, EsperTweaks.VrHotswap) +
                    $"{RendererLink.Engine}={typeof(Installer).Assembly.Location}\r\n";
            Put(folder, Path.Combine(CoreFolder, RendererLink.SettingsFile), Encoding.UTF8.GetBytes(text));
        } catch (Exception e) {
            EsperTweaks.LogWarning($"Renderer patches: couldn't write their settings file ({e.Message}).");
        }
    }

    static string Line(string key, Setting<bool> setting) => $"{key}={(setting.Value ? "true" : "false")}\r\n";

    static string? OtherBepInEx(string folder) {
        var bepinex = Path.Combine(folder, "BepInEx");
        if (!Directory.Exists(bepinex)) return null;
        var ours = LoaderFiles.Select(f => Path.GetFileName(f.Path)).Append(RendererLink.SettingsFile).Append(RendererLink.LogFile).ToList();
        foreach (var file in Directory.EnumerateFiles(bepinex, "*", SearchOption.AllDirectories)) {
            var relative = Path.GetRelativePath(bepinex, file);
            var name = Path.GetFileName(file);
            var inCore = string.Equals(Path.GetDirectoryName(relative), "core", StringComparison.OrdinalIgnoreCase);
            var isOurs = inCore && ours.Any(o => string.Equals(name, o, StringComparison.OrdinalIgnoreCase) ||(name.StartsWith(o + ".", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)));
            if (!isOurs) return $"Renderer\\BepInEx has other stuff in it (like {relative}), not gonna touch that";
        }
        var target = Path.Combine(folder, Target);
        if (File.Exists(target)) {
            string? name;
            try { name = AssemblyName.GetAssemblyName(target).Name; } catch { name = null; }
            if (name != LoaderName) return $"{Target} in the renderer folder isn't ours";
        }
        return null;
    }

    static bool CheckDoorstop(string folder) {
        if (!File.Exists(Path.Combine(folder, "winhttp.dll"))) {
            foreach (var (resource, path) in DoorstopFiles) Put(folder, path, Resource(resource));
            Put(folder, DoorstopConfigFile, Encoding.ASCII.GetBytes(DoorstopConfig));
            EsperTweaks.Log("Renderer patches: put Doorstop into the renderer folder.");
            return true;
        }
        var config = Path.Combine(folder, DoorstopConfigFile);
        if (!File.Exists(config)) {
            Put(folder, DoorstopConfigFile, Encoding.ASCII.GetBytes(DoorstopConfig));
            return true;
        }
        string? target = null, enabled = null;
        foreach (var line in File.ReadAllLines(config)) {
            var split = line.IndexOf('=');
            if (split < 0 || line.TrimStart().StartsWith("#")) continue;
            var key = line.Substring(0, split).Trim();
            var value = line.Substring(split + 1).Trim();
            if (key == "target_assembly") target = value;
            else if (key == "enabled") enabled = value;
        }
        if (string.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase)) {
            EsperTweaks.LogWarning($"Renderer patches: Doorstop is turned off for the renderer ({DoorstopConfigFile}), so it won't load.");
            return false;
        }
        if (target != null && !string.Equals(target.Replace('/', '\\'), Target, StringComparison.OrdinalIgnoreCase)) {
            EsperTweaks.LogWarning($"Renderer patches: Doorstop in the renderer loads {target} which isn't ours so it won't load");
            return false;
        }
        return true;
    }

    static void Put(string folder, string relative, byte[] data) {
        var path = Path.Combine(folder, relative);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try {
            File.WriteAllBytes(path, data);
        } catch (IOException) when (File.Exists(path)) {
            File.Move(path, $"{path}.{DateTime.Now:yyyyMMddHHmmss}.old");
            File.WriteAllBytes(path, data);
        }
        EsperTweaks.Log($"Renderer patches: updated {relative} (applies next renderer start).");
    }

    static void CleanUp(string folder) {
        var core = Path.Combine(folder, CoreFolder);
        foreach (var old in Directory.EnumerateFiles(core, "*.old"))
            try { File.Delete(old); } catch { /* explode ig */ }
    }

    static byte[] Resource(string name) {
        using var stream = typeof(Installer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} isn't packed into this dll");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
