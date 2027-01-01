using System;
using System.Collections.Generic;
using System.Diagnostics;
using Elements.Core;
using HarmonyLib;

namespace EsperTweaks.Fixes.Errors;

[HarmonyPatch]
static class LogDedupe {
    const double Window = 60;
    const double Quiet = 5;

    sealed class Seen {
        public double LastLogged;
        public double LastRepeat;
        public double CountFrom;
        public int Skipped;
        public bool IsError;
        public string FirstLine = "";
    }

    static readonly Dictionary<ulong, Seen> Messages = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static System.Threading.Timer? _flusher;

    [HarmonyPatch(typeof(UniLog), nameof(UniLog.Warning))]
    [HarmonyPrefix]
    static bool Warning(string message) => Pass(message, isError: false);

    [HarmonyPatch(typeof(UniLog), nameof(UniLog.Error))]
    [HarmonyPrefix]
    static bool Error(string message) => Pass(message, isError: true);

    static bool Pass(string message, bool isError) {
        if (message == null || !EsperTweaks.On(EsperTweaks.LessLag)) return true;
        if (message.StartsWith(EsperTweaks.Tag, StringComparison.Ordinal)) return true;
        var key = Shape(message);
        var now = Clock.Elapsed.TotalSeconds;
        lock (Messages) {
            if (Messages.TryGetValue(key, out var seen)) {
                if (now - seen.LastLogged < Window) {
                    if (seen.Skipped++ == 0) seen.CountFrom = now;
                    seen.LastRepeat = now;
                    _flusher ??= new System.Threading.Timer(_ => Flush(), null, 1000, 1000);
                    return false;
                }
                Report(seen, now);
                seen.LastLogged = now;
                return true;
            }
            if (Messages.Count > 5000) {
                foreach (var old in Messages.Values) Report(old, now);
                Messages.Clear();
            }
            Messages[key] = new Seen { LastLogged = now, IsError = isError, FirstLine = FirstLine(message) };
            return true;
        }
    }

    static void Flush() {
        var now = Clock.Elapsed.TotalSeconds;
        lock (Messages)
            foreach (var seen in Messages.Values)
                if (now - seen.LastRepeat >= Quiet) Report(seen, now);
    }

    static void Report(Seen seen, double now) {
        if (seen.Skipped == 0) return;
        var line = $"Log spam: hid {seen.Skipped} more of this in the last {(int)(now - seen.CountFrom)}s: {seen.FirstLine}";
        seen.Skipped = 0;
        if (seen.IsError) EsperTweaks.LogError(line);
        else EsperTweaks.LogWarning(line);
    }

    static string FirstLine(string message) {
        var end = message.IndexOf('\n');
        var line = (end < 0 ? message : message[..end]).TrimEnd();
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    static ulong Shape(string message) {
        var hash = 14695981039346656037UL;
        void Add(char c) => hash = (hash ^ c) * 1099511628211UL;
        var i = 0;
        while (i < message.Length) {
            var c = message[i];
            if (c == 'I' && i + 2 < message.Length && message[i + 1] == 'D' && IsHex(message[i + 2])) {
                Add('I'); Add('D'); Add('#');
                i += 2;
                while (i < message.Length && IsHex(message[i])) i++;
            } else if (char.IsAsciiDigit(c)) {
                Add('#');
                while (i < message.Length && char.IsAsciiDigit(message[i])) i++;
            } else {
                Add(c);
                i++;
            }
        }
        return hash;
    }

    static bool IsHex(char c) => char.IsAsciiDigit(c) || (c >= 'A' && c <= 'F');
}
