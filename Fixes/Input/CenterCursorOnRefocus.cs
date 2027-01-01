using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.Input;

// don't open context menus in the lower left when you tab back in
[HarmonyPatch(typeof(Mouse), nameof(Mouse.Update))]
static class CenterCursorOnRefocus {
    static bool _locked;
    static RenderVector2 _lockedAt;

    struct Swap {
        public bool Swapped;
        public RenderVector2 Window, Desktop;
    }

    static void Prefix(Mouse __instance, MouseState state, out Swap __state) {
        __state = default;
        if (!state.isActive) return;
        var input = __instance.Input;
        if (input.IsCursorLocked && !input.CursorLockPosition.HasValue) {
            _locked = true;
            _lockedAt = state.windowPosition;
            return;
        }
        if (!_locked) return;
        var raw = state.windowPosition;
        if (raw.x != _lockedAt.x || raw.y != _lockedAt.y) {
            _locked = false;
            return;
        }
        var res = input.WindowResolution;
        var center = new RenderVector2(res.x * 0.5f, res.y * 0.5f);
        __state = new Swap { Swapped = true, Window = state.windowPosition, Desktop = state.desktopPosition };
        state.desktopPosition = new RenderVector2(
            state.desktopPosition.x + center.x - raw.x,
            state.desktopPosition.y + center.y - raw.y);
        state.windowPosition = center;
    }

    static void Postfix(MouseState state, Swap __state) {
        if (!__state.Swapped) return;
        state.windowPosition = __state.Window;
        state.desktopPosition = __state.Desktop;
    }
}
