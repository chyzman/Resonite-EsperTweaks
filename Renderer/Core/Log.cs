using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using EsperTweaks.Shared;

namespace EsperTweaks.Renderer;

enum Level { Info, Warning, Error }

static class Log {
    const string Tag = "[EsperTweaks] ";

    struct Line {
        public Level Level;
        public string Text;
    }

    static readonly object Lock = new object();
    static List<Line>? _waiting = new List<Line>();

    internal static void Info(string message) => Write(Level.Info, message);
    internal static void Warning(string message) => Write(Level.Warning, message);
    internal static void Error(string message) => Write(Level.Error, message);

    static void Write(Level level, string message) {
        lock (Lock) {
            if (_waiting != null) {
                _waiting.Add(new Line { Level = level, Text = Tag + message });
                return;
            }
        }
        UnityLog.Write(level, Tag + message);
    }

    internal static void UnityReady() {
        List<Line>? waiting;
        lock (Lock) {
            waiting = _waiting;
            _waiting = null;
        }
        if (waiting == null) return;
        foreach (var line in waiting) UnityLog.Write(line.Level, line.Text);
    }

    internal static void SaveToFile(string folder) {
        try {
            List<string> lines;
            lock (Lock) {
                lines = new List<string>();
                foreach (var line in _waiting!)
                    lines.Add($"{DateTime.Now:HH:mm:ss} {(line.Level == Level.Info ? "" : line.Level.ToString().ToUpperInvariant() + " ")}{line.Text}");
            }
            File.WriteAllLines(Path.Combine(folder, RendererLink.LogFile), lines);
        } catch {
            // well shit
        }
    }
}

static class UnityLog {
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Write(Level level, string text) {
        if (level == Level.Error) UnityEngine.Debug.LogError(text);
        else if (level == Level.Warning) UnityEngine.Debug.LogWarning(text);
        else UnityEngine.Debug.Log(text);
    }
}
