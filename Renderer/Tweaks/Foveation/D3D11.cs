using System;
using System.Runtime.InteropServices;

namespace EsperTweaks.Renderer.Tweaks.Foveation;

static unsafe class D3D11 {
    public const uint FormatR8Uint = 62;

    [StructLayout(LayoutKind.Sequential)]
    public struct Texture2DDesc {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SubresourceData { public IntPtr SysMem; public uint SysMemPitch, SysMemSlicePitch; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetDeviceFn(IntPtr self, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetContextFn(IntPtr self, out IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTexture2DFn(IntPtr self, Texture2DDesc* desc, SubresourceData* data, out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void UpdateSubresourceFn(IntPtr self, IntPtr resource, uint subresource, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);

    static T Slot<T>(IntPtr self, int index) where T : class =>
        (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size), typeof(T));

    public static void Release(IntPtr self) { if (self != IntPtr.Zero) Slot<ReleaseFn>(self, 2)(self); }

    public static IntPtr DeviceOf(IntPtr child) { Slot<GetDeviceFn>(child, 3)(child, out var device); return device; }

    public static IntPtr ImmediateContext(IntPtr device) { Slot<GetContextFn>(device, 40)(device, out var context); return context; }

    public static IntPtr CreateTexture(IntPtr device, Texture2DDesc desc, IntPtr pixels, uint pitch) {
        var data = new SubresourceData { SysMem = pixels, SysMemPitch = pitch };
        return Slot<CreateTexture2DFn>(device, 5)(device, &desc, &data, out var texture) == 0 ? texture : IntPtr.Zero;
    }

    public static UpdateSubresourceFn UpdateSubresource(IntPtr context) => Slot<UpdateSubresourceFn>(context, 48);
}
