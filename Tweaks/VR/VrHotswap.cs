using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using EsperTweaks.Fixes.Input;
using EsperTweaks.Shared;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Tweaks.VR;

static class VrHotswap {
    static bool On => EsperTweaks.On(EsperTweaks.VrHotswap);

    static EventWaitHandle? _want;
    static volatile bool _available;
    static bool _enterOnArrive, _asked, _waiting;

    static readonly AccessTools.FieldRef<InputInterface, bool> VrActive = AccessTools.FieldRefAccess<InputInterface, bool>("_vrActive");
    static readonly AccessTools.FieldRef<InputInterface, bool> NextVrActive = AccessTools.FieldRefAccess<InputInterface, bool>("_nextVRactive");
    static readonly MethodInfo SetDevice = AccessTools.PropertySetter(typeof(InputInterface), nameof(InputInterface.HeadOutputDevice));

    [HarmonyPatch(typeof(InputInterface), MethodType.Constructor, typeof(Engine), typeof(HeadOutputDevice))]
    static class Created {
        static void Postfix(InputInterface __instance) {
            try {
                _want = new EventWaitHandle(false, EventResetMode.ManualReset, RendererLink.WantVrEvent(Environment.ProcessId));
                if (On && __instance.HeadOutputDevice.IsVRViewSupported()) {
                    _want.Set();
                    _enterOnArrive = true;
                }
            } catch (Exception e) {
                EsperTweaks.LogWarning($"VR: couldn't make the event the renderer listens to, so VR hotswap won't work ({e.Message}).");
            }
        }
    }

    [HarmonyPatch(typeof(InputInterface), "ProcessInputState")]
    static class Arrivals {
        static void Prefix(InputInterface __instance, InputState state) {
            var here = state.vr?.headsetState != null;
            if (here == _available) return;
            _available = here;
            if (!On) return;
            if (here) {
                EsperTweaks.Log("VR: it's here.");
                if (!__instance.HeadOutputDevice.IsVRViewSupported()) {
                    EsperTweaks.Log("VR: you launched in desktop, so this is a SteamVR session now.");
                    SetDevice.Invoke(__instance, new object[] { HeadOutputDevice.SteamVR });
                }
                _waiting = false;
                if (_asked) {
                    _asked = _enterOnArrive = false;
                    __instance.VR_Active = true;
                } else if (_enterOnArrive) {
                    _enterOnArrive = false;
                    if (!__instance.VR_HotswitchingEnabled) NextVrActive(__instance) = true;
                }
            } else {
                EsperTweaks.Log("VR: it's gone.");
                LetGoOfDevices(__instance);
                if (VrActive(__instance)) {
                    _enterOnArrive = true;
                    Notify("VR died, you're on desktop now. You'll go back into VR once your headset's back.");
                }
            }
        }
    }

    static readonly AccessTools.FieldRef<InputInterface, VR_Manager> VrManager = AccessTools.FieldRefAccess<InputInterface, VR_Manager>("_vrManager");
    static readonly AccessTools.FieldRef<VR_Manager, GeneralHeadset> Headset = AccessTools.FieldRefAccess<VR_Manager, GeneralHeadset>("_headset");
    static readonly AccessTools.FieldRef<VR_Manager, Dictionary<string, MappableTrackedObject>> BoundHands = AccessTools.FieldRefAccess<VR_Manager, Dictionary<string, MappableTrackedObject>>("_controllerBoundHands");
    static readonly AccessTools.FieldRef<VR_Manager, Dictionary<string, ViveTracker>> Trackers = AccessTools.FieldRefAccess<VR_Manager, Dictionary<string, ViveTracker>>("_trackers");
    static readonly AccessTools.FieldRef<VR_Manager, Dictionary<string, TrackedObject>> References = AccessTools.FieldRefAccess<VR_Manager, Dictionary<string, TrackedObject>>("_trackingReferences");
    static readonly AccessTools.FieldRef<VR_Manager, Dictionary<string, Hand>> Hands = AccessTools.FieldRefAccess<VR_Manager, Dictionary<string, Hand>>("_hands");
    static readonly MethodInfo SetHandTracking = AccessTools.Method(typeof(VR_Manager), "SetHandTracking");

    static void LetGoOfDevices(InputInterface input) {
        try {
            var vr = VrManager(input);
            if (Headset(vr) is { } headset) {
                headset.IsDeviceActive = false;
                headset.IsTracking = false;
            }
            foreach (var controller in ControllerSwitch.Controllers(vr).Values) {
                controller.IsDeviceActive = false;
                controller.IsTracking = false;
            }
            foreach (var hand in BoundHands(vr).Values) {
                hand.IsDeviceActive = false;
                hand.IsTracking = false;
            }
            foreach (var tracker in Trackers(vr).Values) {
                tracker.IsDeviceActive = false;
                tracker.IsTracking = false;
            }
            foreach (var reference in References(vr).Values) reference.IsTracking = false;
            foreach (var hand in Hands(vr).Values) {
                VR_Manager.SetHandDeviceActive(hand, false);
                SetHandTracking.Invoke(null, new object[] { hand, false, false });
            }
        } catch (Exception e) {
            EsperTweaks.LogWarning($"VR: couldn't turn off the VR devices, your avatar might stay stuck in its last VR pose ({e.Message}).");
        }
    }

    [HarmonyPatch(typeof(InputInterface), nameof(InputInterface.Update))]
    static class ViewCheck {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code, AccessTools.Method(typeof(HeadOutputDeviceExtension), nameof(HeadOutputDeviceExtension.IsVRViewSupported), new[] { typeof(HeadOutputDevice) }),
                AccessTools.Method(typeof(VrHotswap), nameof(VrViewPossible)), 1);
    }

    static bool VrViewPossible(HeadOutputDevice device) => device.IsVRViewSupported() && (_available || !On);

    [HarmonyPatch(typeof(InputInterface), nameof(InputInterface.VR_Active), MethodType.Setter)]
    static class Requests {
        static void Prefix(InputInterface __instance, bool value) {
            if (!On || !value || _available || VrActive(__instance)) return;
            if (_waiting) {
                _waiting = _asked = _enterOnArrive = false;
                _want?.Reset();
                Notify("Ok, not waiting for VR anymore.");
                return;
            }
            _waiting = _asked = true;
            _want?.Set();
            StartSteamVR();
            Notify("Starting VR. You'll switch in once SteamVR and the headset are ready (F8 again to stop waiting).");
        }
    }

    static void StartSteamVR() {
        try {
            Process.Start(new ProcessStartInfo("steam://rungameid/250820") { UseShellExecute = true })?.Dispose();
            EsperTweaks.Log("VR: starting SteamVR.");
        } catch (Exception e) {
            EsperTweaks.LogWarning($"VR: couldn't start SteamVR, start it yourself ({e.Message}).");
        }
    }

    static void Notify(string message) {
        EsperTweaks.Log($"VR: {message}");
        NotificationPanel.ShowNotification(null!, message, null!, RadiantUI_Constants.Hero.CYAN, NotificationType.Full);
    }
}
