using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using AmplifyOcclusion;
using HarmonyLib;
using Renderite.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace EsperTweaks.Renderer.Tweaks.Foveation;

[HarmonyPatch]
static unsafe class Foveator {
    static readonly float[] TrackedZones = { 22f, 38f };
    static readonly float[] FixedZones = { 30f, 46f };
    static readonly int[] Rates = { NvApi.Rate1x1, NvApi.Rate2x1, NvApi.Rate2x2 };

    const float GazeDeadZone = 1.5f;

    const int EvEnable = 1, EvDisable = 2, EvPause = 3, EvResume = 4, EvNewShape = 5;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RenderEventFn(int eventId);
    static readonly RenderEventFn Callback = OnRenderEvent;
    static IntPtr _callbackPtr;

    static IntPtr _device, _context;
    static D3D11.UpdateSubresourceFn? _update;
    static NvApi.ViewportRates* _on;
    static NvApi.ViewportsRates _onDesc, _offDesc;

    sealed class Shape {
        public int Width, Height, TilesX, TilesY;
        public float[] Rays = Array.Empty<float>();
        public byte[] Pattern = Array.Empty<byte>();
        public GCHandle Pin;
        public bool Dirty;
    }

    static Shape? _shape;
    static Shape? _pending; 
    static Shape? _drawn; 
    static IntPtr _texture, _view;

    static bool _active;
    static bool _renderErrorLogged;
    static Camera? _camera;
    static CommandBuffer? _enableCb, _disableCb;

    static volatile bool _failed;
    static bool _patternStale = true;
    static float _lastGazeX, _lastGazeY, _lastGazeZ;
    static bool _lastTracked;

    static bool Prepare(MethodBase? original) {
        if (!Settings.Foveation) return false;
        if (original != null) return true;
        if (!NvApi.Load(out var why)) {
            Log.Info($"Foveation: off, {why}.");
            return false;
        }
        _callbackPtr = Marshal.GetFunctionPointerForDelegate(Callback);
        Log.Info("Foveation: ready to foveate.");
        return true;
    }

    [HarmonyPatch(typeof(HeadOutput), nameof(HeadOutput.GetHeadObject))]
    [HarmonyPostfix]
    static void HeadOutputMade(HeadOutput __result) {
        if (_failed || __result == null || __result.Type != HeadOutput.HeadOutputType.VR || __result.cameras.Count == 0) return;
        try {
            if (_device == IntPtr.Zero && !FindDevice()) return;
            Attach(__result.cameras[0]);
            Gaze.Start(Engine.ProcessId(RenderingManager.Instance));
        } catch (Exception e) {
            _failed = true;
            Log.Error($"Foveation: broke and turned itself off: {e}");
        }
    }

    static bool FindDevice() {
        var probe = new Texture2D(4, 4);
        probe.Apply();
        var native = probe.GetNativeTexturePtr();
        if (native != IntPtr.Zero) _device = D3D11.DeviceOf(native);
        UnityEngine.Object.Destroy(probe);
        if (_device == IntPtr.Zero) {
            Log.Error("Foveation: couldn't find the Direct3D 11 device, turning itself off.");
            _failed = true;
            return false;
        }
        if (!NvApi.Supported(_device)) {
            Log.Info("Foveation: off, this GPU can't do variable rate shading (needs an NVIDIA RTX or GTX 16xx).");
            _failed = true;
            return false;
        }
        _context = D3D11.ImmediateContext(_device);
        _update = D3D11.UpdateSubresource(_context);
        _on = (NvApi.ViewportRates*)Marshal.AllocHGlobal(sizeof(NvApi.ViewportRates) * NvApi.MaxViewports);
        for (var i = 0; i < NvApi.MaxViewports; i++) {
            _on[i] = default;
            _on[i].Enable = 1;
            for (var r = 0; r < NvApi.MaxRates; r++) _on[i].Table[r] = r < Rates.Length ? Rates[r] : NvApi.Rate1x1;
        }
        _onDesc = new NvApi.ViewportsRates { Version = NvApi.Version<NvApi.ViewportsRates>(1), NumViewports = NvApi.MaxViewports, Viewports = _on };
        _offDesc = new NvApi.ViewportsRates { Version = NvApi.Version<NvApi.ViewportsRates>(1), NumViewports = 0, Viewports = null };
        return true;
    }

    static void Attach(Camera camera) {
        _enableCb ??= Buffer("EsperTweaks foveation on", EvEnable);
        _disableCb ??= Buffer("EsperTweaks foveation off", EvDisable);
        camera.AddCommandBuffer(CameraEvent.BeforeGBuffer, _enableCb);
        camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _disableCb);
        camera.AddCommandBuffer(CameraEvent.AfterEverything, _disableCb);
        camera.AddCommandBuffer(CameraEvent.BeforeLighting, _disableCb);
        camera.AddCommandBuffer(CameraEvent.AfterLighting, _enableCb);
        _camera = camera;
        _patternStale = true;
        Log.Info($"Foveation: hooked onto the headset camera ({camera.name}).");
    }

    static CommandBuffer Buffer(string name, int eventId) {
        var cb = new CommandBuffer { name = name };
        cb.IssuePluginEvent(_callbackPtr, eventId);
        return cb;
    }

    [HarmonyPatch(typeof(AmplifyOcclusionEffect), "commandBuffer_FillComputeOcclusion")]
    [HarmonyPrefix]
    static void PauseIn(CommandBuffer cb) => cb.IssuePluginEvent(_callbackPtr, EvPause);

    [HarmonyPatch(typeof(AmplifyOcclusionEffect), "commandBuffer_FillComputeOcclusion")]
    [HarmonyPostfix]
    static void ResumeIn(CommandBuffer cb) => cb.IssuePluginEvent(_callbackPtr, EvResume);

    [HarmonyPatch(typeof(RenderingManager), "Update")]
    [HarmonyPostfix]
    static void Tick() {
        if (_failed) return;
        try {
            if (FollowEyeImage()) UpdatePattern();
        } catch (Exception e) {
            _failed = true;
            Log.Error($"Foveation: broke and turned itself off: {e}");
        }
    }

    static bool FollowEyeImage() {
        var camera = _camera;
        if (camera == null || !camera.isActiveAndEnabled || !camera.stereoEnabled || !XRSettings.enabled) return false;
        var size = XRSettings.eyeTextureDesc;
        if (size.width <= 0 || size.height <= 0) return false;
        var shape = _shape;
        if (shape == null || shape.Width != size.width || shape.Height != size.height) NewShape(camera, size.width, size.height);
        return true;
    }

    static void NewShape(Camera camera, int width, int height) {
        var shape = new Shape {
            Width = width,
            Height = height,
            TilesX = (width + NvApi.TileSize - 1) / NvApi.TileSize,
            TilesY = (height + NvApi.TileSize - 1) / NvApi.TileSize,
        };
        ComputeRays(camera, shape);
        shape.Pattern = new byte[shape.TilesX * shape.TilesY];
        shape.Pin = GCHandle.Alloc(shape.Pattern, GCHandleType.Pinned);
        _shape = shape;
        _patternStale = true;
        var skipped = Interlocked.Exchange(ref _pending, shape);
        if (skipped != null) skipped.Pin.Free();
        GL.IssuePluginEvent(_callbackPtr, EvNewShape);
    }

    static void ComputeRays(Camera camera, Shape shape) {
        var left = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
        var right = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right);
        var rays = shape.Rays = new float[shape.TilesX * shape.TilesY * 3];
        var half = shape.Width * 0.5f;
        for (var y = 0; y < shape.TilesY; y++) {
            var ndcY = -1f + 2f * (y * NvApi.TileSize + NvApi.TileSize * 0.5f) / shape.Height;
            for (var x = 0; x < shape.TilesX; x++) {
                var px = x * NvApi.TileSize + NvApi.TileSize * 0.5f;
                var isRight = px >= half;
                var m = isRight ? right : left;
                var ndcX = -1f + 2f * (isRight ? px - half : px) / half;
                var dx = (ndcX + m.m02) / m.m00;
                var dy = (ndcY + m.m12) / m.m11;
                var len = Mathf.Sqrt(dx * dx + dy * dy + 1f);
                var i = (y * shape.TilesX + x) * 3;
                rays[i] = dx / len; rays[i + 1] = dy / len; rays[i + 2] = 1f / len;
            }
        }
    }

    static void UpdatePattern() {
        var tracked = Gaze.TryGet(out var gx, out var gy, out var gz);
        if (!tracked) { gx = 0; gy = 0; gz = 1; }
        if (!_patternStale && tracked == _lastTracked &&
            gx * _lastGazeX + gy * _lastGazeY + gz * _lastGazeZ > Mathf.Cos(GazeDeadZone * Mathf.Deg2Rad)) return;
        _patternStale = false;
        _lastTracked = tracked;
        _lastGazeX = gx; _lastGazeY = gy; _lastGazeZ = gz;
        var zones = tracked ? TrackedZones : FixedZones;
        float c0 = Mathf.Cos(zones[0] * Mathf.Deg2Rad), c1 = Mathf.Cos(zones[1] * Mathf.Deg2Rad);
        var shape = _shape!;
        var rays = shape.Rays;
        var pattern = shape.Pattern;
        lock (shape) {
            for (var i = 0; i < pattern.Length; i++) {
                var j = i * 3;
                var d = rays[j] * gx + rays[j + 1] * gy + rays[j + 2] * gz;
                pattern[i] = (byte)(d >= c0 ? 0 : d >= c1 ? 1 : 2);
            }
            shape.Dirty = true;
        }
    }

    static void OnRenderEvent(int eventId) {
        try {
            switch (eventId) {
                case EvEnable: _active = true; On(); break;
                case EvDisable: if (_active) { _active = false; Off(); } break;
                case EvPause: if (_active) Off(); break;
                case EvResume: if (_active) On(); break;
                case EvNewShape: SwapShape(); break;
            }
        } catch (Exception e) {
            _active = false;
            if (_renderErrorLogged) return;
            _renderErrorLogged = true;
            Log.Error($"Foveation: the render thread part threw ({e.Message}). It's off until the next pass (won't mention it again)");
        }
    }

    static void SwapShape() {
        var next = Interlocked.Exchange(ref _pending, null);
        if (next == null) return;
        Off();
        D3D11.Release(_view);
        D3D11.Release(_texture);
        _view = _texture = IntPtr.Zero;
        if (_drawn != null) _drawn.Pin.Free();
        _drawn = next;
        if (_failed) return;

        var desc = new D3D11.Texture2DDesc {
            Width = (uint)next.TilesX, Height = (uint)next.TilesY, MipLevels = 1, ArraySize = 1, Format = D3D11.FormatR8Uint,
            SampleCount = 1, Usage = 0 /* DEFAULT */, BindFlags = 8 /* SHADER_RESOURCE */,
        };
        lock (next) {
            _texture = D3D11.CreateTexture(_device, desc, next.Pin.AddrOfPinnedObject(), (uint)next.TilesX);
            next.Dirty = false;
        }
        if (_texture == IntPtr.Zero) { Log.Error("Foveation: couldn't make its pattern texture, turning itself off."); _failed = true; return; }
        _view = NvApi.CreateRateView(_device, _texture);
        if (_view == IntPtr.Zero) { Log.Error("Foveation: couldn't make its shading rate view, turning itself off."); _failed = true; return; }
        Log.Info($"Foveation: on for a {next.Width}x{next.Height} eye image.");
    }

    static void On() {
        var shape = _drawn;
        if (_view == IntPtr.Zero || shape == null) return;
        lock (shape) {
            if (shape.Dirty) {
                shape.Dirty = false;
                _update!(_context, _texture, 0, IntPtr.Zero, shape.Pin.AddrOfPinnedObject(), (uint)shape.TilesX, 0);
            }
        }
        NvApi.SetRateView!(_context, _view);
        var desc = _onDesc;
        NvApi.SetViewportsRates!(_context, &desc);
    }

    static void Off() {
        var desc = _offDesc;
        NvApi.SetViewportsRates!(_context, &desc);
        NvApi.SetRateView!(_context, IntPtr.Zero);
    }
}
