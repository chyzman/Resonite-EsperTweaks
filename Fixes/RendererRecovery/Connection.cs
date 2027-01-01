using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class Connection {
    static HeadOutputDevice? _outputDevice;

    internal static RenderiteMessagingHost Replace(RenderSystem rs) {
        _outputDevice ??= Internals.HeadOutput(rs).Task.Result;

        Messaging.Retire(Internals.Host(rs));
        Internals.SetState(rs, RendererState.StartingUp);
        Internals.HeadOutput(rs) = new TaskCompletionSource<HeadOutputDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldEvent = Internals.FrameStartEvent(rs);
        Internals.FrameStartEvent(rs) = new ManualResetEvent(false);
        Internals.FrameStart(rs) = null!;
        oldEvent.Set();
        FormatGuard.Reset();

        var handleCommand = (RenderCommandHandler)Delegate.CreateDelegate(typeof(RenderCommandHandler), rs, Internals.HandleCommandMethod);
        var handleFailure = (Action<Exception>)Delegate.CreateDelegate(typeof(Action<Exception>), rs, Internals.HandleFailureMethod);
        var host = new RenderiteMessagingHost(handleCommand, handleFailure);
        Internals.Host(rs) = host;
        return host;
    }

    internal static RendererInitData InitData(RenderSystem rs) => new() {
        sharedMemoryPrefix = Internals.SharedMemory(rs).InstancePrefix,
        uniqueSessionId = rs.Engine.UniqueSessionID,
        mainProcessId = Environment.ProcessId,
        debugFramePacing = rs.DebugFramePacing,
        outputDevice = _outputDevice!.Value,
        windowTitle = rs.Engine.PlatformProfile.Name,
    };

    internal static async Task<Process> StartRenderer(RenderSystem rs, RenderiteMessagingHost host, CancellationToken ct) {
        var args = $"-QueueName {host.QueueName} -QueueCapacity {host.QueueCapacity}";
        var launcher = rs.Engine.BootstrapperManager;
        if (launcher != null) {
            var start = launcher.StartRenderer(rs.RendererPath, args);
            var finished = await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(20), ct));
            if (finished == start && start.IsCompletedSuccessfully && start.Result != null) return start.Result;
            ct.ThrowIfCancellationRequested();
            EsperTweaks.LogWarning(start.IsFaulted
                ? $"Recovery: the launcher couldn't start the renderer ({start.Exception?.GetBaseException().Message}), starting it myself."
                : "Recovery: the launcher sat on the renderer start for 20s, starting it myself.");
            _ = start.ContinueWith(t => { if (t.IsCompletedSuccessfully) Internals.TryKill(t.Result); }, TaskScheduler.Default);
        }
        var process = Process.Start(new ProcessStartInfo(rs.RendererPath, args) {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(rs.RendererPath) ?? "Renderer",
        }) ?? throw new InvalidOperationException("the renderer process didn't start");
        launcher?.KillProcessOnExit(process);
        return process;
    }

    internal static async Task WaitForStartup(RenderSystem rs, Process process, CancellationToken ct) {
        var started = Internals.HeadOutput(rs).Task;
        var exited = process.WaitForExitAsync(ct);
        var finished = await Task.WhenAny(started, exited, Task.Delay(TimeSpan.FromSeconds(90), ct));
        ct.ThrowIfCancellationRequested();
        if (finished == exited) throw new InvalidOperationException($"the new renderer died while starting ({Internals.ExitDescription(process)})");
        if (finished != started) throw new TimeoutException("the new renderer didn't finish starting within 90s");
    }

    internal static void ResendSettings(RenderSystem rs) {
        Resend(rs, Internals.SendPostProcessing);
        Resend(rs, Internals.SendQuality);
        Resend(rs, Internals.SendResolution);
        Resend(rs, Internals.SendDesktopRender);
        Resend(rs, Internals.SendSplatQuality);
        Resend(rs, Internals.SendDecoupling);
        Internals.SubmittedTaskbarTotal(rs) = ulong.MaxValue;
    }

    static void Resend<T>(RenderSystem rs, Action<RenderSystem, T> send) where T : SettingComponent<T>, new() {
        try {
            if (FrooxEngine.Settings.GetActiveSetting<T>() is { } setting) send(rs, setting);
        } catch (Exception e) {
            EsperTweaks.LogWarning($"Recovery: couldn't send {typeof(T).Name} to the new renderer: {e.GetBaseException().Message}");
        }
    }
}
