using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Reflection;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Worlds;


[HarmonyPatch(typeof(WorldLoadProgress), "OnCommonUpdate")]
static class LoadingIndicator {
    static readonly MethodInfo Initial = AccessTools.PropertyGetter(typeof(WorldAssetManager), nameof(WorldAssetManager.InitialAssetsLoaded));
    static readonly AccessTools.FieldRef<WorldAssetManager, DateTime> LastChange =
        AccessTools.FieldRefAccess<WorldAssetManager, DateTime>("_lastLoadedAssetsChange");

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code, Initial, AccessTools.Method(typeof(LoadingIndicator), nameof(Done)));

    static bool Done(WorldAssetManager assets) {
        if (assets.InitialAssetsLoaded) return true;
        if (assets.World == null || assets.World.Time.LocalWorldTime <= 10.0 || assets.TotalAssetsToLoad <= 0) return false;
        var loaded = (float)assets.TotalAssetsLoaded / assets.TotalAssetsToLoad;
        var quiet = (DateTime.UtcNow - LastChange(assets)).TotalSeconds;
        return loaded >= 0.97f && quiet >= 5 || loaded >= 0.9f && quiet >= 20;
    }
}
