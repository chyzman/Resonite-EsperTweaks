using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Renderite.Unity;
using UnityEngine;

namespace EsperTweaks.Renderer.Fixes;

static class SkinnedMeshes {
    static readonly ConditionalWeakTable<SkinnedMeshRenderer, StrongBox<int>> BoneCounts = new ConditionalWeakTable<SkinnedMeshRenderer, StrongBox<int>>();

    static void Remember(SkinnedMeshRenderer renderer, int count) => BoneCounts.GetValue(renderer, _ => new StrongBox<int>()).Value = count;

    static int BoneCount(SkinnedMeshRenderer renderer) {
        if (BoneCounts.TryGetValue(renderer, out var known)) return known.Value;
        var count = renderer.bones?.Length ?? 0;
        Remember(renderer, count);
        return count;
    }

    [HarmonyPatch(typeof(SkinnedMeshRendererManager), "ApplyUpdate")]
    static class BoundsAndBones {
        static bool Prepare() => Settings.LessLag;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var offscreen = AccessTools.PropertySetter(typeof(SkinnedMeshRenderer), nameof(SkinnedMeshRenderer.updateWhenOffscreen));
            var bones = AccessTools.PropertySetter(typeof(SkinnedMeshRenderer), nameof(SkinnedMeshRenderer.bones));
            int offscreens = 0, boneSets = 0;
            var list = new List<CodeInstruction>(instructions);
            foreach (var code in list) {
                if (code.Calls(offscreen)) {
                    code.opcode = OpCodes.Call;
                    code.operand = AccessTools.Method(typeof(BoundsAndBones), nameof(SetUpdateWhenOffscreen));
                    offscreens++;
                } else if (code.Calls(bones)) {
                    code.opcode = OpCodes.Call;
                    code.operand = AccessTools.Method(typeof(BoundsAndBones), nameof(SetBones));
                    boneSets++;
                }
            }
            if (offscreens != 2 || boneSets != 1)
                throw new InvalidOperationException($"SkinnedMeshRendererManager.ApplyUpdate changed (found {offscreens} updateWhenOffscreen and {boneSets} bones sets, expected 2 and 1)");
            return list;
        }

        static void SetUpdateWhenOffscreen(SkinnedMeshRenderer renderer, bool value) {
            if (renderer.updateWhenOffscreen != value) renderer.updateWhenOffscreen = value;
        }

        static void SetBones(SkinnedMeshRenderer renderer, Transform[] bones) {
            renderer.bones = bones;
            Remember(renderer, bones.Length);
        }
    }

    [HarmonyPatch(typeof(SkinnedMeshRenderable), nameof(SkinnedMeshRenderable.SharedMesh), MethodType.Setter)]
    static class SharedMesh {
        static Func<Mesh, int> _bindposeCount = null!;

        static bool Prepare() {
            if (!Settings.LessLag) return false;
            var method = AccessTools.Method(typeof(Mesh), "GetBindposeCount") ?? throw new MissingMethodException("Mesh.GetBindposeCount");
            _bindposeCount = AccessTools.MethodDelegate<Func<Mesh, int>>(method);
            return true;
        }

        static bool Prefix(SkinnedMeshRenderable __instance, Mesh value) {
            var renderer = __instance.Renderer;
            renderer.sharedMesh = value;
            var wanted = (object)value == null ? 0 : _bindposeCount(value);
            if (wanted != BoneCount(renderer)) {
                renderer.bones = new Transform[wanted];
                Remember(renderer, wanted);
            }
            return false;
        }
    }
}
