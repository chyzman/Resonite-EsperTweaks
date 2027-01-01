using System;
using System.Collections.Generic;
using System.Reflection;
using EsperTweaks.Core;
using EsperTweaks.Core.Patching;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

static class BatchUnhooks {
    static bool _collecting;
    [ThreadStatic] static object? _disposing;

    static readonly Dictionary<SyncElement, Dictionary<object, List<Delegate>>> Pending = new(ByRefID<SyncElement>.Instance);

    static readonly AccessTools.FieldRef<SyncElement, Action<IChangeable>?> Changed =
        AccessTools.FieldRefAccess<SyncElement, Action<IChangeable>?>("Changed");

    static bool Ready() => Changed != null;

    static void Flush() {
        if (Pending.Count == 0) return;
        foreach (var (field, byRelay) in Pending) {
            if (Changed(field) is not { } handlers) continue;
            var all = handlers.GetInvocationList();
            var kept = new List<Delegate>(all.Length);
            foreach (var d in all) {
                if (d.Target != null && byRelay.TryGetValue(d.Target, out var drop)) {
                    var i = drop.FindIndex(p => p.Equals(d));
                    if (i >= 0) { drop.RemoveAt(i); continue; }
                }
                kept.Add(d);
            }
            Changed(field) = (Action<IChangeable>?)Delegate.Combine(kept.ToArray());
        }
        Pending.Clear();
    }

    [HarmonyPatch(typeof(UpdateManager), nameof(UpdateManager.RunDestructions))]
    static class Stage {
        static bool Prepare() => Ready();

        static void Prefix() => _collecting = EsperTweaks.On(EsperTweaks.LessLag);

        static void Finalizer() {
            _collecting = false;
            Flush();
        }
    }

    [HarmonyPatch]
    static class Disposing {
        static bool Prepare() => Ready();

        static MethodBase TargetMethod() => SharedCode.Method(typeof(RelayRefBase<>), nameof(RelayRefBase<IChangeable>.Dispose));

        static void Prefix(object __instance, out object? __state) {
            __state = _disposing;
            _disposing = __instance;
        }

        static void Finalizer(object? __state) => _disposing = __state;
    }

    [HarmonyPatch(typeof(SyncElement), "remove_Changed")]
    static class Unhook {
        static bool Prepare() => Ready();

        static bool Prefix(SyncElement __instance, Action<IChangeable> value) {
            if (!_collecting || value == null || _disposing == null || value.Target != _disposing) return true;
            if (!Pending.TryGetValue(__instance, out var byRelay))
                Pending[__instance] = byRelay = new Dictionary<object, List<Delegate>>(ByRefID<object>.Instance);
            if (!byRelay.TryGetValue(_disposing, out var list)) byRelay[_disposing] = list = new List<Delegate>(1);
            list.Add(value);
            return false;
        }
    }
}
