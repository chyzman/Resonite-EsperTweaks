using EsperTweaks.Core.Patching;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace EsperTweaks.Fixes.RendererRecovery;

static class SceneResync {
    static readonly ConditionalWeakTable<RenderManager, object> Pending = new();

    internal static void MarkAllWorlds(Engine engine) {
        var worlds = new List<World>();
        engine.WorldManager.GetWorlds(worlds);
        foreach (var world in worlds)
            Pending.AddOrUpdate(world.Render, new object());
    }

    internal static void EnsureCurrent(RenderManager render) {
        if (!Pending.TryGetValue(render, out _)) return;
        Pending.Remove(render);
        try {
            Internals.StagedUpdate(render) = null!;
            var transforms = ResetTransforms(render.Transforms);
            var renderables = 0;
            foreach (var property in typeof(RenderManager).GetProperties())
                if (property.GetValue(render) is { } manager && PatchTools.GenericBase(manager.GetType(), typeof(RenderableComponentManager<,>)) != null)
                    renderables += ResetRenderables(manager);
            EsperTweaks.Log($"Recovery: sent '{render.World?.Name}' again ({transforms} transforms, {renderables} renderables).");
        } catch (Exception e) {
            EsperTweaks.LogError($"Recovery: couldn't send '{render.World?.Name}' again, it'll probably look broken until u rejoin: {e}");
        }
    }

    static int ResetTransforms(RenderTransformManager transforms) {
        var allocated = Internals.RenderableSlots(transforms);
        var slots = allocated.ToArray();
        foreach (var slot in slots) Internals.SetRenderTransformIndex(slot, -1);
        allocated.Clear();
        Internals.SlotsToAddOrRemove(transforms).AddRange(slots);
        Internals.SetTransformAdditions(transforms, transforms.EstimatedAdditionCount + slots.Length);
        return slots.Length;
    }

    static int ResetRenderables(object manager) {
        var list = (IList)Internals.Renderables.Get(manager)!;
        var items = list.Cast<RenderableComponent>().ToArray();
        foreach (var item in items) {
            Internals.RenderableCleared.Invoke(manager, item);
            Internals.SetRenderableIndex(item, -1);
        }
        list.Clear();
        foreach (var item in items) Internals.RenderableAddedOrRemoved.Invoke(manager, item);
        if (manager is ReflectionProbesManager)
            foreach (var probe in items.OfType<ReflectionProbe>())
                if (probe.ProbeType.Value == ReflectionProbeType.OnChanges) Internals.MarkChangesRender(probe);
        return items.Length;
    }

    internal static void RefreshMaterials(RenderSystem rs, string? why) {
        var assets = Internals.Live(rs.Materials.Materials).Cast<Asset>()
            .Concat(Internals.Live(rs.Materials.PropertyBlocks));
        var byWorld = assets.Select(a => a.Owner as Component)
            .Where(c => c != null && !c.IsRemoved && c.World != null)
            .GroupBy(c => c!.World);
        var total = 0;
        foreach (var group in byWorld) {
            var providers = group.ToList();
            total += providers.Count;
            group.Key.RunSynchronously(() => {
                foreach (var provider in providers) {
                    try { Refresh(provider!); } catch (Exception e) { EsperTweaks.LogWarning($"Recovery: couldn't send material {provider} again: {e.GetBaseException().Message}"); }
                }
            });
        }
        if (total > 0 && why != null) EsperTweaks.Log($"Recovery: sending {total} materials again ({why}).");
    }

    static readonly ConcurrentDictionary<Type, (MethodInfo Created, MethodInfo Update, PropertyInfo Asset)?> ProviderMembers = new();

    static void Refresh(Component provider) {
        if (provider.IsRemoved) return;
        var members = ProviderMembers.GetOrAdd(provider.GetType(), type => {
            if (PatchTools.GenericBase(type, typeof(MaterialProviderBase<>)) is not { } t) return null;
            var assetType = t.GetGenericArguments()[0];
            return (AccessTools.Method(t, "AssetCreated", new[] { assetType }), AccessTools.Method(t, "UpdateAsset", new[] { assetType }), AccessTools.Property(t, "Asset"));
        });
        if (members is not { } m || m.Asset.GetValue(provider) is not { } asset) return;
        m.Created.Invoke(provider, BindingFlags.DoNotWrapExceptions, null, new[] { asset }, null);
        m.Update.Invoke(provider, BindingFlags.DoNotWrapExceptions, null, new[] { asset }, null);
    }
}
