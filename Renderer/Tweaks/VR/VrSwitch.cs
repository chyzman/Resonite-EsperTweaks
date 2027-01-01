using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EsperTweaks.Renderer.Fixes;
using EsperTweaks.Shared;
using HarmonyLib;
using Renderite.Shared;
using Renderite.Unity;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR;
using Valve.VR;

namespace EsperTweaks.Renderer.Tweaks.VR;

[HarmonyPatch]
static class VrSwitch {
    static bool Prepare() => Settings.VrHotswap;

    enum State { Starting, Off, Loading, On }

    static State _state;
    static long _nextTry, _absentSince;
    static IntPtr _wantEvent;

    const double PollSeconds = 2, RetryAfterFailedLoad = 3, RetryAfterLeaving = 5, RetryAfterError = 30;

    const double HeadsetGoneAfter = 3;

    static long In(double seconds) => Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);

    static readonly AccessTools.FieldRef<RenderingManager, HeadOutput> SetVrOutput = AccessTools.FieldRefAccess<RenderingManager, HeadOutput>("_vrOutput");
    static readonly AccessTools.FieldRef<RenderingManager, HeadOutput> SetScreenOutput = AccessTools.FieldRefAccess<RenderingManager, HeadOutput>("_screenOutput");
    static readonly AccessTools.FieldRef<RenderingManager, bool?> LastVRactive = AccessTools.FieldRefAccess<RenderingManager, bool?>("_lastVRactive");
    static readonly AccessTools.FieldRef<bool> SteamVrEnabled = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(SteamVR), "_enabled"));
    static readonly Action<RenderingManager, GameObject> RegisterInputDrivers =
        AccessTools.MethodDelegate<Action<RenderingManager, GameObject>>(AccessTools.Method(typeof(RenderingManager), "RegisterInputDrivers"));
    static readonly AccessTools.FieldRef<InputManager, List<InputDriver>> Drivers = AccessTools.FieldRefAccess<InputManager, List<InputDriver>>("drivers");
    static readonly AccessTools.FieldRef<InputManager, List<IOutputDriver>> OutputDrivers = AccessTools.FieldRefAccess<InputManager, List<IOutputDriver>>("outputDrivers");
    static readonly AccessTools.FieldRef<InputManager, Action<bool>> ActiveChanged = AccessTools.FieldRefAccess<InputManager, Action<bool>>("OnVR_ActiveChanged");

    [HarmonyPatch(typeof(RenderingManager), "InitializeHeadOutputs")]
    [HarmonyPrefix]
    static bool StartUp(RenderingManager __instance, HeadOutputDevice device, ref HeadOutputDevice __result) {
        __instance.PostProcessingUpdated += RememberPostProcessing;
        if (device != HeadOutputDevice.SteamVR && device != HeadOutputDevice.WindowsMR) {
            _state = State.Off;
            return true;
        }
        if (VrReady()) {
            _state = State.On;
            return true;
        }
        Log.Warning("VR: couldn't start VR (headset off?)");
        var screen = HeadOutput.GetHeadObject(HeadOutputDevice.Screen);
        SetScreenOutput(__instance) = screen;
        RegisterInputDrivers(__instance, screen.gameObject);
        _state = State.Off;
        _nextTry = In(PollSeconds);
        __instance.StartCoroutine(UnloadXR());
        __result = device;
        return false;
    }

    [HarmonyPatch(typeof(RenderingManager), "UpdateVR_Active")]
    [HarmonyPrefix]
    static void Guard(ref bool vrActive) {
        if (vrActive && _state != State.On) vrActive = false;
    }

    [HarmonyPatch(typeof(SteamVR_Behaviour), "OnQuit")]
    [HarmonyPrefix]
    static bool OnSteamVRQuit() {
        Leave(RenderingManager.Instance, "SteamVR is closing");
        return false;
    }

    [HarmonyPatch(typeof(RenderingManager), "Update")]
    [HarmonyPostfix]
    static void Tick(RenderingManager __instance) {
        var now = Stopwatch.GetTimestamp();
        if (_state == State.On) {
            if (XRDevice.isPresent) _absentSince = 0;
            else if (_absentSince == 0) _absentSince = now;
            else if (now - _absentSince > HeadsetGoneAfter * Stopwatch.Frequency) Leave(__instance, "lost the headset");
            return;
        }
        if (_state != State.Off) return;
        if (_watching) WatchForQuit();
        if (now < _nextTry) return;
        _nextTry = In(PollSeconds);
        if (!Wanted(__instance)) {
            StopWatching();
            return;
        }
        if (!HeadsetConnected()) return;
        StopWatching();
        _state = State.Loading;
        __instance.StartCoroutine(Load(__instance));
    }

    static bool _watching;
    static EVRInitError _lastError;

    static bool HeadsetConnected() {
        try {
            if (!_watching) {
                var error = EVRInitError.None;
                OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
                if (error != EVRInitError.None) {
                    if (error != _lastError && error != EVRInitError.Init_NoServerForBackgroundApp)
                        Log.Info($"VR: waiting on SteamVR ({error}).");
                    _lastError = error;
                    return false;
                }
                _watching = true;
                _lastError = EVRInitError.None;
            }
            var system = OpenVR.System;
            if (system == null) {
                StopWatching();
                return false;
            }
            return system.IsTrackedDeviceConnected(OpenVR.k_unTrackedDeviceIndex_Hmd);
        } catch (Exception e) {
            Log.Warning($"VR: SteamVR wouldn't tell us about the headset ({e.Message}). Trying again in {RetryAfterError} s.");
            StopWatching();
            _nextTry = In(RetryAfterError);
            return false;
        }
    }

    static void WatchForQuit() {
        try {
            var system = OpenVR.System;
            if (system == null) { StopWatching(); return; }
            var vrEvent = new VREvent_t();
            var size = (uint)Marshal.SizeOf(typeof(VREvent_t));
            while (system.PollNextEvent(ref vrEvent, size))
                if ((EVREventType)vrEvent.eventType == EVREventType.VREvent_Quit) {
                    StopWatching();
                    return;
                }
        } catch {
            StopWatching();
        }
    }

    static void StopWatching() {
        if (!_watching) return;
        _watching = false;
        try { OpenVR.Shutdown(); } catch (Exception e) { Log.Warning($"VR: closing our SteamVR watch connection threw ({e.Message}), whatever."); }
    }

    static IEnumerator Load(RenderingManager manager) {
        Log.Info("VR: SteamVR and the headset are up, loading VR.");
        XRSettings.LoadDeviceByName("openvr");
        yield return null;
        XRSettings.enabled = true;
        yield return null;
        if (VrReady() && TryCreateHeadOutput(manager)) {
            _state = State.On;
            _absentSince = 0;
            Log.Info("VR: loaded, you're good.");
            yield break;
        }
        Log.Warning($"VR: didn't load, trying again in {RetryAfterFailedLoad} s.");
        yield return UnloadXR();
        _state = State.Off;
        _nextTry = In(RetryAfterFailedLoad);
    }

    static bool TryCreateHeadOutput(RenderingManager manager) {
        HeadOutput? head = null;
        try {
            SteamVrEnabled() = true;
            ForgetSession();
            head = HeadOutput.GetHeadObject(HeadOutputDevice.SteamVR);
            SetVrOutput(manager) = head;
            RegisterInputDrivers(manager, head.gameObject);
            ApplyPostProcessing(head);
            SteamVR_ActionSet_Manager.SetChanged();
            LastVRactive(manager) = null;
            return true;
        } catch (Exception e) {
            Log.Error($"VR: setting up the VR view blew up: {e}");
            if (head != null) TakeApart(manager, head);
            return false;
        }
    }

    static PostProcessingConfig? _postProcessing;

    static void RememberPostProcessing(PostProcessingConfig settings) {
        _postProcessing ??= new PostProcessingConfig();
        _postProcessing.motionBlurIntensity = settings.motionBlurIntensity;
        _postProcessing.bloomIntensity = settings.bloomIntensity;
        _postProcessing.ambientOcclusionIntensity = settings.ambientOcclusionIntensity;
        _postProcessing.screenSpaceReflections = settings.screenSpaceReflections;
        _postProcessing.antialiasing = settings.antialiasing;
    }

    static void ApplyPostProcessing(HeadOutput head) {
        if (_postProcessing == null) return;
        foreach (var cameraSettings in head.transform.root.GetComponentsInChildren<CameraPostprocessingManager>(true))
            cameraSettings.UpdatePostProcessing(_postProcessing);
    }

    static void Leave(RenderingManager manager, string reason) {
        if (_state != State.On) return;
        _state = State.Off;
        _nextTry = In(RetryAfterLeaving);
        Log.Warning($"VR: {reason}, dropping you to desktop instead of killing the game.");
        TakeApart(manager, manager.VROutput);
        var screen = manager.ScreenOutput;
        if (!screen.gameObject.activeSelf) screen.gameObject.SetActive(true);
        try { SteamVR.SafeDispose(); } catch (Exception e) { Log.Warning($"VR: Valve's plugin threw while closing ({e.Message})"); }
        ForgetSession();
        manager.StartCoroutine(UnloadXR());
    }

    static void ForgetSession() {
        SteamVR_Input.initialized = false;
        Array.Clear(SteamVR.connected, 0, SteamVR.connected.Length);
    }

    static void TakeApart(RenderingManager manager, HeadOutput head) {
        var input = manager.Input;
        foreach (var driver in head.GetComponentsInChildren<InputDriver>(true)) {
            Drivers(input).Remove(driver);
            if (driver is IOutputDriver output) OutputDrivers(input).Remove(output);
            var handlers = ActiveChanged(input);
            if (handlers != null)
                foreach (var handler in handlers.GetInvocationList())
                    if (ReferenceEquals(handler.Target, driver)) ActiveChanged(input) = (Action<bool>)Delegate.Remove(ActiveChanged(input), handler);
            if (driver is SteamVRDriver steamVR) Unlisten(steamVR);
        }
        var vr = input.State.vr;
        vr.headsetState = null!;
        vr.userPresentInHeadset = false;
        vr.dashboardOpen = false;
        vr.controllers?.Clear();
        vr.trackers?.Clear();
        vr.trackingReferences?.Clear();
        vr.hands?.Clear();
        SetVrOutput(manager) = null!;
        LastVRactive(manager) = null;
        UnityEngine.Object.Destroy(head.transform.root.gameObject);
    }

    static void Unlisten(SteamVRDriver driver) {
        ControllerRoles.Forget(driver);
        try {
            SteamVR_Events.NewPoses.Remove(Handler<UnityAction<TrackedDevicePose_t[]>>(driver, "OnNewPoses"));
            SteamVR_Events.DeviceConnected.Remove(Handler<UnityAction<int, bool>>(driver, "OnDeviceConnected"));
            SteamVR_Events.System(EVREventType.VREvent_DashboardActivated).Remove(Handler<UnityAction<VREvent_t>>(driver, "OnDashboardActivated"));
            SteamVR_Events.System(EVREventType.VREvent_DashboardDeactivated).Remove(Handler<UnityAction<VREvent_t>>(driver, "OnDashboardDeactivated"));
        } catch (Exception e) {
            Log.Warning($"VR: couldn't unhook the old SteamVR driver from Valve's events ({e.Message}), sure hope that won't bite us in the ass later");
        }
    }

    static T Handler<T>(object target, string method) where T : Delegate =>
        (T)Delegate.CreateDelegate(typeof(T), target, AccessTools.Method(target.GetType(), method));

    static IEnumerator UnloadXR() {
        XRSettings.LoadDeviceByName("None");
        yield return null;
        XRSettings.enabled = false;
    }

    static bool VrReady() {
        try {
            return XRDevice.isPresent && string.Equals(XRSettings.loadedDeviceName, "OpenVR", StringComparison.OrdinalIgnoreCase) && OpenVR.System != null;
        } catch {
            return false;
        }
    }

    const uint Synchronize = 0x00100000, WaitObject0 = 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenEventW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    static bool Wanted(RenderingManager manager) {
        if (_wantEvent == IntPtr.Zero) {
            _wantEvent = OpenEventW(Synchronize, false, RendererLink.WantVrEvent(Engine.ProcessId(manager)));
            if (_wantEvent == IntPtr.Zero) return false;
        }
        return WaitForSingleObject(_wantEvent, 0) == WaitObject0;
    }
}
