using EsperTweaks.Core.Patching;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using FrooxEngine;
using FrooxEngine.CommonAvatar;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.Lag;

static class CacheSearches {
    const int MaxEntries = 64;

    enum Kind { BodyNode, Rig, Name, Tag }

    readonly record struct Key(Kind Kind, string? Text, int Option, int Depth);

    sealed class Root {
        public long Version;
        public readonly Dictionary<Key, (object? Result, long Version)> Entries = new();
    }

    static readonly ConditionalWeakTable<Slot, Root> Roots = new();
    static int _anyRoots;

    [ThreadStatic] static bool _engineSearch;

    static bool On => EsperTweaks.On(EsperTweaks.LessLag);

    static void Bump(Slot? slot) {
        if (Volatile.Read(ref _anyRoots) == 0) return;
        for (; slot != null; slot = slot.Parent)
            if (Roots.TryGetValue(slot, out var root)) Interlocked.Increment(ref root.Version);
    }

    static T? Cached<T, S>(Slot root, Key key, S state, Func<Slot, S, T?> search) where T : class {
        if (!On || root.IsRemoved) return Run(root, state, search);
        var entry = Roots.GetValue(root, _ => { Interlocked.Exchange(ref _anyRoots, 1); return new Root(); });
        var version = Volatile.Read(ref entry.Version);
        lock (entry)
            if (entry.Entries.TryGetValue(key, out var known) && known.Version == version)
                return (T?)known.Result;
        var result = Run(root, state, search);
        lock (entry) {
            if (entry.Entries.Count >= MaxEntries) entry.Entries.Clear();
            entry.Entries[key] = (result, version);
        }
        return result;
    }

    static T? Run<T, S>(Slot root, S state, Func<Slot, S, T?> search) where T : class {
        var previous = _engineSearch;
        _engineSearch = true;
        try { return search(root, state); } finally { _engineSearch = previous; }
    }

    static MethodInfo NodeCompute(string node) =>
        AccessTools.TypeByName(node) is { } type && AccessTools.Method(type, "Compute") is { } compute
            ? compute
            : throw new MissingMethodException(node, "Compute");

    [HarmonyPatch(typeof(AvatarObjectSlotExtensions), nameof(AvatarObjectSlotExtensions.FindSlotForNodeInChildren))]
    static class BodyNodeSearch {
        static bool Prefix(Slot slot, BodyNode node, ref AvatarObjectSlot? __result) {
            if (_engineSearch || slot == null) return true;
            __result = Cached<AvatarObjectSlot, BodyNode>(slot, new Key(Kind.BodyNode, null, (int)node, 0), node,
                static (s, n) => s.FindSlotForNodeInChildren(n));
            return false;
        }
    }

    [HarmonyPatch]
    static class RigSearch {
        static IEnumerable<MethodBase> TargetMethods() => new MethodBase[] {
            AccessTools.Method(typeof(FrooxEngine.BodyNodeExtensions), nameof(FrooxEngine.BodyNodeExtensions.GetBodyNodeSlot)),
            NodeCompute("ProtoFlux.Runtimes.Execution.Nodes.FrooxEngine.Avatar.BodyNodeSlotInChildren"),
        };

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code,
                m => m.IsGenericMethod && m.Name == nameof(Slot.GetComponentInChildren) && m.DeclaringType == typeof(Slot)
                    && m.GetGenericArguments()[0] == typeof(BipedRig) && m.GetParameters().Length == 3,
                _ => AccessTools.Method(typeof(RigSearch), nameof(Find)));

        static BipedRig? Find(Slot slot, Predicate<BipedRig>? filter, bool includeLocal, bool excludeDisabled) {
            if (slot == null) throw new NullReferenceException();
            if (filter != null || includeLocal || excludeDisabled) return slot.GetComponentInChildren(filter!, includeLocal, excludeDisabled);
            return Cached<BipedRig, bool>(slot, new Key(Kind.Rig, null, 0, 0), false,
                static (s, _) => s.GetComponentInChildren<BipedRig>());
        }
    }

    [HarmonyPatch(typeof(Slot), nameof(Slot.FindChild), typeof(string), typeof(bool), typeof(bool), typeof(int))]
    static class NameSearch {
        static bool Prefix(Slot __instance, string name, bool matchSubstring, bool ignoreCase, int maxDepth, ref Slot? __result) {
            if (_engineSearch) return true;
            var flags = (matchSubstring ? 1 : 0) | (ignoreCase ? 2 : 0);
            __result = Cached<Slot, (string Name, bool Sub, bool Case, int Depth)>(__instance, new Key(Kind.Name, name, flags, maxDepth),
                (name, matchSubstring, ignoreCase, maxDepth), static (s, q) => s.FindChild(q.Name, q.Sub, q.Case, q.Depth));
            return false;
        }
    }

    [HarmonyPatch]
    static class TagSearch {
        static readonly MethodInfo PredicateFindChild = AccessTools.Method(typeof(Slot), nameof(Slot.FindChild), new[] { typeof(Predicate<Slot>), typeof(int) });
        static readonly ConcurrentDictionary<Type, FieldInfo?> TagFields = new();

        static MethodBase TargetMethod() => NodeCompute("ProtoFlux.Runtimes.Execution.Nodes.FrooxEngine.Slots.FindChildByTag");

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code, PredicateFindChild, AccessTools.Method(typeof(TagSearch), nameof(Find)), expected: 1);

        static Slot? Find(Slot slot, Predicate<Slot> filter, int maxDepth) {
            if (slot == null) throw new NullReferenceException();
            var target = filter?.Target;
            var field = target == null ? null : TagFields.GetOrAdd(target.GetType(), t => AccessTools.Field(t, "tag"));
            if (field == null || field.FieldType != typeof(string)) return slot.FindChild(filter!, maxDepth);
            var tag = (string?)field.GetValue(target);
            return Cached<Slot, (Predicate<Slot> Filter, int Depth)>(slot, new Key(Kind.Tag, tag, 0, maxDepth),
                (filter!, maxDepth), static (s, q) => s.FindChild(q.Filter, q.Depth));
        }
    }

    [HarmonyPatch(typeof(Slot), "InformChildAdded")]
    static class ChildAdded { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "InformChildRemoved")]
    static class ChildRemoved { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "InvalidateChildrenOrder")]
    static class ChildOrder { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "RunComponentAdded")]
    static class ComponentAdded { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "RunComponentRemoved")]
    static class ComponentRemoved { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "NameValueChanged")]
    static class NameChanged { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), "Initialize", typeof(World), typeof(bool))]
    static class TagWatch {
        static void Postfix(Slot __instance) {
            var slot = __instance;
            slot.Tag_Field.OnValueChange += _ => Bump(slot);
        }
    }

    [HarmonyPatch(typeof(Slot), nameof(Slot.Load))]
    static class Loaded { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(Slot), nameof(Slot.EndInitPhase))]
    static class Started { static void Postfix(Slot __instance) => Bump(__instance); }

    [HarmonyPatch(typeof(AvatarObjectSlot), "OnAwake")]
    static class BodyNodeWatch {
        static void Postfix(AvatarObjectSlot __instance) {
            var component = __instance;
            component.Node.OnValueChange += _ => Bump(component.Slot);
            Bump(component.Slot);
        }
    }
}
