using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Leaks;

// stop resonitelink from leaking every single element it ever touches
[HarmonyPatch(typeof(ReferenceController), nameof(ReferenceController.UnregisterReference))]
static class ResoniteLinkMoreLikeResoniteLeaks {
    static readonly AccessTools.FieldRef<ResoniteLinkReferenceManager, BiDictionary<string, IWorldElement>> Map =
        AccessTools.FieldRefAccess<ResoniteLinkReferenceManager, BiDictionary<string, IWorldElement>>("_references");

    static void Postfix(ReferenceController __instance, IWorldElement objectToUnregister) {
        var link = __instance.World?.ResoniteLink;
        if (link == null) return;
        Map(link.References).RemoveBySecond(objectToUnregister);
    }
}
