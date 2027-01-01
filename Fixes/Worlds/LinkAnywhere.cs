using System.Collections.Generic;
using System.Reflection;
using EsperTweaks.Core.Patching;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Worlds;

[HarmonyPatch]
static class LinkAnywhere {
    static readonly MethodInfo IsAuthority = AccessTools.PropertyGetter(typeof(World), nameof(World.IsAuthority));

    static IEnumerable<MethodBase> TargetMethods() => new MethodBase[] {
        AccessTools.Method(typeof(ResoniteLinkPermissionsExtensions), "CheckResoniteLinkPermission"),
        AccessTools.Method(typeof(World), nameof(World.StartResoniteLink)),
        AccessTools.Method(typeof(SessionControlDialog), "OnEnableResoniteLink"),
    };

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
        PatchTools.ReplaceCalls(code, IsAuthority, AccessTools.Method(typeof(LinkAnywhere), nameof(Anyone)), expected: 1);

    static bool Anyone(World world) => true;
}
