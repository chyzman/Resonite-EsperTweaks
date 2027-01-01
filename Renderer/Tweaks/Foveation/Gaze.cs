using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using EsperTweaks.Shared;
using UnityEngine;

namespace EsperTweaks.Renderer.Tweaks.Foveation;

// more like gays
static class Gaze {
    static Thread? _thread;
    static readonly object Lock = new object();
    static float _x, _y, _z;
    static long _at;
    static bool _logged;

    internal static void Start(int enginePid) {
        if (_thread != null) return;
        _thread = new Thread(() => Receive(RendererLink.GazePort(enginePid))) { IsBackground = true, Name = "EsperTweaks gaze" };
        _thread.Start();
    }

    static void Receive(int port) {
        try {
            using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            var from = new IPEndPoint(IPAddress.Any, 0);
            while (true) {
                var data = client.Receive(ref from);
                if (data.Length < 24) continue;
                float lx = BitConverter.ToSingle(data, 0), ly = BitConverter.ToSingle(data, 4), lz = BitConverter.ToSingle(data, 8);
                float rx = BitConverter.ToSingle(data, 12), ry = BitConverter.ToSingle(data, 16), rz = BitConverter.ToSingle(data, 20);
                float x = lx + rx, y = ly + ry, z = lz + rz;
                var len = Mathf.Sqrt(x * x + y * y + z * z);
                if (len < 0.5f || z <= 0) continue;
                lock (Lock) {
                    _x = x / len; _y = y / len; _z = z / len;
                    _at = Stopwatch.GetTimestamp();
                }
                if (!_logged) { _logged = true; Log.Info("Foveation: tracking eyes."); }
            }
        } catch (Exception e) {
            Log.Warning($"Foveation: can't listen for eye tracking ({e.Message})");
        }
    }

    internal static bool TryGet(out float x, out float y, out float z) {
        lock (Lock) {
            x = _x; y = _y; z = _z;
            return _at != 0 && Stopwatch.GetTimestamp() - _at < Stopwatch.Frequency / 4;
        }
    }
}
