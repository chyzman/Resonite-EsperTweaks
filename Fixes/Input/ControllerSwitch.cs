using System.Collections.Generic;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.Input;

// Fix controllers switching probably
[HarmonyPatch(typeof(VR_Manager), nameof(VR_Manager.Update))]
static class ControllerSwitch {
    internal static readonly AccessTools.FieldRef<VR_Manager, Dictionary<string, ControllerBase>> Controllers =
        AccessTools.FieldRefAccess<VR_Manager, Dictionary<string, ControllerBase>>("_controllers");
    static readonly AccessTools.FieldRef<InputInterface, IStandardController> Left =
        AccessTools.FieldRefAccess<InputInterface, IStandardController>("leftController");
    static readonly AccessTools.FieldRef<InputInterface, IStandardController> Right =
        AccessTools.FieldRefAccess<InputInterface, IStandardController>("rightController");

    static void Postfix(VR_Manager __instance, VR_InputsState state) {
        if (state?.controllers == null) return;
        var input = __instance.Input;
        ControllerBase? left = null, right = null;
        int leftCount = 0, rightCount = 0;
        var known = Controllers(__instance);
        foreach (var controllerState in state.controllers) {
            if (controllerState == null || !controllerState.isDeviceActive || controllerState.deviceID == null) continue;
            if (!known.TryGetValue(controllerState.deviceID, out var controller)) continue;
            if (controllerState.side == Chirality.Left) { left = controller; leftCount++; } else if (controllerState.side == Chirality.Right) { right = controller; rightCount++; }
        }
        // Exactly one active controller per side; anything else is left to the engine as before.
        if (leftCount == 1) Pick(input, left!, Left(input));
        if (rightCount == 1) Pick(input, right!, Right(input));
    }

    static void Pick(InputInterface input, ControllerBase active, IStandardController current) {
        if (ReferenceEquals(active, current) || (current != null && current.Side != active.Side)) return;
        EsperTweaks.Log($"Controllers: your {active.Side} controller is {active.Name} now (was {current?.Name ?? "nothing"}). The game would've kept using the old one.");
        input.RegisterController(active);
    }
}
