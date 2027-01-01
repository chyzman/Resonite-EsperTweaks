using System;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch(typeof(ContextMenuItem), nameof(ContextMenuItem.UpdateColor), new Type[0])]
static class ContextMenuColors {
    static readonly AccessTools.FieldRef<ContextMenuItem, SyncRef<ContextMenu>> Menu =
        AccessTools.FieldRefAccess<ContextMenuItem, SyncRef<ContextMenu>>("_menu");

    static bool Prefix(ContextMenuItem __instance) {
        if (!EsperTweaks.On(EsperTweaks.LessLag)) return true;
        var owner = Menu(__instance).Target?.Owner.Target;
        if (owner == null || owner == __instance.LocalUser) return true;
        __instance.Color.GetWasChangedAndClear();
        __instance.Highlight.GetWasChangedAndClear();
        return false;
    }
}
