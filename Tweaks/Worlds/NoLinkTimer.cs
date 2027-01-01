using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Worlds;

[HarmonyPatch(typeof(UIExtensions), nameof(UIExtensions.EnableTimeout), typeof(Button), typeof(int))]
static class NoLinkTimer {
    static bool Prefix(Button button) {
        if (!EsperTweaks.On(EsperTweaks.NoLinkTimer)) return true;
        return button?.Slot.GetComponentInParents<HyperlinkOpenDialog>() == null;
    }
}
