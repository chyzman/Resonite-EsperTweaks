using EsperTweaks.Core.Patching;
using System.Collections.Generic;
using System.Reflection;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch]
static class RemoveFromEnd {
    static IEnumerable<MethodBase> TargetMethods() => new[] {
        AccessTools.Method(typeof(World), "InternalRemoveLocalSlot"),
        AccessTools.Method(typeof(UpdateManager), "RemoveFromUpdateBucket"),
        AccessTools.Method(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.UnregisterNode)),
        AccessTools.Method(typeof(Slot), "InformChildRemoved"),
    };

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code,
            m => m.Name == "Remove" && m.GetParameters().Length == 1 && Replacement(m) != null,
            m => Replacement(m)!.MakeGenericMethod(m.DeclaringType!.GetGenericArguments()[0]));

    static MethodInfo? Replacement(MethodInfo remove) =>
        remove.DeclaringType is not { IsGenericType: true } owner ? null
        : owner.GetGenericTypeDefinition() == typeof(List<>) ? AccessTools.Method(typeof(RemoveFromEnd), nameof(Remove))
        : owner.GetGenericTypeDefinition() == typeof(SlimList<>) ? AccessTools.Method(typeof(RemoveFromEnd), nameof(RemoveSlim))
        : null;

    static bool Remove<T>(List<T> list, T item) {
        if (!EsperTweaks.On(EsperTweaks.LessLag)) return list.Remove(item);
        var i = LastIndexOf<List<T>, T>(list, item);
        if (i < 0) return false;
        list.RemoveAt(i);
        return true;
    }

    static bool RemoveSlim<T>(ref SlimList<T> list, T item) {
        if (!EsperTweaks.On(EsperTweaks.LessLag)) return list.Remove(item);
        var i = LastIndexOf<SlimList<T>, T>(list, item);
        if (i < 0) return false;
        list.RemoveAt(i);
        return true;
    }

    static int LastIndexOf<TList, T>(TList list, T item) where TList : IReadOnlyList<T> {
    var equal = EqualityComparer<T>.Default;
    for (var i = list.Count - 1; i >= 0; i--)
        if (equal.Equals(list[i], item)) return i;
    return -1;
}
}
