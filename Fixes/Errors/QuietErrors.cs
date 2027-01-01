using EsperTweaks.Core.Patching;
using System.Linq;
using System.Reflection;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Errors;

static class QuietErrors {
    // Me when the language info gets told the language changed before it's actually set.
    [HarmonyPatch]
    static class LanguageAtStartup {
        static MethodBase TargetMethod() => PatchTools.Lambdas(typeof(CurrentLocaleInfo), "<OnLocaleChanged>").First();

        static bool Prefix(object __instance) =>
            Traverse.Create(__instance).Field("settings").GetValue() is not LocaleSettings { ActiveLocaleCode: null };
    }

    [HarmonyPatch]
    static class InputAfterTeardown {
        static MethodBase[] TargetMethods() => new MethodBase[] {
            AccessTools.Method(typeof(InteractionHandler), nameof(InteractionHandler.BeforeInputUpdate)),
            AccessTools.Method(typeof(ScreenController), nameof(ScreenController.BeforeInputUpdate)),
        };

        static bool Prefix(Component __instance) => !__instance.IsRemoved && __instance.World != null;
    }
}
