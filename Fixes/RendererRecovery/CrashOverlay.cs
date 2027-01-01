using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using FrooxEngine;

namespace EsperTweaks.Fixes.RendererRecovery;

// Imma be so honest I barely managed to get this working I
static class CrashOverlay {
    const string ImageResource = "Assets.RecoveringOverlay.png";
    const string Key = "esper.espertweaks.recovering";

    const string OverlayVersion = "FnTable:IVROverlay_027";
    const int CreateOverlaySlot = 1, DestroyOverlaySlot = 2, SetSortOrderSlot = 19, SetWidthSlot = 21,
        SetDeviceRelativeSlot = 34, ShowOverlaySlot = 41, SetFromFileSlot = 61;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint InitFn(ref int error, int type, [MarshalAs(UnmanagedType.LPStr)] string? startupInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr GetInterfaceFn([MarshalAs(UnmanagedType.LPStr)] string version, ref int error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ShutdownFn();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateFn([MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPStr)] string name, ref ulong handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int HandleFn(ulong handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int UIntFn(ulong handle, uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FloatFn(ulong handle, float value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DeviceRelativeFn(ulong handle, uint device, ref Matrix34 transform);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FileFn(ulong handle, [MarshalAs(UnmanagedType.LPStr)] string path);

    [StructLayout(LayoutKind.Sequential)]
    struct Matrix34 {
        public float M0, M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11;
    }

    static readonly string[] SteamIdentity = { "SteamAppId", "SteamGameId", "SteamOverlayGameId", "SteamAppUser" };

    static readonly object Order = new();
    static Task _last = Task.CompletedTask;

    static IntPtr _library;
    static ShutdownFn? _shutdown;
    static IntPtr _overlay;
    static ulong _handle;
    static bool _shown;

    internal static void Show(RenderSystem rs) {
        if (!rs.Engine.InputInterface.VR_Active) return;
        Queue(ShowNow, "show the recovering message in the headset");
    }

    internal static void Hide() => Queue(HideNow, "remove the recovering message from the headset");

    static void Queue(Action action, string what) {
        lock (Order)
            _last = _last.ContinueWith(_ => {
                try { action(); } catch (Exception e) { EsperTweaks.LogWarning($"Recovery: couldn't {what}: {e.GetBaseException().Message}"); }
            }, TaskScheduler.Default);
    }

    static void ShowNow() {
        if (_shown) return;
        var dll = Path.Combine(AppContext.BaseDirectory, "Renderer", "Renderite.Renderer_Data", "Plugins", "x86_64", "openvr_api.dll");
        if (!File.Exists(dll)) return;
        var image = WriteImage();
        if (_library == IntPtr.Zero) _library = NativeLibrary.Load(dll);
        var init = Export<InitFn>("VR_InitInternal2");
        var getInterface = Export<GetInterfaceFn>("VR_GetGenericInterface");
        _shutdown = Export<ShutdownFn>("VR_ShutdownInternal");
        var error = 0;
        var saved = new Dictionary<string, string?>();
        foreach (var name in SteamIdentity) { saved[name] = Environment.GetEnvironmentVariable(name); Environment.SetEnvironmentVariable(name, null); }
        try { init(ref error, 2 /* VRApplication_Overlay */, null); } finally { foreach (var kv in saved) Environment.SetEnvironmentVariable(kv.Key, kv.Value); }
        if (error != 0) throw new InvalidOperationException($"SteamVR init error {error}");
        _overlay = getInterface(OverlayVersion, ref error);
        if (_overlay == IntPtr.Zero || error != 0) {
            _shutdown();
            throw new InvalidOperationException($"no {OverlayVersion} (error {error})");
        }
        ulong handle = 0;
        Check(Slot<CreateFn>(CreateOverlaySlot)(Key, "EsperTweaks", ref handle), "create");
        _handle = handle;
        _shown = true;
        Slot<UIntFn>(SetSortOrderSlot)(handle, 100);
        Check(Slot<FileFn>(SetFromFileSlot)(handle, image), "set image");
        Slot<FloatFn>(SetWidthSlot)(handle, 1.2f);
        var transform = new Matrix34 { M0 = 1, M5 = 1, M10 = 1, M7 = -0.1f, M11 = -1.5f };
        Slot<DeviceRelativeFn>(SetDeviceRelativeSlot)(handle, 0 /* the headset */, ref transform);
        Check(Slot<HandleFn>(ShowOverlaySlot)(handle), "show");
        EsperTweaks.Log("Recovery: showing the recovering message in the headset.");
    }

    static void HideNow() {
        if (!_shown) return;
        _shown = false;
        try { Slot<HandleFn>(DestroyOverlaySlot)(_handle); } finally {
            _overlay = IntPtr.Zero;
            _shutdown!.Invoke();
        }
    }

    static string WriteImage() {
        using var stream = typeof(CrashOverlay).Assembly.GetManifestResourceStream(ImageResource)!;
        var path = Path.Combine(Path.GetTempPath(), "EsperTweaks-recovering.png");
        using (var file = File.Create(path)) stream.CopyTo(file);
        return path;
    }

    static T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    static T Slot<T>(int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(_overlay, index * IntPtr.Size));

    static void Check(int result, string what) {
        if (result != 0) throw new InvalidOperationException($"{what} failed (overlay error {result})");
    }
}
