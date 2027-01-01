using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cloudtoid.Interprocess;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

// I heard you like static fields
static class Internals {
    internal static readonly List<string> Missing = new();

    internal static readonly AccessTools.FieldRef<RenderSystem, RenderiteMessagingHost> Host = Ref<RenderSystem, RenderiteMessagingHost>("_messagingHost");
    internal static readonly AccessTools.FieldRef<RenderSystem, ManualResetEvent> FrameStartEvent = Ref<RenderSystem, ManualResetEvent>("_frameStartEvent");
    internal static readonly AccessTools.FieldRef<RenderSystem, FrameStartData> FrameStart = Ref<RenderSystem, FrameStartData>("_frameStartData");
    internal static readonly AccessTools.FieldRef<RenderSystem, TaskCompletionSource<HeadOutputDevice>> HeadOutput = Ref<RenderSystem, TaskCompletionSource<HeadOutputDevice>>("_actualHeadOutputDevice");
    internal static readonly AccessTools.FieldRef<RenderSystem, SharedMemoryManager> SharedMemory = Ref<RenderSystem, SharedMemoryManager>("_sharedMemory");
    internal static readonly AccessTools.FieldRef<RenderSystem, Dictionary<int, TaskCompletionSource<bool>>> WindowIconRequests = Ref<RenderSystem, Dictionary<int, TaskCompletionSource<bool>>>("_setWindowRequests");
    internal static readonly AccessTools.FieldRef<RenderSystem, ulong> SubmittedTaskbarTotal = Ref<RenderSystem, ulong>("_submittedTaskbarTotal");
    internal static readonly AccessTools.FieldRef<RenderSystem, bool> InitDone = Ref<RenderSystem, bool>("_initDone");

    internal static readonly Action<RenderSystem, RendererState> SetState = Setter<Action<RenderSystem, RendererState>>(typeof(RenderSystem), nameof(RenderSystem.State));
    internal static readonly Action<RenderSystem, Process> SetProcess = Setter<Action<RenderSystem, Process>>(typeof(RenderSystem), nameof(RenderSystem.RendererProcess));
    internal static readonly MethodInfo HandleCommandMethod = Find(typeof(RenderSystem), "HandleCommand")!;
    internal static readonly MethodInfo HandleFailureMethod = Find(typeof(RenderSystem), "HandleFailure")!;
    static readonly Action<RenderSystem, RendererCommand, int> HandleCommand = Call<Action<RenderSystem, RendererCommand, int>>(HandleCommandMethod);
    internal static readonly Action<RenderSystem, AssetCommand> SendAssetUpdate = Call<Action<RenderSystem, AssetCommand>>(Find(typeof(RenderSystem), "SendAssetUpdate"));
    internal static readonly Action<RenderSystem, PostProcessingSettings> SendPostProcessing = Call<Action<RenderSystem, PostProcessingSettings>>(Find(typeof(RenderSystem), "OnPostProcessingChanged"));
    internal static readonly Action<RenderSystem, RenderingQualitySettings> SendQuality = Call<Action<RenderSystem, RenderingQualitySettings>>(Find(typeof(RenderSystem), "OnRenderingQuailtySettingsChanged"));
    internal static readonly Action<RenderSystem, ResolutionSettings> SendResolution = Call<Action<RenderSystem, ResolutionSettings>>(Find(typeof(RenderSystem), "OnResolutionSettingsChanged"));
    internal static readonly Action<RenderSystem, DesktopRenderSettings> SendDesktopRender = Call<Action<RenderSystem, DesktopRenderSettings>>(Find(typeof(RenderSystem), "OnDesktopRenderSettingsChanged"));
    internal static readonly Action<RenderSystem, GaussianSplatQualitySettings> SendSplatQuality = Call<Action<RenderSystem, GaussianSplatQualitySettings>>(Find(typeof(RenderSystem), "OnGaussianSplatQualityChanged"));
    internal static readonly Action<RenderSystem, RendererDecouplingSettings> SendDecoupling = Call<Action<RenderSystem, RendererDecouplingSettings>>(Find(typeof(RenderSystem), "OnDecouplingSettingsChanged"));
    internal static readonly MethodInfo? Watchdog = Find(typeof(RenderSystem), "RendererWatchdog");

    internal static readonly AccessTools.FieldRef<RenderiteMessagingHost, MessagingManager> Primary = Ref<RenderiteMessagingHost, MessagingManager>("_primary");
    internal static readonly AccessTools.FieldRef<RenderiteMessagingHost, MessagingManager> Background = Ref<RenderiteMessagingHost, MessagingManager>("_background");
    internal static readonly AccessTools.FieldRef<MessagingManager, IPublisher> Publisher = Ref<MessagingManager, IPublisher>("_publisher");

    static readonly EngineField AssetsById = new(typeof(RenderAssetManager<>), "_assetsById");
    static readonly EngineField AssetsLock = new(typeof(RenderAssetManager<>), "_lock");
    static readonly EngineField RenderablesById = new(typeof(GlobalRenderableManager<>), "_renderablesById");
    static readonly EngineField RenderablesLock = new(typeof(GlobalRenderableManager<>), "_lock");
    static readonly EngineField RunningUpdate = new(typeof(Asset<>), "runningUpdate");
    static readonly EngineMethod ForceUpdate = new(typeof(Asset<>), "ForceAssetUpdate");
    static readonly EngineField DataLoaded = new(typeof(Texture<,,,,>), "_dataLoaded");
    static readonly EngineField Texture2DFlags = new(typeof(Texture2D), "_fireOnIntegratedResultTypeFlags");
    static readonly EngineField Texture3DFlags = new(typeof(Texture3D), "_fireOnIntegratedResultTypeFlags");
    static readonly EngineField CubemapFlags = new(typeof(Cubemap), "_fireOnIntegratedResultTypeFlags");
    static readonly EngineField MeshCallback = new(typeof(Mesh), "onAssetUpdated");
    static readonly EngineField ShaderCallback = new(typeof(Shader), "onAssetUpdated");
    static readonly EngineField SplatCallback = new(typeof(GaussianSplat), "_onUpdated");
    static readonly EngineField RenderTextureCallback = new(typeof(RenderTexture), "_onUpdated");
    static readonly EngineField VideoReady = new(typeof(VideoTexture), "_onReady");
    internal static readonly EngineField VideoTrackIndex = new(typeof(VideoTexture), "_lastTrackIndex");
    static readonly EngineField BuffersConsumed = new(typeof(RenderBufferBase<,>), "onBuffersConsumed");
    static readonly EngineField LightsSubmitted = new(typeof(LocalLightsBufferRenderer), "_onSubmitted");
    internal static readonly Action<Mesh> FreeMeshBuffer = Call<Action<Mesh>>(Find(typeof(Mesh), "FreeMeshBuffer"));

    internal static readonly EngineField MaterialUpdates = new(typeof(RenderMaterialManager), "runningUpdates");
    internal static readonly EngineField PropertyRequests = new(typeof(RenderMaterialManager), "propertyInitByRequestId");
    internal static readonly EngineField PropertyRequestNames = new(typeof(MaterialPropertyInitHandler), "properties");
    internal static readonly EngineField ReadbacksLock = new(typeof(TextureReadbackManager), "_lock");
    internal static readonly EngineField ReadbacksQueued = new(typeof(TextureReadbackManager), "_readbackTasks");
    internal static readonly EngineField ReadbacksSent = new(typeof(TextureReadbackManager), "_pendingTasks");
    internal static readonly EngineField ProbeRenders = new(typeof(ReflectionProbeRenderTaskManager), "_tasks");
    internal static readonly EngineField AmbientProbeTasks = new(typeof(ReflectionProbeSH2Manager), "_scheduledTasks");

    internal static readonly AccessTools.FieldRef<InputInterface, InputState> InputToProcess = Ref<InputInterface, InputState>("_stateToProcess");
    internal static readonly Action<InputInterface, InputState> ScheduleInput = Call<Action<InputInterface, InputState>>(Find(typeof(InputInterface), "ScheduleInputStateProcessing"));

    internal static readonly AccessTools.FieldRef<RenderManager, RenderSpaceUpdate> StagedUpdate = Ref<RenderManager, RenderSpaceUpdate>("_stagedRenderSpaceUpdate");
    internal static readonly AccessTools.FieldRef<RenderTransformManager, List<Slot>> RenderableSlots = Ref<RenderTransformManager, List<Slot>>("_renderableSlots");
    internal static readonly AccessTools.FieldRef<RenderTransformManager, List<Slot>> SlotsToAddOrRemove = Ref<RenderTransformManager, List<Slot>>("_renderableSlotsToAddOrRemove");
    internal static readonly Action<RenderTransformManager, int> SetTransformAdditions = Setter<Action<RenderTransformManager, int>>(typeof(RenderTransformManager), nameof(RenderTransformManager.EstimatedAdditionCount));
    internal static readonly Action<Slot, int> SetRenderTransformIndex = Setter<Action<Slot, int>>(typeof(Slot), "RenderTransformIndex");
    internal static readonly Action<RenderableComponent, int> SetRenderableIndex = Setter<Action<RenderableComponent, int>>(typeof(RenderableComponent), nameof(RenderableComponent.RenderableIndex));
    internal static readonly Action<ReflectionProbe> MarkChangesRender = Call<Action<ReflectionProbe>>(Find(typeof(ReflectionProbe), "MarkChangesRender"));
    internal static readonly EngineField Renderables = new(typeof(RenderableComponentManager<,>), "renderables");
    internal static readonly EngineMethod RenderableCleared = new(typeof(RenderableComponentManager<,>), "RenderableCleared");
    internal static readonly EngineMethod RenderableAddedOrRemoved = new(typeof(RenderableComponentManager<,>), "RenderableAddedOrRemoved");
    internal static readonly Action<MaterialProperty, int?> SetPropertyIndex = Setter<Action<MaterialProperty, int?>>(typeof(MaterialProperty), nameof(MaterialProperty.Index));

    static Internals() {
        Need(typeof(MaterialProviderBase<>), "AssetCreated");
        Need(typeof(MaterialProviderBase<>), "UpdateAsset");
        Need(typeof(ProceduralAssetProvider<>), "updateRunning");
        Need(typeof(ProceduralAssetProvider<>), "AssetIntegrated");
        if (Missing.Count > 0)
            EsperTweaks.LogError($"Recovery: off, the game doesn't have these anymore (probably an update): {string.Join(", ", Missing)}. The game will just close when the renderer dies, like normal.");
    }

    internal static void LookUp() { }

    internal static List<A> Live<A>(RenderAssetManager<A> manager) where A : class, IRendererAsset {
        var byId = (Dictionary<int, A>)AssetsById.Get(manager)!;
        lock (AssetsLock.Get(manager)!) return byId.Values.ToList();
    }

    internal static List<R> Live<R>(GlobalRenderableManager<R> manager) where R : RenderableComponent, IGloballyMappedRenderableComponent {
        var byId = (Dictionary<int, R>)RenderablesById.Get(manager)!;
        lock (RenderablesLock.Get(manager)!) return byId.Values.ToList();
    }

    internal static bool UploadPending(object thing) => thing switch {
        Texture2D or Texture3D or Cubemap => TextureResultFlags((Asset)thing) != 0,
        Mesh => MeshCallback.Get(thing) != null,
        Shader => ShaderCallback.Get(thing) != null,
        GaussianSplat => SplatCallback.Get(thing) != null,
        RenderTexture => RenderTextureCallback.Get(thing) != null,
        PointRenderBuffer or TrailsRenderBuffer => BuffersConsumed.Get(thing) != null,
        LocalLightsBufferRenderer => LightsSubmitted.Get(thing) != null,
        _ => false,
    };

    internal static int TextureResultFlags(Asset texture) => (int)(texture switch {
        Texture2D => Texture2DFlags.Get(texture),
        Texture3D => Texture3DFlags.Get(texture),
        _ => CubemapFlags.Get(texture),
    })!;

    internal static bool VideoOpening(VideoTexture video) => VideoReady.Get(video) != null && !video.IsLoaded;

    internal static void ForceAssetUpdate(Asset asset) => ForceUpdate.Invoke(asset);
    internal static bool IsLoading(Asset asset) => RunningUpdate.Get(asset) is true;
    internal static void ForgetTextureData(Asset texture) => DataLoaded.Set(texture, false);

    internal static void Answer(RenderSystem rs, IEnumerable<RendererCommand> replies) {
        var list = replies.ToList();
        if (list.Count == 0) return;
        Task.Run(() => {
            foreach (var reply in list) HandleCommand(rs, reply, 0);
        });
    }

    internal static void Answer(RenderSystem rs, RendererCommand reply) => Answer(rs, new[] { reply });

    internal static void TryKill(Process? process) {
        try { if (process != null && !process.HasExited) process.Kill(); } catch { }
    }

    internal static string ExitDescription(Process process) {
        try { return $"exit code {process.ExitCode}"; } catch { return "no exit code"; }
    }

    internal sealed class EngineField {
        readonly FieldInfo? _field;
        readonly ConcurrentDictionary<Type, FieldInfo> _closed = new();

        internal EngineField(Type owner, string name) => _field = Found(AccessTools.Field(owner, name), owner, name);

        FieldInfo On(object target) => _field!.DeclaringType!.ContainsGenericParameters
            ? _closed.GetOrAdd(target.GetType(), t => AccessTools.Field(t, _field.Name))
            : _field;

        internal object? Get(object target) => On(target).GetValue(target);
        internal void Set(object target, object? value) => On(target).SetValue(target, value);
    }

    internal sealed class EngineMethod {
        readonly MethodInfo? _method;
        readonly ConcurrentDictionary<Type, MethodInfo> _closed = new();

        internal EngineMethod(Type owner, string name) => _method = Find(owner, name);

        internal object? Invoke(object target, params object?[] args) {
            var method = _method!.DeclaringType!.ContainsGenericParameters
                ? _closed.GetOrAdd(target.GetType(), t => AccessTools.Method(t, _method.Name))
                : _method;
            return method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    static T? Found<T>(T? member, Type owner, string name) where T : MemberInfo {
        if (member == null) Missing.Add($"{owner.Name}.{name}");
        return member;
    }

    static MethodInfo? Find(Type owner, string name) {
        MethodInfo? method;
        try { method = AccessTools.Method(owner, name); } catch (AmbiguousMatchException) { method = null; }
        return Found(method, owner, name);
    }

    static void Need(Type owner, string name) {
        for (var t = owner; t != null; t = t.BaseType)
            if (t.GetMember(name, AccessTools.allDeclared).Length > 0) return;
        Missing.Add($"{owner.Name}.{name}");
    }

    static AccessTools.FieldRef<T, F> Ref<T, F>(string name) =>
        Found(AccessTools.Field(typeof(T), name), typeof(T), name) is { } field ? Bind(field, () => AccessTools.FieldRefAccess<T, F>(field)) : null!;

    static D Call<D>(MethodInfo? method) where D : Delegate => method != null ? Bind(method, () => AccessTools.MethodDelegate<D>(method)) : null!;

    static D Bind<D>(MemberInfo member, Func<D> bind) where D : Delegate {
        try { return bind(); } catch (Exception) {
            Missing.Add($"{member.DeclaringType?.Name}.{member.Name} (changed type)");
            return null!;
        }
    }

    static D Setter<D>(Type owner, string property) where D : Delegate =>
        Call<D>(Found(AccessTools.PropertySetter(owner, property), owner, property + " setter"));
}
