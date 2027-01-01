using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Renderite.Shared;
using Renderite.Unity;
using UnityEngine;

namespace EsperTweaks.Renderer.Fixes;

static class OverrideSkinnedChildren {
    static int _hierarchyVersion;

    sealed class Seen {
        public int Version = -1;
        public List<SkinnedMeshRenderable> Listed = new();
    }

    static readonly ConditionalWeakTable<RenderTransformOverrideRenderable, Seen> State = new();

    static readonly AccessTools.FieldRef<RenderTransformOverrideRenderable, List<SkinnedMeshRenderable>?> ToRegister =
        AccessTools.FieldRefAccess<RenderTransformOverrideRenderable, List<SkinnedMeshRenderable>?>("_skinnedMeshesToRegister");
    static readonly AccessTools.FieldRef<RenderTransformOverrideRenderable, bool> RenderersDirty =
        AccessTools.FieldRefAccess<RenderTransformOverrideRenderable, bool>("renderersDirty");

    [HarmonyPatch(typeof(TransformManager), nameof(TransformManager.HandleUpdate))]
    static class Reparented {
        static void Postfix(TransformsUpdate update) {
            if (!update.parentUpdates.IsEmpty) _hierarchyVersion++;
        }
    }

    [HarmonyPatch(typeof(SkinnedMeshRendererManager), "AllocateRenderable")]
    static class NewSkinnedMesh {
        static void Postfix() => _hierarchyVersion++;
    }

    [HarmonyPatch(typeof(RenderTransformOverrideRenderable), nameof(RenderTransformOverrideRenderable.ApplyState))]
    static class Listed {
        static void Postfix(RenderTransformOverrideRenderable __instance, ref RenderTransformOverrideState state) {
            if (state.skinnedMeshRendererCount < 0) return;
            var seen = State.GetOrCreateValue(__instance);
            seen.Listed = ToRegister(__instance) is { } listed ? new List<SkinnedMeshRenderable>(listed) : new List<SkinnedMeshRenderable>();
            seen.Version = -1;
        }
    }

    [HarmonyPatch(typeof(RenderTransformOverrideRenderable), "Override")]
    static class UnderSlot {
        static void Prefix(RenderTransformOverrideRenderable __instance) {
            var seen = State.GetOrCreateValue(__instance);
            if (seen.Version == _hierarchyVersion) return;
            seen.Version = _hierarchyVersion;

            var all = new List<SkinnedMeshRenderable>(seen.Listed);
            var found = __instance.Transform.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (found.Length > 0) {
                var meshes = __instance.Space.SkinnedMeshes;
                var byRenderer = new Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderable>();
                for (var i = 0; i < meshes.RenderableCount; i++)
                    if (meshes[i] is { Renderer: { } renderer } renderable) byRenderer[renderer] = renderable;
                foreach (var renderer in found)
                    if (byRenderer.TryGetValue(renderer, out var renderable) && !all.Contains(renderable)) all.Add(renderable);
            }
            ToRegister(__instance) = all;
            RenderersDirty(__instance) = true;
        }
    }
}
