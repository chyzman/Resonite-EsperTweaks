using System;
using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch(typeof(Attribute), nameof(Attribute.GetCustomAttribute), typeof(MemberInfo), typeof(Type), typeof(bool))]
static class CacheAttributes {
    readonly record struct Key(Module? Module, int Token, Type? Owner, Type? Reflected, Type Attribute, bool Inherit);

    static readonly ConcurrentDictionary<Key, Attribute?> Known = new();
    static readonly Type RuntimeType = typeof(object).GetType();

    static Key? KeyOf(MemberInfo element, Type attributeType, bool inherit) {
        if (element is Type type)
            return type.GetType() == RuntimeType ? new Key(null, 0, type, null, attributeType, inherit) : null;
        if (element.GetType().Namespace != "System.Reflection") return null;
        return new Key(element.Module, element.MetadataToken, element.DeclaringType, element.ReflectedType, attributeType, inherit);
    }

    static bool Prefix(MemberInfo element, Type attributeType, bool inherit, ref Attribute? __result, out Key? __state) {
        __state = null;
        if (element == null || attributeType == null || !EsperTweaks.On(EsperTweaks.LessLag)) return true;
        if (KeyOf(element, attributeType, inherit) is not { } key) return true;
        if (Known.TryGetValue(key, out __result)) return false;
        __state = key;
        return true;
    }

    static void Postfix(Attribute? __result, Key? __state) {
        if (__state is { } key) Known[key] = __result;
    }
}
