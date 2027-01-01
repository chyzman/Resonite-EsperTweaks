using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FrooxEngine;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class PropertyRemap {
    const int RequestId = int.MinValue + 7331;
    static TaskCompletionSource<List<int>>? _pending;

    internal static bool TryComplete(MaterialPropertyIdResult result) {
        if (result.requestId != RequestId) return false;
        _pending?.TrySetResult(new List<int>(result.propertyIDs));
        return true;
    }

    internal static async Task Run(RenderiteMessagingHost host, CancellationToken ct) {
        var properties = NumberedProperties();
        var names = properties.Select(p => p.Name).Distinct().ToList();
        if (names.Count == 0) return;
        var pending = _pending = new TaskCompletionSource<List<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Messaging.SendOwn(host, new MaterialPropertyIdRequest { requestId = RequestId, propertyNames = names }, true);
        var ids = await pending.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        if (ids.Count != names.Count) throw new InvalidOperationException($"the new renderer only numbered {ids.Count} of {names.Count} material properties");
        var byName = new Dictionary<string, int>();
        for (var i = 0; i < names.Count; i++) byName[names[i]] = ids[i];
        var changed = 0;
        foreach (var property in properties) {
            var id = byName[property.Name];
            if (property.Index == id) continue;
            Internals.SetPropertyIndex(property, id);
            changed++;
        }
        EsperTweaks.Log($"Recovery: renumbered {changed} of {properties.Count} material properties to match the new renderer.");
    }

    internal static void ResendLost(RenderiteMessagingHost host, List<(int RequestId, List<string> Names)> requests) {
        foreach (var (id, names) in requests)
            Messaging.SendOwn(host, new MaterialPropertyIdRequest { requestId = id, propertyNames = names }, true);
    }

    static List<MaterialProperty> NumberedProperties() {
        var engine = typeof(MaterialProperty).Assembly;
        var found = new HashSet<MaterialProperty>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<Type>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
            if (assembly != engine && !assembly.GetReferencedAssemblies().Any(n => n.Name == engine.GetName().Name)) continue;
            Type?[] types;
            try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
            foreach (var type in types) {
                if (type == null || type.ContainsGenericParameters || !typeof(IMaterialProviderBase).IsAssignableFrom(type)) continue;
                for (var t = type; t != null && t != typeof(object) && seen.Add(t); t = t.BaseType) {
                    foreach (var field in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
                        try {
                            if (field.FieldType == typeof(MaterialProperty) && field.GetValue(null) is MaterialProperty { Initialized: true } p) found.Add(p);
                            else if (field.FieldType == typeof(MaterialProperty[]) && field.GetValue(null) is MaterialProperty[] array)
                                foreach (var item in array) if (item is { Initialized: true }) found.Add(item);
                        } catch (TypeInitializationException) { }
                    }
                }
            }
        }
        return found.ToList();
    }
}
