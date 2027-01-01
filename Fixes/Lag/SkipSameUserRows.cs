using System.Linq;
using System.Runtime.CompilerServices;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Lag;

[HarmonyPatch(typeof(UserInspectorItem), "RebuildUser")]
static class SkipSameUserRows {
    sealed class Built(User user, ushort[] groups) {
        public readonly User User = user;
        public readonly ushort[] Groups = groups;
    }

    static readonly ConditionalWeakTable<UserInspectorItem, Built> Shown = new();

    static bool Prefix(UserInspectorItem __instance, User ____setupUser, out ushort[]? __state) {
        __state = null;
        if (____setupUser == null || !EsperTweaks.On(EsperTweaks.LessLag)) return true;
        __state = ____setupUser.StreamGroupManager.Groups.Select(g => g.GroupIndex).ToArray();
        return !(Shown.TryGetValue(__instance, out var built)
            && built.User == ____setupUser
            && built.Groups.SequenceEqual(__state)
            && __instance.Slot.ChildrenCount > 0);
    }

    static void Postfix(UserInspectorItem __instance, User ____setupUser, ushort[]? __state) {
        if (__state != null) Shown.AddOrUpdate(__instance, new Built(____setupUser, __state));
    }
}
