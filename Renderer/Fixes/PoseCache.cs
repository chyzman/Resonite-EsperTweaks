using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Renderite.Shared;
using Renderite.Unity;
using UnityEngine;

namespace EsperTweaks.Renderer.Fixes;

[HarmonyPatch(typeof(TransformManager), nameof(TransformManager.HandleUpdate))]
static class PoseCache {
    sealed class Memory {
        public UnityRenderTransform[] Poses = new UnityRenderTransform[256];
        public bool[] Known = new bool[256];
        public int Count;
        public int Generation;

        public void Resize(int count) {
            if (count > Poses.Length) {
                var size = Math.Max(count, Poses.Length * 2);
                Array.Resize(ref Poses, size);
                Array.Resize(ref Known, size);
            }
            if (count > Count) Array.Clear(Known, Count, count - Count);
            Count = count;
        }

        public void ForgetAll() => Array.Clear(Known, 0, Count);
    }

    static readonly ConditionalWeakTable<TransformManager, Memory> Memories = new ConditionalWeakTable<TransformManager, Memory>();

    static bool _childrenDetached;

    static int _generation;

    static readonly AccessTools.FieldRef<TransformManager, List<TransformManager.TransformData>> Transforms =
        AccessTools.FieldRefAccess<TransformManager, List<TransformManager.TransformData>>("transforms");

    static bool Prepare() => Settings.LessLag;

    static void ForgetAll() => _generation++;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var list = new List<CodeInstruction>(instructions);
        var detach = AccessTools.Method(typeof(Transform), nameof(Transform.DetachChildren));
        var detaches = 0;
        foreach (var code in list)
            if (code.Calls(detach)) {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.Method(typeof(PoseCache), nameof(DetachChildren));
                detaches++;
            }
        var start = list.FindIndex(c => c.opcode == OpCodes.Ldflda && c.operand is FieldInfo f && f.Name == nameof(TransformsUpdate.poseUpdates));
        if (detaches != 1 || start < 1 || list[start - 1].opcode != OpCodes.Ldarg_1)
            throw new InvalidOperationException("TransformManager.HandleUpdate changed");
        var first = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(list[start - 1]);
        list.InsertRange(start - 1, new[] {
            first,
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PoseCache), nameof(Apply))),
            new CodeInstruction(OpCodes.Ret),
        });
        return list;
    }

    static void DetachChildren(Transform transform) {
        if (transform.childCount > 0) _childrenDetached = true;
        transform.DetachChildren();
    }

    static void Apply(TransformManager manager, TransformsUpdate update) {
        var memory = Memories.GetValue(manager, _ => new Memory());
        var shared = RenderingManager.Instance.SharedMemory;

        if (!update.removals.IsEmpty) {
            var removals = shared.AccessData(update.removals);
            for (var i = 0; i < removals.Length; i++) {
                var removed = removals[i];
                if (removed < 0) break;
                var last = memory.Count - 1;
                memory.Poses[removed] = memory.Poses[last];
                memory.Known[removed] = memory.Known[last];
                memory.Count = last;
            }
        }
        var count = Transforms(manager).Count;
        memory.Resize(count);

        if (!update.parentUpdates.IsEmpty) {
            var reparents = shared.AccessData(update.parentUpdates);
            for (var i = 0; i < reparents.Length; i++) {
                var id = reparents[i].transformId;
                if (id < 0) break;
                memory.Known[id] = false;
            }
        }

        if (_childrenDetached || memory.Generation != _generation) {
            _childrenDetached = false;
            memory.Generation = _generation;
            memory.ForgetAll();
        }

        var direct = RenderContextHelper.CurrentRenderingContext.HasValue;

        if (update.poseUpdates.IsEmpty) return;
        var poses = shared.AccessData(update.poseUpdates.As<UnityTransformPoseUpdate>());
        for (var m = 0; m < poses.Length; m++) {
            ref var poseUpdate = ref poses[m];
            var id = poseUpdate.transformId;
            if (id < 0) break;
            if (id >= count)
                throw new InvalidOperationException($"Invalid transformId in poseUpdate. transformId: {id}, transforms.Count: {count}, updateIndex: {m}");
            var transform = manager[id];
            ref var pose = ref poseUpdate.pose;
            if (direct || !memory.Known[id]) {
                transform.localPosition = pose.position;
                transform.localRotation = pose.rotation;
                transform.localScale = pose.scale;
                memory.Poses[id] = pose;
                memory.Known[id] = !direct;
                continue;
            }
            ref var known = ref memory.Poses[id];
            if (!Same(known.position, pose.position)) {
                transform.localPosition = pose.position;
                known.position = pose.position;
            }
            if (!Same(known.rotation, pose.rotation)) {
                transform.localRotation = pose.rotation;
                known.rotation = pose.rotation;
            }
            if (!Same(known.scale, pose.scale)) {
                transform.localScale = pose.scale;
                known.scale = pose.scale;
            }
        }
    }

    static unsafe bool Same(Vector3 a, Vector3 b) {
        var x = (int*)&a;
        var y = (int*)&b;
        return x[0] == y[0] && x[1] == y[1] && x[2] == y[2];
    }

    static unsafe bool Same(Quaternion a, Quaternion b) {
        var x = (int*)&a;
        var y = (int*)&b;
        return x[0] == y[0] && x[1] == y[1] && x[2] == y[2] && x[3] == y[3];
    }

    [HarmonyPatch(typeof(LayerRenderable), "Cleanup")]
    static class OverlayRootCleanup {
        static readonly AccessTools.FieldRef<LayerRenderable, OverlayRootPositioner> Positioner =
            AccessTools.FieldRefAccess<LayerRenderable, OverlayRootPositioner>("_positioner");

        static bool Prepare() => Settings.LessLag;

        static void Prefix(LayerRenderable __instance) {
            if ((object)Positioner(__instance) != null) ForgetAll();
        }
    }
}
