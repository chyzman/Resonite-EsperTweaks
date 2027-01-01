using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Elements.Core;
using EsperTweaks.Fixes.DevTools;
using FrooxEngine;
using FrooxEngine.ProtoFlux;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Fixes.Input;

// Scale various things according to the user scale instead of not doing that
static class ScaledInput {
    internal static float UserScale(Worker w) => w.LocalUserRoot?.GlobalScale ?? 1f;

    static float LaserMeters(float meters, InteractionLaser laser) => meters * laser.Slot.LocalScaleToGlobal(1f);

    static IEnumerable<CodeInstruction> ScaleAfter(IEnumerable<CodeInstruction> code, Func<List<CodeInstruction>, int, bool> at, MethodInfo scale, int? expected = null) =>
        PatchTools.InsertAfter(code, at, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, scale) }, expected);

    [HarmonyPatch]
    static class FluxPicking {
        static readonly MethodInfo Original = AccessTools.Method(typeof(ProtoFluxTool), "FindProxy");
        static readonly MethodInfo Replacement = AccessTools.Method(typeof(FluxPicking), nameof(Find));
        static readonly Func<Tool, RaycastHit?> GetHit = AccessTools.MethodDelegate<Func<Tool, RaycastHit?>>(AccessTools.Method(typeof(Tool), "GetHit"));

        static bool IsOriginal(MethodInfo m) => m.IsGenericMethod && m.GetGenericMethodDefinition() == Original;

        static IEnumerable<MethodBase> TargetMethods() =>
            new[] { typeof(ProtoFluxTool) }.Concat(typeof(ProtoFluxTool).GetNestedTypes(AccessTools.all))
                .SelectMany(t => t.GetMethods(AccessTools.all | BindingFlags.DeclaredOnly).Cast<MethodBase>())
                .Where(m => !m.IsGenericMethodDefinition && m.GetMethodBody() != null && PatchTools.Calls(m, IsOriginal));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code, IsOriginal, m => Replacement.MakeGenericMethod(m.GetGenericArguments()));

        static P? Find<P>(ProtoFluxTool tool) where P : class {
            var maxDistance = (float)tool.MaxConnectDistance;
            var tip = tool.Tip;
            if (tool.InputInterface.VR_Active) {
                var radius = 0.05f * UserScale(tool);
                var colliders = Pool.BorrowList<ICollider>();
                tool.Physics.SphereOverlap(tip, radius, colliders, c => c.Slot.GetComponent<ProtoFluxNodeVisual>() != null);
                P? best = null;
                var bestScore = float.MaxValue;
                foreach (var collider in colliders) {
                    var canvas = collider.Slot.GetComponent<Canvas>();
                    if (canvas == null || Grabbed(canvas)) continue;
                    var local = canvas.Slot.GlobalPointToLocal(tip);
                    var flat = local.xy;
                    var nearest = canvas.FindNearest<P>(in flat);
                    if (nearest.value == null || nearest.distance > maxDistance) continue;
                    var score = nearest.distance * nearest.distance + local.z * local.z;
                    if (score < bestScore) (best, bestScore) = (nearest.value, score);
                }
                Pool.Return(ref colliders);
                if (best != null) return best;
            }
            var hit = GetHit(tool);
            var hitCanvas = hit?.Collider?.Slot.GetComponent<Canvas>();
            if (hitCanvas == null || hitCanvas.Slot.GetComponent<ProtoFluxNodeVisual>() == null || Grabbed(hitCanvas)) return null;
            var point = hitCanvas.Slot.GlobalPointToLocal(hit!.Value.Point).xy;
            var found = hitCanvas.FindNearest<P>(in point);
            return found.value != null && found.distance <= maxDistance ? found.value : null;
        }

        static bool Grabbed(Canvas canvas) => canvas.Slot.GetComponentInParents<Grabbable>()?.IsGrabbed ?? false;
    }

    [HarmonyPatch(typeof(Gizmo), nameof(Gizmo.UpdatePoint), typeof(Component), typeof(float3), typeof(float3))]
    static class GizmoSnap {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            ScaleAfter(code, GizmoFixes.IsSnapRadius, AccessTools.Method(typeof(GizmoSnap), nameof(Radius)), 1);

        static float Radius(float radius, Gizmo gizmo) => radius * UserScale(gizmo);
    }

    [HarmonyPatch(typeof(InteractionLaser), "UpdateLaser")]
    static class LaserStick {
        static readonly FieldInfo Threshold = AccessTools.Field(typeof(InteractionLaser), nameof(InteractionLaser.StickThreshold));
        static readonly MethodInfo Max = AccessTools.Method(typeof(MathX), nameof(MathX.Max), new[] { typeof(float), typeof(float) });

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            ScaleAfter(code, (l, i) => l[i].opcode == OpCodes.Ldc_R4 && l[i].operand is 0.5f && i + 1 < l.Count && l[i + 1].Calls(Max)
                && l.Skip(Math.Max(0, i - 4)).Take(4).Any(p => p.LoadsField(Threshold)), AccessTools.Method(typeof(ScaledInput), nameof(LaserMeters)));
    }

    [HarmonyPatch]
    static class TouchDepth {
        static readonly FieldInfo LaserDepth = AccessTools.Field(typeof(InteractionLaser), nameof(InteractionLaser.MaxTouchPenetrationDistance));
        static readonly FieldInfo FingerDepth = AccessTools.Field(typeof(TouchSource), nameof(TouchSource.MaxTouchPenetrationDistance));

        static IEnumerable<MethodBase> TargetMethods() => new MethodBase[] {
            AccessTools.Method(typeof(InteractionLaser), "FindHit"),
            AccessTools.Method(typeof(InteractionLaser), "UpdateLaser"),
            AccessTools.Method(typeof(RaycastTouchSource), "GetTouchable"),
        };

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original) {
            var laser = original.DeclaringType == typeof(InteractionLaser);
            var field = laser ? LaserDepth : FingerDepth;
            var scale = laser ? AccessTools.Method(typeof(ScaledInput), nameof(LaserMeters)) : AccessTools.Method(typeof(TouchDepth), nameof(Finger));
            return ScaleAfter(code, (l, i) => i > 0 && l[i - 1].LoadsField(field) && l[i].opcode == OpCodes.Call, scale);
        }

        static float Finger(float meters, RaycastTouchSource source) =>
            source is TipTouchSource { UseUserSpaceForDistance.Value: true } tip && tip.LocalUserRoot != null
                ? tip.LocalUserRoot.Slot.LocalScaleToGlobal(meters)
                : meters;
    }

    [HarmonyPatch(typeof(ThirdPersonTargettingController), "SelfIgnoreDistance", MethodType.Getter)]
    static class ThirdPersonSelf {
        const float Fixed = 0.3f;

        static void Postfix(ThirdPersonTargettingController __instance, ref float __result) {
            var scale = UserScale(__instance);
            if (scale > 0f) __result = (__result - Fixed) / scale + Fixed;
        }
    }
}
