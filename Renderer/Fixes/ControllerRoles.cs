using System;
using HarmonyLib;
using Valve.VR;

namespace EsperTweaks.Renderer.Fixes;

[HarmonyPatch(typeof(SteamVRDriver), nameof(SteamVRDriver.Initialize))]
static class ControllerRoles {
    static readonly AccessTools.FieldRef<SteamVRDriver, object> LeftData = AccessTools.FieldRefAccess<SteamVRDriver, object>("LeftData");
    static readonly AccessTools.FieldRef<SteamVRDriver, object> RightData = AccessTools.FieldRefAccess<SteamVRDriver, object>("RightData");
    static readonly Action<SteamVRDriver, int, bool> Connect =
        AccessTools.MethodDelegate<Action<SteamVRDriver, int, bool>>(AccessTools.Method(typeof(SteamVRDriver), "OnDeviceConnected"));
    static readonly Func<object, int> IndexOf = MakeIndexGetter();

    static SteamVRDriver? _driver;
    static bool _listening;

    static Func<object, int> MakeIndexGetter() {
        var property = AccessTools.Property(AccessTools.TypeByName("SteamControllerData"), "Index");
        return data => (int)property.GetValue(data);
    }

    static void Postfix(SteamVRDriver __instance) {
        _driver = __instance;
        if (_listening) return;
        _listening = true;
        SteamVR_Events.System(EVREventType.VREvent_TrackedDeviceRoleChanged).Listen(OnRoleChanged);
    }

    internal static void Forget(SteamVRDriver driver) {
        if (ReferenceEquals(_driver, driver)) _driver = null;
    }

    static void OnRoleChanged(VREvent_t _) {
        var driver = _driver;
        var system = OpenVR.System;
        if (driver is null || system == null) return;
        Check(driver, system, ETrackedControllerRole.LeftHand, LeftData(driver));
        Check(driver, system, ETrackedControllerRole.RightHand, RightData(driver));
    }

    static void Check(SteamVRDriver driver, CVRSystem system, ETrackedControllerRole role, object? active) {
        var holder = system.GetTrackedDeviceIndexForControllerRole(role);
        if (holder == OpenVR.k_unTrackedDeviceIndexInvalid || system.GetTrackedDeviceClass(holder) != ETrackedDeviceClass.Controller) return;
        if (active != null && IndexOf(active) == (int)holder) return;
        var side = role == ETrackedControllerRole.LeftHand ? "left hand" : "right hand";
        Log.Info($"Controllers: SteamVR moved the {side} to device {holder}{(active == null ? "" : $" (was {IndexOf(active)})")}, switching to it.");
        try { Connect(driver, (int)holder, true); } catch (Exception e) { Log.Warning($"Controllers: couldn't switch the {side} to device {holder} ({e.Message})."); }
    }
}
