using System;
using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Fixes.Inspector;

static class InspectorFixes {
    // edit quaternions better
    [HarmonyPatch(typeof(QuaternionMemberEditor))]
    static class RotationAngles {
        sealed class Typed(double3 angles, doubleQ rotation) {
            public readonly double3 Angles = angles;
            public readonly doubleQ Rotation = rotation;
        }

        static readonly ConditionalWeakTable<QuaternionMemberEditor, Typed> Remembered = new();
        static readonly AccessTools.FieldRef<QuaternionMemberEditor, Sync<double3?>> Editing =
            AccessTools.FieldRefAccess<QuaternionMemberEditor, Sync<double3?>>("_editingValue");

        static readonly Func<QuaternionMemberEditor, double3> EngineAngles =
            AccessTools.MethodDelegate<Func<QuaternionMemberEditor, double3>>(AccessTools.Method(typeof(QuaternionMemberEditor), "GetEulerValue"));

        static doubleQ? Current(QuaternionMemberEditor editor) => editor.GetMemberValue() switch {
            floatQ f => (doubleQ)f,
            doubleQ d => d,
            _ => null,
        };

        static bool Same(doubleQ a, doubleQ b) => Math.Abs(a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w) > 1 - 1e-9;

        [HarmonyPatch("ParseAndAssign")]
        [HarmonyPostfix]
        static void Typing(QuaternionMemberEditor __instance) {
            if (Editing(__instance).Value is { } angles && Current(__instance) is { } rotation)
                Remembered.AddOrUpdate(__instance, new Typed(angles, rotation));
        }

        [HarmonyPatch("GetEulerValue")]
        [HarmonyPostfix]
        static void Shown(QuaternionMemberEditor __instance, ref double3 __result) {
            if (!Remembered.TryGetValue(__instance, out var typed)) return;
            if (Current(__instance) is { } rotation && Same(rotation, typed.Rotation)) __result = typed.Angles;
            else Remembered.Remove(__instance);
        }

        [ThreadStatic] static double3? _engineAngles;
        [ThreadStatic] static int _writtenAxis;

        [HarmonyPatch("X_TextChanged"), HarmonyPrefix] static void WrittenX(QuaternionMemberEditor __instance) => Written(__instance, 0);
        [HarmonyPatch("Y_TextChanged"), HarmonyPrefix] static void WrittenY(QuaternionMemberEditor __instance) => Written(__instance, 1);
        [HarmonyPatch("Z_TextChanged"), HarmonyPrefix] static void WrittenZ(QuaternionMemberEditor __instance) => Written(__instance, 2);

        static void Written(QuaternionMemberEditor editor, int axis) {
            if (!Remembered.Remove(editor)) return;
            _engineAngles = EngineAngles(editor); // the engine's own angles, now that the remembered ones are gone
            _writtenAxis = axis;
        }

        [HarmonyPatch("X_TextChanged"), HarmonyPatch("Y_TextChanged"), HarmonyPatch("Z_TextChanged"), HarmonyFinalizer]
        static void WriteDone() => _engineAngles = null;

        [HarmonyPatch("GetInputValue"), HarmonyPrefix]
        static bool ReadAngle(int index, ref double val, ref bool __result) {
            if (_engineAngles is not { } angles || index == _writtenAxis) return true;
            val = index switch { 0 => angles.x, 1 => angles.y, _ => angles.z };
            __result = true;
            return false;
        }
    }

    // scroll back to top when navigating node browser / component selector
    [HarmonyPatch(typeof(ComponentSelector), nameof(ComponentSelector.BuildUI))]
    static class BrowserScroll {
        static readonly AccessTools.FieldRef<ComponentSelector, SyncRef<Slot>> Root =
            AccessTools.FieldRefAccess<ComponentSelector, SyncRef<Slot>>("_uiRoot");

        static void Postfix(ComponentSelector __instance) => ScrollToTop(Root(__instance).Target);
    }

    // scroll back to top when selecting a new component in inspectors
    [HarmonyPatch(typeof(SceneInspector), "OnComponentViewChange")]
    static class ComponentsScroll {
        static readonly AccessTools.FieldRef<SceneInspector, SyncRef<Slot>> Components =
            AccessTools.FieldRefAccess<SceneInspector, SyncRef<Slot>>("_componentsContentRoot");

        static void Postfix(SceneInspector __instance, SyncRef<Slot> reference) {
            if (reference.Target != null && reference.WasLastModifiedBy(__instance.LocalUser)) ScrollToTop(Components(__instance).Target);
        }
    }

    static void ScrollToTop(Slot? content) {
        var scroll = content?.GetComponentInParents<ScrollRect>();
        if (scroll == null) return;
        var at = scroll.NormalizedPosition.Value;
        if (at.y != 0f) scroll.NormalizedPosition.Value = new float2(at.x, 0f);
    }
}
