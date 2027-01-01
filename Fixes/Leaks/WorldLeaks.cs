using EsperTweaks.Core.Patching;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Leaks;

static class WorldLeaks {
    // MediaCaptureManager listens to photo AND video capture settings but only stops listening to the photo ones when destroyed
    [HarmonyPatch(typeof(MediaCaptureManager), "OnDispose")]
    static class VideoSettingsListener {
        static readonly AccessTools.FieldRef<MediaCaptureManager, bool> Registered =
            AccessTools.FieldRefAccess<MediaCaptureManager, bool>("settingsRegistered");
        static readonly MethodInfo Handler = AccessTools.Method(typeof(MediaCaptureManager), "OnVideoSettingsChanged");

        static void Postfix(MediaCaptureManager __instance) {
            if (Registered(__instance))
                FrooxEngine.Settings.UnregisterValueChanges(AccessTools.MethodDelegate<SettingUpdateHandler<VideoCaptureSettings>>(Handler, __instance));
        }
    }

    // Every User subscribes to BanManager.OnBlockingChanged AND OnAllBlockingChanged but only unsubs from BanManager.OnBlockingChanged
    [HarmonyPatch(typeof(User), "OnDispose")]
    static class BlockingEvent {
        static readonly MethodInfo Handler = AccessTools.Method(typeof(User), "OnAllBlockingChanged");

        static void Postfix(User __instance) =>
            BanManager.OnAllBlockingChanged -= AccessTools.MethodDelegate<Action>(Handler, __instance);
    }

    [HarmonyPatch(typeof(MaterialUpdateData), nameof(MaterialUpdateData.Completed))]
    static class MaterialBuffers {
        static readonly AccessTools.FieldRef<MaterialUpdateData, World> WorldOf =
            AccessTools.FieldRefAccess<MaterialUpdateData, World>("_world");
        static readonly AccessTools.FieldRef<MaterialUpdateData, SharedMemoryBlockLease<uint>?> Changed =
            AccessTools.FieldRefAccess<MaterialUpdateData, SharedMemoryBlockLease<uint>?>("_instanceChangedBuffer");
        static readonly AccessTools.FieldRef<MaterialUpdateData, List<SharedMemoryBlockLease>?> Blocks =
            AccessTools.FieldRefAccess<MaterialUpdateData, List<SharedMemoryBlockLease>?>("_memoryBlocks");
        static readonly AccessTools.FieldRef<MaterialUpdateData, List<MaterialProvider>?> Materials =
            AccessTools.FieldRefAccess<MaterialUpdateData, List<MaterialProvider>?>("_updatingMaterials");
        static readonly Action<MaterialUpdateData> RunCompleted =
            AccessTools.MethodDelegate<Action<MaterialUpdateData>>(AccessTools.Method(typeof(MaterialUpdateData), "RunCompleted"));

        static bool Prefix(MaterialUpdateData __instance) {
            var world = WorldOf(__instance);
            world.RunSynchronously(() => {
                if (world.IsDisposed) GiveBack(__instance);
                else RunCompleted(__instance);
            }, evenIfDisposed: true);
            return false;
        }

        static void GiveBack(MaterialUpdateData data) {
            Changed(data)?.Dispose();
            Changed(data) = null;
            var blocks = Blocks(data);
            if (blocks != null) {
                for (var i = blocks.Count - 1; i >= 0; i--) blocks[i].Dispose();
                Pool.Return(ref Blocks(data)!);
            }
            if (Materials(data) != null) Pool.Return(ref Materials(data)!);
        }
    }

    static class GeneratedAssets {
        [HarmonyPatch]
        static class AfterBackgroundUpdate {
            static MethodBase TargetMethod() => SharedCode.Method(ProceduralProviders.Open, "FinishAssetUpdate");

            static void Postfix(object __instance) {
                if (__instance is IAssetProvider provider && provider.GenericAsset != null && (bool)ProceduralProviders.Of(provider.GetType()).SafeDisposed.GetValue(provider)!)
                    Unload(provider);
            }
        }

        [HarmonyPatch]
        static class AfterUpload {
            static MethodBase TargetMethod() => SharedCode.Method(ProceduralProviders.Open, "AssetIntegrated");

            static void Postfix(object __instance) {
                ProceduralProviders.UpdateFinished(__instance);
                if (__instance is IAssetProvider provider && __instance is Worker { IsDisposed: true } && provider.GenericAsset != null)
                    Unload(provider);
            }
        }

        static void Unload(IAssetProvider provider) => Engine.Current.GlobalCoroutineManager.RunInUpdates(0, () => {
            if (provider.GenericAsset == null) return;
            var members = ProceduralProviders.Of(provider.GetType());
            members.Running.SetValue(provider, false);
            members.Free.Invoke(provider, null);
        });
    }
}

static class ProceduralProviders {
    internal static readonly Type Open = typeof(ProceduralAssetProvider<>);

    internal readonly record struct Members(FieldInfo Running, FieldInfo SafeDisposed, MethodInfo Free, MethodInfo Integrated);

    static readonly ConcurrentDictionary<Type, Members> Cache = new();

    internal static Members Of(Type type) => Cache.GetOrAdd(type, t => new(
        AccessTools.Field(t, "updateRunning"),
        AccessTools.Field(t, "safeDisposeFinished"),
        AccessTools.Method(t, "FreeAsset"),
        AccessTools.Method(t, "AssetIntegrated")));

    static readonly ConcurrentDictionary<object, TaskCompletionSource> Waiting = new(ReferenceEqualityComparer.Instance);

    internal static Task NextUpdateFinished(object provider) =>
        Waiting.GetOrAdd(provider, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    internal static void StopWaiting(object provider) => Waiting.TryRemove(provider, out _);

    internal static void UpdateFinished(object provider) {
        if (!Waiting.IsEmpty && Waiting.TryRemove(provider, out var waiter)) waiter.TrySetResult();
    }
}
