using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Grabbing;

static class GrabFixes {
    // What if actually used your damn laser smoothing setting?
    [HarmonyPatch(typeof(InteractionHandler), "UpdateInteractionAndLaser")]
    static class LaserHeldSmoothing {
        static readonly FieldInfo GrabSmoothing = AccessTools.Field(typeof(InteractionHandler), nameof(InteractionHandler.GrabSmoothing));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
            var list = code.ToList();
            var found = 0;
            foreach (var i in list.Where(i => i.LoadsField(GrabSmoothing))) {
                i.opcode = OpCodes.Call;
                i.operand = AccessTools.Method(typeof(LaserHeldSmoothing), nameof(Smoothing));
                found++;
            }
            if (found != 1) throw new InvalidOperationException($"expected 1 read of GrabSmoothing, found {found}");
            return list;
        }

        static Sync<float> Smoothing(InteractionHandler hand) => hand.Laser?.SmoothSpeed ?? hand.GrabSmoothing;
    }

    [HarmonyPatch(typeof(InteractionHandler), nameof(InteractionHandler.BeforeInputUpdate))]
    static class CursorLockLeak {
        static readonly AccessTools.FieldRef<InteractionHandler, LaserHoldInputs> Inputs =
            AccessTools.FieldRefAccess<InteractionHandler, LaserHoldInputs>("_laserHoldInputs");

        static void Postfix(InteractionHandler __instance) {
            if (__instance.IsRemoved || __instance.World == null) return;
            if (Inputs(__instance) is { Active: false }) __instance.Input.UnregisterCursorLock(__instance);
        }
    }
}
