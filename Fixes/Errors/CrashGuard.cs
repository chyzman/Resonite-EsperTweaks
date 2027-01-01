using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using HarmonyLib;
using ProtoFlux.Core;
using ProtoFlux.Runtimes.Execution;

namespace EsperTweaks.Fixes.Errors;

static class CrashGuard {
    const string Says = "Crash guard: ";

    static bool On => EsperTweaks.On(EsperTweaks.CrashGuard);

    [ThreadStatic] static List<SyncElement>? _locked;
    [ThreadStatic] static int _depth;
    [ThreadStatic] static bool _quiet;

    static readonly ConditionalWeakTable<ProtoFluxNodeGroup, object> Stopped = new();
    static readonly ConditionalWeakTable<ProtoFluxNodeGroup, object> Failed = new();
    static readonly ConditionalWeakTable<object, object> ItemFailed = new();

    static readonly AccessTools.FieldRef<ProtoFluxController, ConcurrentDictionary<FrooxEngineContext, byte>> ActiveContexts =
        AccessTools.FieldRefAccess<ProtoFluxController, ConcurrentDictionary<FrooxEngineContext, byte>>("_activeContexts");
    static readonly AccessTools.FieldRef<SyncElement, ushort> ModificationLevel =
        AccessTools.FieldRefAccess<SyncElement, ushort>("modificationLevel");
    static readonly Action<SyncElement, bool> SetLocked =
        AccessTools.MethodDelegate<Action<SyncElement, bool>>(AccessTools.PropertySetter(typeof(SyncElement), "ModificationBlocked"));
    static readonly Func<SyncElement, bool> IsLocked =
        AccessTools.MethodDelegate<Func<SyncElement, bool>>(AccessTools.PropertyGetter(typeof(SyncElement), "ModificationBlocked"));
    static readonly Action<ReferenceController> UnblockAllocations =
        AccessTools.MethodDelegate<Action<ReferenceController>>(AccessTools.Method(typeof(ReferenceController), "UnblockAllocations"));
    static readonly AccessTools.FieldRef<World, Action<User>?> UserJoinedField = AccessTools.FieldRefAccess<World, Action<User>?>("UserJoined");
    static readonly AccessTools.FieldRef<World, Action<User>?> UserSpawnField = AccessTools.FieldRefAccess<World, Action<User>?>("UserSpawn");
    static readonly AccessTools.FieldRef<World, Action<User>?> UserLeftField = AccessTools.FieldRefAccess<World, Action<User>?>("UserLeft");

    static bool Catchable(Exception e) => e is not (FatalWorldException or OutOfMemoryException);

    struct Mark {
        public bool Ran;
        public int Locked;
    }

    static bool Enter(ProtoFluxNodeGroup group, out Mark mark) {
        mark = default;
        if (!On) return true;
        if (Stopped.TryGetValue(group, out _)) return false;
        mark = new Mark { Ran = true, Locked = _locked?.Count ?? 0 };
        _depth++;
        return true;
    }

    static Exception? Leave(ProtoFluxNodeGroup group, Exception? error, Mark mark, string what, bool events = false) {
        if (!mark.Ran) return error;
        _depth--;
        var failed = error != null && Catchable(error);
        if (_locked != null && _locked.Count > mark.Locked) {
            if (failed)
                for (int i = _locked.Count - 1; i >= mark.Locked; i--) {
                    var field = _locked[i];
                    if (!IsLocked(field)) continue;
                    SetLocked(field, false);
                    if (ModificationLevel(field) > 0) ModificationLevel(field)--;
                }
            _locked.RemoveRange(mark.Locked, _locked.Count - mark.Locked);
        }
        if (!failed) return error;

        var active = ActiveContexts(group.World.ProtoFlux);
        foreach (var context in active.Keys.ToList())
            if (context.Group == group) active.TryRemove(context, out _);
        if (events) group.EventDispatcher.ClearEvents();

        var aborted = error is ExecutionAbortedException;
        if (aborted) Stopped.AddOrUpdate(group, null!);

        var first = !Failed.TryGetValue(group, out _);
        if (first) Failed.AddOrUpdate(group, null!);
        if (first || aborted)
            EsperTweaks.LogError(Says + $"caught an error in flux ({what}) instead of letting it crash the world. "
                + (aborted ? "The engine killed it cuz it was hanging. "
                : "It'll just kinda keep doing this but we won't tell u about it again. ")
                + $"Group: {group}\n{error}");
        return null;
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.RunNodeUpdates))]
    static class Updates {
        static bool Prefix(ProtoFluxNodeGroup __instance, out Mark __state) => Enter(__instance, out __state);
        static Exception? Finalizer(ProtoFluxNodeGroup __instance, Exception? __exception, Mark __state)
            => Leave(__instance, __exception, __state, "updates");
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.RunNodeChanges))]
    static class Changes {
        static bool Prefix(ProtoFluxNodeGroup __instance, out Mark __state) {
            _quiet = Failed.TryGetValue(__instance, out _);
            return Enter(__instance, out __state);
        }
        static Exception? Finalizer(ProtoFluxNodeGroup __instance, Exception? __exception, Mark __state) {
            _quiet = false;
            return Leave(__instance, __exception, __state, "changes");
        }
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.RunNodeEvents))]
    static class Events {
        static bool Prefix(ProtoFluxNodeGroup __instance, out Mark __state) => Enter(__instance, out __state);
        static Exception? Finalizer(ProtoFluxNodeGroup __instance, Exception? __exception, Mark __state)
            => Leave(__instance, __exception, __state, "events", events: true);
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.ExecuteImmediatelly))]
    static class Instant {
        static bool Prefix(ProtoFluxNodeGroup __instance, out Mark __state) => Enter(__instance, out __state);
        static Exception? Finalizer(ProtoFluxNodeGroup __instance, Exception? __exception, Mark __state)
            => Leave(__instance, __exception, __state, "instant run");
    }

    [HarmonyPatch(typeof(ProtoFluxNodeGroup), nameof(ProtoFluxNodeGroup.Rebuild))]
    static class Rebuilt {
        static void Postfix(ProtoFluxNodeGroup __instance) => Stopped.Remove(__instance);
    }

    [HarmonyPatch(typeof(NodeGroup), nameof(NodeGroup.PrintDebugStructure))]
    static class QuietStructure {
        static bool Prefix(ref string __result) {
            if (!_quiet) return true;
            __result = "(structure already logged)";
            return false;
        }
    }

    [HarmonyPatch(typeof(SyncElement), "BlockModification")]
    static class Lock {
        static void Postfix(SyncElement __instance) {
            if (_depth > 0) (_locked ??= new()).Add(__instance);
        }
    }

    [HarmonyPatch(typeof(SyncElement), "UnblockModification")]
    static class Unlock {
        static void Postfix(SyncElement __instance) {
            var list = _locked;
            if (_depth == 0 || list == null || list.Count == 0) return;
            var i = list.LastIndexOf(__instance);
            if (i >= 0) list.RemoveAt(i);
        }
    }

    [HarmonyPatch(typeof(World), "FatalError")]
    static class ComponentStartup {
        static bool Prefix(World __instance, string error) {
            if (!On) return true;
            UnblockAllocations(__instance.ReferenceController);
            EsperTweaks.LogError(Says + "a component exploded while starting up:\n" + error);
            return false;
        }
    }

    static void RaiseEach(Action<User>? listeners, User user, string what) {
        if (listeners == null) return;
        foreach (Action<User> listener in listeners.GetInvocationList()) {
            try { listener(user); } catch (Exception e) when (Catchable(e)) {
                EsperTweaks.LogError(Says + $"a {what} listener ({listener.Target}) threw:\n{e}");
            }
        }
    }

    [HarmonyPatch(typeof(World), "RunUserJoined")]
    static class UserJoined {
        static bool Prefix(World __instance, User user) {
            if (!On) return true;
            RaiseEach(UserJoinedField(__instance), user, "user joined");
            return false;
        }
    }

    [HarmonyPatch(typeof(World), "RunUserSpawn")]
    static class UserSpawn {
        static bool Prefix(World __instance, User user) {
            if (!On) return true;
            RaiseEach(UserSpawnField(__instance), user, "user spawn");
            return false;
        }
    }

    [HarmonyPatch(typeof(World), "RunUserLeft")]
    static class UserLeft {
        static bool Prefix(World __instance, User user) {
            if (!On) return true;
            RaiseEach(UserLeftField(__instance), user, "user left");
            return false;
        }
    }


    [HarmonyPatch]
    static class EngineItems {
        static readonly (string type, string method)[] Targets = {
            ("FrooxEngine.AudioOutput", "UpdateNativeOutput"),
            ("FrooxEngine.AudioListener", "UpdateNativeListener"),
            ("FrooxEngine.AudioDSP_Effect", "Update"),
            ("FrooxEngine.PhotonDust.ParticleSystem", "ScheduleUpdate"),
            ("FrooxEngine.TextureSampleManager+SamplerManager", "ApplyReadback"),
        };

        static IEnumerable<MethodBase> TargetMethods() {
            foreach (var (typeName, methodName) in Targets) {
                var type = AccessTools.TypeByName(typeName);
                var method = type?.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(m => m.Name == methodName && !m.IsGenericMethodDefinition && !m.IsAbstract);
                if (method != null) yield return method;
                else EsperTweaks.LogWarning(Says + $"couldn't find {typeName}.{methodName} (game update?)");
            }
        }

        static Exception? Finalizer(object __instance, Exception? __exception, MethodBase __originalMethod) {
            if (__exception == null || !On || !Catchable(__exception)) return __exception;
            if (!ItemFailed.TryGetValue(__instance, out _)) {
                ItemFailed.AddOrUpdate(__instance, null!);
                var where = __instance is Component c ? $" on {c.Slot?.Name}" : "";
                EsperTweaks.LogError(Says + $"{__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}{where} threw an exception, skipping frame. (Won't tell u about this one again)\n{__exception}");
            }
            return null;
        }
    }
}
