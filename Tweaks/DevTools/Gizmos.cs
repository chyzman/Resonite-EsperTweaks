using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Elements.Core;
using EsperTweaks.Fixes.Input;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Tweaks.DevTools;

static class Gizmos {
    internal static readonly MethodInfo Max = AccessTools.Method(typeof(MathX), nameof(MathX.Max), new[] { typeof(float), typeof(float) });

    sealed class Cap {
        public float Value = float.MaxValue;
        public double MeasuredAt = double.NegativeInfinity;
    }

    static readonly ConditionalWeakTable<SlotGizmo, Cap> Caps = new();
    static readonly AccessTools.FieldRef<SlotGizmo, SyncRef<Slot>> Target = AccessTools.FieldRefAccess<SlotGizmo, SyncRef<Slot>>("_targetSlot");

    internal static float Capped(float size, SlotGizmo gizmo) {
        if (!EsperTweaks.On(EsperTweaks.GizmoSizeCap)) return size;
        var cap = Caps.GetOrCreateValue(gizmo);
        var now = gizmo.Time.WorldTime;
        if (now - cap.MeasuredAt > 0.5) {
            cap.Value = MeasureCap(gizmo);
            cap.MeasuredAt = now;
        }
        return MathX.Min(size, MathX.Max(cap.Value, ScaledInput.UserScale(gizmo)));
    }

    [HarmonyPatch(typeof(SlotGizmo), "OnCommonUpdate")]
    static class Anchors {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.InsertAfter(code, (list, i) => list[i].Calls(Max) && list.Take(i).Count(c => c.Calls(Max)) == 1,
                new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Anchors), nameof(Pick))) }, 1);

        static float Pick(float size, SlotGizmo gizmo) =>
            EsperTweaks.On(EsperTweaks.GizmoSizeCap) && Caps.TryGetValue(gizmo, out var cap)
                ? MathX.Min(size, MathX.Max(cap.Value, ScaledInput.UserScale(gizmo)))
                : size;
    }

    static float MeasureCap(SlotGizmo gizmo) {
        var target = Target(gizmo).Target;
        if (target.GetComponent<RectTransform>() is { Canvas: { } canvas } rect) {
            var area = rect.ComputeGlobalComputeRect();
            var min = canvas.Slot.LocalPointToGlobal((float3)(area.ExtentMin / canvas.UnitScale.Value));
            var max = canvas.Slot.LocalPointToGlobal((float3)(area.ExtentMax / canvas.UnitScale.Value));
            var diagonal = MathX.Distance(min, max);
            if (diagonal > 0f) return 4f * diagonal;
        }
        var bounds = target.ComputeBoundingBox(includeInactive: false, gizmo.World.RootSlot);
        if (bounds.IsValid) return 4f * bounds.Size.Magnitude;
        return 4f * 0.15f * ScaledInput.UserScale(gizmo);
    }

    [HarmonyPatch(typeof(DevTool), "DeselectAll")]
    static class DeselectOwn {
        static readonly AccessTools.FieldRef<DevTool, SyncRef<Slot>> Current = AccessTools.FieldRefAccess<DevTool, SyncRef<Slot>>("_currentGizmo");
        static readonly AccessTools.FieldRef<DevTool, SyncRef<Slot>> Previous = AccessTools.FieldRefAccess<DevTool, SyncRef<Slot>>("_previousGizmo");
        static readonly Action<DevTool, PointAnchor?> SelectAnchor =
            AccessTools.MethodDelegate<Action<DevTool, PointAnchor?>>(AccessTools.Method(typeof(DevTool), "SelectAnchor"));

        static bool Prefix(DevTool __instance) {
            if (!EsperTweaks.On(EsperTweaks.DeselectAllOwnOnly)) return true;
            var world = __instance.World;
            foreach (var gizmo in world.RootSlot.GetComponentsInChildren<SlotGizmo>())
                if (world.GetUserByAllocationID(gizmo.Slot.ReferenceID.User) == world.LocalUser) gizmo.Slot.Destroy();
            Current(__instance).Target = null!;
            Previous(__instance).Target = null!;
            __instance.ActiveHandler?.CloseContextMenu();
            SelectAnchor(__instance, null);
            return false;
        }
    }
}
