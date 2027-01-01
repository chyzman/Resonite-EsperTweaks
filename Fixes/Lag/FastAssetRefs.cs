using EsperTweaks.Core.Patching;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using EsperTweaks.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch(typeof(Worker), "InitializeWorker")]
static class FastAssetRefs {
    const string References = "references", UpdateListeners = "updateListeners";

    sealed record Sets(AccessTools.FieldRef<object, HashSet<IAssetRef>?> References, AccessTools.FieldRef<object, HashSet<IAssetRef>?> Listeners);

    static readonly ConcurrentDictionary<Type, Sets?> ByType = new();

    static Sets? SetsOf(Type type) => ByType.GetOrAdd(type, t =>
        PatchTools.GenericBase(t, typeof(AssetProvider<>)) is { } provider
            ? new Sets(AccessTools.FieldRefAccess<object, HashSet<IAssetRef>?>(AccessTools.Field(provider, References)),
                AccessTools.FieldRefAccess<object, HashSet<IAssetRef>?>(AccessTools.Field(provider, UpdateListeners)))
            : null);

    static bool Prepare() {
        foreach (var name in new[] { References, UpdateListeners })
            if (AccessTools.Field(typeof(AssetProvider<>), name) == null)
                throw new MissingFieldException("AssetProvider`1", name);
        return true;
    }

    static void Postfix(Worker __instance) {
        if (!EsperTweaks.On(EsperTweaks.LessLag) || SetsOf(__instance.GetType()) is not { } sets) return;
        ref var refs = ref sets.References(__instance);
        refs = new HashSet<IAssetRef>(refs!, ByRefID<IAssetRef>.Instance);
        ref var listeners = ref sets.Listeners(__instance);
        listeners = new HashSet<IAssetRef>(ByRefID<IAssetRef>.Instance);
    }
}
