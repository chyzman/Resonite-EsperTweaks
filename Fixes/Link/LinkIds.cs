using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Link;

// allow resonitelink to reference things by real RefIDs and handles
static class LinkIds {
    const string HandlePrefix = "Obj_";

    static readonly ConditionalWeakTable<ResoniteLinkReferenceManager, World> Worlds = new();

    [HarmonyPatch(typeof(ResoniteLinkHost), MethodType.Constructor, typeof(World))]
    static class RememberWorld {
        static void Postfix(ResoniteLinkHost __instance, World world) => Worlds.AddOrUpdate(__instance.References, world);
    }

    [HarmonyPatch]
    static class RealRefIDs {
        static MethodBase TargetMethod() => typeof(ResoniteLinkReferenceManager).GetMethods().Single(m => m.Name == nameof(ResoniteLinkReferenceManager.ResolveReference) && !m.IsGenericMethodDefinition);

        static void Postfix(ResoniteLinkReferenceManager __instance, string id, ref IWorldElement? __result) {
            if (__result != null || !id.StartsWith("ID", StringComparison.Ordinal) || !RefID.TryParse(id, out var refId)) return;
            if (!Worlds.TryGetValue(__instance, out var world)) return;
            var found = world.ReferenceController.GetObjectOrNull(in refId);
            if (found != null && !found.IsRemoved) __result = found;
        }
    }

    sealed class Handles {
        public readonly Dictionary<string, object> ById = new();
        public readonly Dictionary<object, string> ByObject = new(ReferenceEqualityComparer.Instance);
        public int Next;
    }

    static readonly ConditionalWeakTable<ResoniteLinkService, Handles> Tables = new();

    internal static string Handle(ResoniteLinkService service, object value) {
        var table = Tables.GetOrCreateValue(service);
        lock (table) {
            if (table.ByObject.TryGetValue(value, out var known)) return known;
            var id = HandlePrefix + (table.Next++).ToString("X");
            table.ById[id] = value;
            table.ByObject[value] = id;
            return id;
        }
    }

    internal static object? Resolve(ResoniteLinkService service, string id) {
        if (id.StartsWith(HandlePrefix, StringComparison.Ordinal)) {
            var table = Tables.GetOrCreateValue(service);
            lock (table) return table.ById.TryGetValue(id, out var value) ? value : null;
        }
        return service.References.ResolveReference(id);
    }
}
