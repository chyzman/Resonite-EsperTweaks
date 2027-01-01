using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using SkyFrost.Base;

namespace EsperTweaks.Fixes.Worlds;

static class AssetTransfers {
    static readonly bool JustLetItGoLoaded = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "JustLetItGo");

    static readonly AccessTools.FieldRef<EngineGatherJob, TaskCompletionSource<dummy>> Completion =
        AccessTools.FieldRefAccess<EngineGatherJob, TaskCompletionSource<dummy>>("_sessionGatherCompletionSource");
    static readonly AccessTools.FieldRef<EngineGatherJob, World> RegisteredWorld =
        AccessTools.FieldRefAccess<EngineGatherJob, World>("_registeredWorld");
    static readonly MethodInfo OnWorldDestroyed = AccessTools.Method(typeof(EngineGatherJob), "OnWorldDestroyed");
    static readonly MethodInfo Fail = AccessTools.Method(typeof(GatherJob), "Fail");
    static readonly MethodInfo FinishGathering = AccessTools.Method(typeof(GatherJob), "FinishGathering");

    static readonly AccessTools.FieldRef<SessionAssetTransferer, Dictionary<Uri, SessionGatherCallbacks>> Requests =
        AccessTools.FieldRefAccess<SessionAssetTransferer, Dictionary<Uri, SessionGatherCallbacks>>("assetRequests");
    static readonly FieldInfo ReceiveJobs = AccessTools.Field(typeof(SessionAssetTransferer), "receiveJobs");
    static readonly AccessTools.FieldRef<SessionAssetTransferer, object> Lock =
        AccessTools.FieldRefAccess<SessionAssetTransferer, object>("transferManagerLock");

    static readonly MethodInfo GetConnection = AccessTools.Method(typeof(SessionConnectionManager), "GetConnection", new[] { typeof(FrooxEngine.User) });

    static readonly ConditionalWeakTable<SessionAssetTransferer, Dictionary<Uri, IConnection>> AskedFrom = new();

    [HarmonyPatch(typeof(EngineGatherJob), "SessionAssetGathered")]
    static class ClearBeforeRetry {
        static bool Prepare() {
            if (JustLetItGoLoaded) EsperTweaks.LogWarning("Asset transfers: JustLetItGo is installed and fights with the retry fix, so we turned it off. Delete JustLetItGo, we already do what it does (but better).");
            return !JustLetItGoLoaded;
        }

        static bool Prefix(EngineGatherJob __instance, string filePath, string failReason) {
            var completion = Completion(__instance);
            var world = RegisteredWorld(__instance);
            if (world != null) {
                world.WorldDestroyed -= (Action<World>)OnWorldDestroyed.CreateDelegate(typeof(Action<World>), __instance);
                RegisteredWorld(__instance) = null!;
            }
            if (filePath == null) Fail.Invoke(__instance, new object?[] { failReason, false, null, (HttpStatusCode)0 });
            else FinishGathering.Invoke(__instance, new object[] { filePath });
            completion?.TrySetResult(default);
            return false;
        }
    }

    [HarmonyPatch(typeof(SessionAssetTransferer), nameof(SessionAssetTransferer.RequestAsset))]
    static class TakeOverPending {
        static bool Prefix(SessionAssetTransferer __instance, Uri assetURL, SessionGatherCallbacks callbacks) {
            lock (Lock(__instance)) {
                var requests = Requests(__instance);
                if (!requests.ContainsKey(assetURL)) return true;
                requests[assetURL] = callbacks;
                return false;
            }
        }

        static void Postfix(SessionAssetTransferer __instance, Uri assetURL) {
            var world = __instance.World;
            var session = __instance.Session;
            if (world == null || session == null) return;
            IConnection? target = world.IsAuthority
                ? (world.GetUserByMachineId(assetURL.Host) is { } owner ? (IConnection?)GetConnection.Invoke(session.Connections, new object[] { owner }) : null)
                : session.Connections.HostConnection;
            if (target == null) return;
            lock (Lock(__instance)) {
                var asked = AskedFrom.GetOrCreateValue(__instance);
                var requests = Requests(__instance);
                foreach (var done in asked.Keys.Where(url => !requests.ContainsKey(url)).ToList()) asked.Remove(done);
                asked[assetURL] = target;
            }
        }
    }

    [HarmonyPatch(typeof(SessionAssetTransferer), nameof(SessionAssetTransferer.ConnectionClosed))]
    static class FailOnLeave {
        static void Postfix(SessionAssetTransferer __instance, IConnection connection) {
            if (!AskedFrom.TryGetValue(__instance, out var asked)) return;
            lock (Lock(__instance)) {
                var requests = Requests(__instance);
                var arriving = new HashSet<Uri>(((System.Collections.IDictionary)ReceiveJobs.GetValue(__instance)!).Values.Cast<FileReceiveJob>().Select(j => j.AssetURL));
                foreach (var url in asked.Where(p => p.Value == connection).Select(p => p.Key).ToList()) {
                    asked.Remove(url);
                    if (arriving.Contains(url) || !requests.TryGetValue(url, out var callbacks)) continue;
                    requests.Remove(url);
                    try { callbacks.onGathered(url, null!, "Connection Closed"); } catch (Exception e) { EsperTweaks.LogWarning($"Asset transfers: failing the request for {url} after its sender left blew up: {e.Message}"); }
                }
            }
        }
    }

    [HarmonyPatch(typeof(SessionAssetTransferer), "ProcessMessage")]
    static class KeepHandlerAlive {
        static Exception? Finalizer(Exception __exception) {
            if (__exception != null)
                EsperTweaks.LogError("Asset transfers: an asset message blew up. The game would've killed asset transfers for this whole session, we kept them going:\n" + __exception);
            return null;
        }
    }
}
