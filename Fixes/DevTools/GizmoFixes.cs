using EsperTweaks.Core.Patching;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Elements.Core;
using EsperTweaks.Tweaks.DevTools;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.DevTools;

static class GizmoFixes {
    // Dragging a gizmo handle projects your laser onto the handle's plane or axis. Steep angles can cause the math to explode
    [HarmonyPatch]
    static class Projection {
        static readonly ConditionalWeakTable<Gizmo, StrongBox<float3>> LastGood = new();

        static MethodBase[] TargetMethods() => new MethodBase[] {
            AccessTools.Method(typeof(PlaneTranslationGizmo), "ComputeProjectedPoint"),
            AccessTools.Method(typeof(AxisRotationGizmo), "ComputeProjectedPoint"),
            AccessTools.Method(typeof(AxisTranslationGizmo), "ComputeProjectedPoint"),
        };

        static void Postfix(Gizmo __instance, float3 origin, float3 direction, ref float3 __result) {
            var dir = direction.Normalized;
            var bad = !Finite(__result) || __result.Magnitude > 50f || MathX.Dot(__result - origin, direction) < 0f;
            switch (__instance) {
                case PlaneTranslationGizmo plane:
                    bad |= MathX.Abs(MathX.Dot(dir, plane.LocalNormal.Normalized)) < 0.05f;
                    break;
                case AxisRotationGizmo ring:
                    bad |= MathX.Abs(MathX.Dot(dir, ring.LocalAxis.Normalized)) < 0.05f;
                    break;
                case AxisTranslationGizmo axis:
                    bad |= MathX.Abs(MathX.Dot(dir, axis.LocalAxis.Normalized)) > 0.995f;
                    break;
            }
            if (!bad) {
                LastGood.AddOrUpdate(__instance, new StrongBox<float3>(__result));
                return;
            }
            if (LastGood.TryGetValue(__instance, out var last)) __result = last.Value;
            else if (!Finite(__result)) __result = float3.Zero;
        }

        static bool Finite(float3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }

    // Don't scale negative
    [HarmonyPatch(typeof(ScaleGizmo), "UpdatePoint")]
    static class ScaleFloor {
        static readonly AccessTools.FieldRef<ScaleGizmo, float3> Start = AccessTools.FieldRefAccess<ScaleGizmo, float3>("_scale");

        static void Postfix(ScaleGizmo __instance) {
            var field = __instance.TargetScale.Target;
            if (field == null || (field.IsLinked && !field.IsHooked)) return;
            var start = Start(__instance);
            var value = field.Value;
            var clamped = new float3(Floor(value.x, start.x), Floor(value.y, start.y), Floor(value.z, start.z));
            if (clamped != value) field.Value = clamped;
        }

        static float Floor(float value, float start) {
            if (start == 0f) return value;
            var min = MathX.Abs(start) * 0.01f;
            return MathX.Sign(value) != MathX.Sign(start) || MathX.Abs(value) < min ? MathX.Sign(start) * min : value;
        }
    }

    // Don't change every person's devtool's selection when selecting in an inspector
    [HarmonyPatch(typeof(SceneInspector), "OnComponentViewChange")]
    static class OwnSelection {
        static bool Prefix(SceneInspector __instance, SyncRef<Slot> reference) => reference.WasLastModifiedBy(__instance.LocalUser);
    }

    // Freeze gizmo size while dragging it
    [HarmonyPatch(typeof(SlotGizmo), "OnCommonUpdate")]
    static class FrozenWhileDragging {
        sealed class State {
            public bool Dragging;
            public float Frozen;
        }

        static readonly ConditionalWeakTable<SlotGizmo, State> States = new();

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.InsertAfter(code, (list, i) => i == list.FindIndex(c => c.Calls(Gizmos.Max)),
                new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FrozenWhileDragging), nameof(Pick))) }, 1);

        static float Pick(float size, SlotGizmo gizmo) {
            size = Gizmos.Capped(size, gizmo);
            var state = States.GetOrCreateValue(gizmo);
            var dragging = gizmo._activeGizmo.Target != null && gizmo.IsInteracting;
            if (dragging && !state.Dragging) state.Frozen = size;
            state.Dragging = dragging;
            return dragging ? state.Frozen : size;
        }
    }

    // Don't snap rotation rings to other gizmo anchors cuz thats stupid?
    [HarmonyPatch(typeof(Gizmo), nameof(Gizmo.UpdatePoint), typeof(Component), typeof(float3), typeof(float3))]
    static class RingNoSnap {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.InsertAfter(code, IsSnapRadius,
                new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RingNoSnap), nameof(Radius))) }, 1);

        static float Radius(float radius, Gizmo gizmo) => gizmo is AxisRotationGizmo ? 0f : radius;
    }

    static readonly MethodInfo Snap = AccessTools.Method(typeof(SnapHelper), nameof(SnapHelper.GetBestSnapPoint));

    internal static bool IsSnapRadius(List<CodeInstruction> code, int i) {
        if (code[i].opcode != OpCodes.Ldc_R4 || code[i].operand is not 0.1f) return false;
        for (var j = i + 1; j < code.Count && j <= i + 8; j++)
            if (code[j].Calls(Snap)) return true;
        return false;
    }
}
