using System;
using System.Runtime.InteropServices;

namespace EsperTweaks.Renderer.Tweaks.Foveation;

// Shit from NVIDIA's NVAPI SDK
static unsafe class NvApi {
    public const int TileSize = 16;
    public const int MaxViewports = 16;
    public const int MaxRates = 16;

    public const int Rate1x1 = 5;
    public const int Rate2x1 = 6;
    public const int Rate2x2 = 8;

    const uint IdInitialize = 0x0150e828;
    const uint IdGetGraphicsCaps = 0x52b1499a;
    const uint IdSetViewportsRates = 0x34f7938f;
    const uint IdCreateRateView = 0x99ca2dff;
    const uint IdSetRateView = 0x1b0c2f83;

    [StructLayout(LayoutKind.Sequential)]
    public struct GraphicsCaps { 
        public uint Bits;
        public ushort MajorSM, MinorSM, MajorCudaSM, MinorCudaSM;
        public fixed uint Reserved[13];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RateViewDesc {
        public uint Version;
        public uint Format;
        public uint ViewDimension;
        public uint MipSlice, Unused1, Unused2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ViewportRates {
        public byte Enable;
        public byte Pad1, Pad2, Pad3;
        public fixed int Table[MaxRates];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ViewportsRates {
        public uint Version;
        public uint NumViewports;
        public ViewportRates* Viewports;
    }

    public static uint Version<T>(uint ver) where T : unmanaged => (uint)sizeof(T) | (ver << 16);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QueryInterfaceFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetGraphicsCapsFn(IntPtr device, uint version, GraphicsCaps* caps);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateRateViewFn(IntPtr device, IntPtr resource, RateViewDesc* desc, out IntPtr view);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int SetRateViewFn(IntPtr context, IntPtr view);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int SetViewportsRatesFn(IntPtr context, ViewportsRates* desc);

    static CreateRateViewFn? _createRateView;
    public static SetRateViewFn? SetRateView;
    public static SetViewportsRatesFn? SetViewportsRates;
    static GetGraphicsCapsFn? _getCaps;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

    public static bool Load(out string why) {
        why = "";
        var module = LoadLibrary("nvapi64.dll");
        if (module == IntPtr.Zero) { why = "no NVIDIA driver here (no nvapi64.dll)"; return false; }
        var query = GetProcAddress(module, "nvapi_QueryInterface");
        if (query == IntPtr.Zero) { why = "NVIDIA's driver is missing nvapi_QueryInterface"; return false; }
        var queryInterface = (QueryInterfaceFn)Marshal.GetDelegateForFunctionPointer(query, typeof(QueryInterfaceFn));
        T? Get<T>(uint id) where T : class {
            var pointer = queryInterface(id);
            return pointer == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(pointer, typeof(T));
        }
        var initialize = Get<InitializeFn>(IdInitialize);
        _getCaps = Get<GetGraphicsCapsFn>(IdGetGraphicsCaps);
        _createRateView = Get<CreateRateViewFn>(IdCreateRateView);
        SetRateView = Get<SetRateViewFn>(IdSetRateView);
        SetViewportsRates = Get<SetViewportsRatesFn>(IdSetViewportsRates);
        if (initialize == null || _getCaps == null || _createRateView == null || SetRateView == null || SetViewportsRates == null) {
            why = "your NVIDIA driver doesn't have variable rate shading";
            return false;
        }
        var status = initialize();
        if (status != 0) { why = $"NVAPI wouldn't start (error {status})"; return false; }
        return true;
    }

    public static bool Supported(IntPtr device) {
        var caps = default(GraphicsCaps);
        return _getCaps!(device, Version<GraphicsCaps>(2), &caps) == 0 && (caps.Bits & 2) != 0;
    }

    public static IntPtr CreateRateView(IntPtr device, IntPtr texture) {
        var desc = new RateViewDesc { Version = Version<RateViewDesc>(1), Format = D3D11.FormatR8Uint, ViewDimension = 4 };
        var status = _createRateView!(device, texture, &desc, out var view);
        return status == 0 ? view : IntPtr.Zero;
    }
}
