using Elements.Core;
using FrooxEngine;
using FrooxEngine.Undo;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Dash;

static class FacetEditMode {
    [HarmonyPatch(typeof(SpawnOrDestroyExtensions), nameof(SpawnOrDestroyExtensions.CreateSpawnUndoPoint), typeof(Slot), typeof(string), typeof(System.Action<Worker>))]
    static class Spawned {
        static void Postfix(Slot slot) {
            if (!EsperTweaks.On(EsperTweaks.FacetSpawnEditMode) || !slot.World.IsUserspace()) return;
            if (slot.GetComponent<Facet>() is { IsStandalone.Value: true }) Userspace.UserInterfaceEditMode = true;
        }
    }

    [HarmonyPatch(typeof(InteractionHandler), "CanSaveItem")]
    static class MenuButton {
        static void Postfix(InteractionHandler __instance) {
            if (!EsperTweaks.On(EsperTweaks.FacetEditButton) || !HoldingFacet(__instance)) return;
            var menu = __instance.ContextMenu.Target;
            if (menu == null) return;
            var on = Userspace.UserInterfaceEditMode;
            menu.AddLocalActionItem((LocaleString)(on ? "Stop editing UI" : "Edit UI"), OfficialAssets.Graphics.Icons.General.EditText,
                on ? RadiantUI_Constants.Hero.YELLOW : RadiantUI_Constants.Hero.CYAN, (_, _) => {
                    Userspace.UserInterfaceEditMode = !Userspace.UserInterfaceEditMode;
                    __instance.CloseContextMenu();
                });
        }

        static bool HoldingFacet(InteractionHandler hand) {
            if (hand.World.IsUserspace() && Holds(hand.Grabber)) return true;
            return Userspace.GetControllerData(hand.Side.Value).userspaceController is { IsRemoved: false } userspaceHand && Holds(userspaceHand.Grabber);
        }

        static bool Holds(Grabber? grabber) {
            if (grabber == null) return false;
            foreach (var grabbed in grabber.GrabbedObjects)
                if (grabbed.Slot.GetComponent<Facet>() != null) return true;
            return false;
        }
    }
}
