using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using EsperTweaks.Shared;
using FrooxEngine;

namespace EsperTweaks.Tweaks.Foveation;

static class GazeSender {
    static int _generation;
    static bool _running;

    internal static void Apply() {
        var want = EsperTweaks.On(EsperTweaks.Foveation) && EsperTweaks.On(EsperTweaks.FoveationEyeTracking);
        lock (typeof(GazeSender)) {
            if (want == _running) return;
            _running = want;
            var generation = ++_generation;
            if (want) new Thread(() => Loop(generation)) { IsBackground = true, Name = "EsperTweaks gaze" }.Start();
        }
    }

    static void Loop(int generation) {
        var target = new IPEndPoint(IPAddress.Loopback, RendererLink.GazePort(Environment.ProcessId));
        var packet = new byte[24];
        using var client = new UdpClient();
        while (Volatile.Read(ref _generation) == generation) {
            try {
                if (Pick() is { } eyes) {
                    var left = eyes.LeftEye.Direction;
                    var right = eyes.RightEye.Direction;
                    if (Length(left) < 0.5f || Length(right) < 0.5f) left = right = eyes.CombinedEye.Direction;
                    if (Length(left) > 0.5f) {
                        Write(packet, 0, left.x); Write(packet, 4, left.y); Write(packet, 8, left.z);
                        Write(packet, 12, right.x); Write(packet, 16, right.y); Write(packet, 20, right.z);
                        client.Send(packet, packet.Length, target);
                    }
                }
            } catch { /* ignored */ }
            Thread.Sleep(8);
        }
    }

    static string? _lastName;
    static Eyes? Pick() {
        var input = Engine.Current?.InputInterface;
        if (input == null) return null;
        var tracking = input.GetDevices<Eyes>(e => e.IsEyeTrackingActive && e.IsTracking);
        var eyes = tracking.FirstOrDefault(e => e.Name != null && e.Name.Contains("Steam Link", StringComparison.OrdinalIgnoreCase));
        if (eyes == null) {
            var active = input.ActiveEyes;
            eyes = active != null && active.IsEyeTrackingActive && active.IsTracking ? active : tracking.FirstOrDefault();
        }
        if (eyes != null && eyes.Name != _lastName) {
            _lastName = eyes.Name;
            EsperTweaks.Log($"Foveation: following your eyes with \"{eyes.Name}\".");
        }
        return eyes;
    }

    static float Length(Elements.Core.float3 v) => MathF.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);

    static void Write(byte[] buffer, int offset, float value) => BitConverter.TryWriteBytes(buffer.AsSpan(offset, 4), value);
}
