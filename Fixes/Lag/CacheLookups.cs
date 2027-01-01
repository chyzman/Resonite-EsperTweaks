using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

static class CacheLookups {
    static bool Lookup<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, TKey key, ref TValue result, out bool store) where TKey : notnull {
        store = false;
        if (key is null || !EsperTweaks.On(EsperTweaks.LessLag)) return true;
        if (cache.TryGetValue(key, out result!)) return false;
        store = true;
        return true;
    }

    static void Store<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, TKey key, TValue result, bool store) where TKey : notnull {
        if (store) cache[key] = result;
    }

    [HarmonyPatch(typeof(ReflectionExtensions), nameof(ReflectionExtensions.IsValidGenericType))]
    static class TypeCheck {
        static readonly ConcurrentDictionary<(Type, bool), bool> Known = new();
        static bool Prefix(Type type, bool validForInstantiation, ref bool __result, out bool __state) =>
            Lookup(Known, (type, validForInstantiation), ref __result, out __state);
        static void Postfix(Type type, bool validForInstantiation, bool __result, bool __state) =>
            Store(Known, (type, validForInstantiation), __result, __state);
    }

    [HarmonyPatch(typeof(DatatypeColorHelper), nameof(DatatypeColorHelper.GetTypeColor))]
    static class TypeColor {
        static readonly ConcurrentDictionary<Type, colorX> Known = new();
        static bool Prefix(Type type, ref colorX __result, out bool __state) => Lookup(Known, type, ref __result, out __state);
        static void Postfix(Type type, colorX __result, bool __state) => Store(Known, type, __result, __state);
    }

    [HarmonyPatch(typeof(ReflectionExtensions), nameof(ReflectionExtensions.GetVectorDimensions))]
    static class VectorDimensions {
        static readonly ConcurrentDictionary<Type, int> Known = new();
        static bool Prefix(Type type, ref int __result, out bool __state) => Lookup(Known, type, ref __result, out __state);
        static void Postfix(Type type, int __result, bool __state) => Store(Known, type, __result, __state);
    }

    [HarmonyPatch(typeof(ReflectionExtensions), nameof(ReflectionExtensions.GetVectorBaseType))]
    static class VectorBaseType {
        static readonly ConcurrentDictionary<Type, Type> Known = new();
        static bool Prefix(Type type, ref Type __result, out bool __state) => Lookup(Known, type, ref __result, out __state);
        static void Postfix(Type type, Type __result, bool __state) => Store(Known, type, __result, __state);
    }

    [HarmonyPatch(typeof(ReflectionExtensions), nameof(ReflectionExtensions.GetMatrixDimensions))]
    static class MatrixDimensions {
        static readonly ConcurrentDictionary<Type, int2> Known = new();
        static bool Prefix(Type type, ref int2 __result, out bool __state) => Lookup(Known, type, ref __result, out __state);
        static void Postfix(Type type, int2 __result, bool __state) => Store(Known, type, __result, __state);
    }

    [HarmonyPatch(typeof(TypeManager), nameof(TypeManager.EncodeType), typeof(Type))]
    static class TypeName {
        static readonly ConditionalWeakTable<TypeManager, ConcurrentDictionary<Type, string>> Known = new();
        static bool Prefix(TypeManager __instance, Type type, ref string __result, out bool __state) =>
            Lookup(Known.GetOrCreateValue(__instance), type, ref __result, out __state);
        static void Postfix(TypeManager __instance, Type type, string __result, bool __state) =>
            Store(Known.GetOrCreateValue(__instance), type, __result, __state);
    }

    [HarmonyPatch(typeof(DynamicVariableHelper), nameof(DynamicVariableHelper.ParsePath))]
    static class VariablePath {
        static readonly ConcurrentDictionary<string, (string? Space, string? Name)> Known = new();

        static bool Prefix(string path, ref string? spaceName, ref string? variableName, out bool __state) {
            (string? Space, string? Name) parsed = default;
            if (Lookup(Known, path, ref parsed, out __state)) return true;
            (spaceName, variableName) = parsed;
            return false;
        }

        static void Postfix(string path, string? spaceName, string? variableName, bool __state) {
            if (!__state) return;
            if (Known.Count > 10000) Known.Clear();
            Known[path] = (spaceName, variableName);
        }
    }

    [HarmonyPatch(typeof(Engine), nameof(Engine.IsAprilFools), MethodType.Getter)]
    static class AprilFools {
        sealed record Window(long From, long Until, bool Answer);

        static readonly AccessTools.FieldRef<bool> Forced = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(Engine), "_forceAprilFools"));
        static Window? _window;

        static bool Prefix(Engine __instance, ref bool __result, out Window? __state) {
            __state = null;
            if (!EsperTweaks.On(EsperTweaks.LessLag) || __instance.InUniverse || Forced()) return true;
            var now = DateTime.UtcNow;
            if (_window is { } w && now.Ticks >= w.From && now.Ticks < w.Until) {
                __result = w.Answer;
                return false;
            }
            __state = new Window(now.Ticks, NextDateChange(now).Ticks, false);
            return true;
        }

        static void Postfix(bool __result, Window? __state) {
            if (__state != null && DateTime.UtcNow.Ticks < __state.Until) _window = __state with { Answer = __result };
        }

        static DateTime NextDateChange(DateTime utcNow) {
            var utc9Midnight = utcNow.AddHours(-9).Date.AddDays(1).AddHours(9);
            var local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.Local);
            var localMidnight = utcNow + (local.Date.AddDays(1) - local) - TimeSpan.FromHours(1);
            return utc9Midnight < localMidnight ? utc9Midnight : localMidnight;
        }
    }
}
