using System;
using System.Collections.Generic;
using System.Linq;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

using EsperTweaks.Fixes.Input;

namespace EsperTweaks.Tweaks.Input;

static class StickScroll {
    record Route(Analog2D Stick, ScrollRect? X, ScrollRect? Y, bool Joystick);

    static readonly Dictionary<InteractionHandler, Route> Routes = new();

    static readonly AccessTools.FieldRef<Canvas, Dictionary<Component, Canvas.InteractionData>> Interactions =
        AccessTools.FieldRefAccess<Canvas, Dictionary<Component, Canvas.InteractionData>>("_currentInteractions");
    static readonly Func<Canvas.InteractionData, IUIInteractable> Hovered =
        AccessTools.MethodDelegate<Func<Canvas.InteractionData, IUIInteractable>>(
            AccessTools.PropertyGetter(typeof(Canvas.InteractionData), "CurrentInteractable"));
    static readonly AccessTools.FieldRef<NestedCanvas, Canvas> Inner =
        AccessTools.FieldRefAccess<NestedCanvas, Canvas>("_registeredCanvas");
    static readonly Func<NestedCanvas, bool> InnerLive =
        AccessTools.MethodDelegate<Func<NestedCanvas, bool>>(
            AccessTools.PropertyGetter(typeof(NestedCanvas), "ShouldProcessEvents"));

    static readonly List<IUIAxisActionReceiver> Receivers = new();

    static void Find(Canvas canvas, Component source, ref ScrollRect? x, ref ScrollRect? y, int depth) {
        if (depth > 8 || !Interactions(canvas).TryGetValue(source, out var data)) return;
        if (Hovered(data) is not Component hovered) return;
        Receivers.Clear();
        hovered.Slot.GetComponentsInParents(Receivers);
        var found = Receivers.ToArray();
        foreach (var receiver in found) {
            if (receiver is ScrollRect s && s.Enabled) {
                var can = WheelPassThrough.CanScroll(s);
                if (can.x) x ??= s;
                if (can.y) y ??= s;
            } else if (receiver is NestedCanvas n && InnerLive(n))
                Find(Inner(n), source, ref x, ref y, depth + 1);
            if (x != null && y != null) return;
        }
    }

    [HarmonyPatch(typeof(InteractionHandler), nameof(InteractionHandler.BeforeInputUpdate))]
    static class Before {
        static void Postfix(InteractionHandler __instance) {
            var hand = __instance;
            if (hand.IsRemoved || hand.World == null) return;
            if (EsperTweaks.On(EsperTweaks.WalkWithStickTools)) hand.Inputs.Axis.RegisterBlocks = false;

            Routes.Remove(hand);
            foreach (var gone in Routes.Keys.Where(h => h.IsRemoved).ToList()) Routes.Remove(gone);
            if (!EsperTweaks.On(EsperTweaks.StickScroll) || hand.InputInterface.ScreenActive) return;
            if (hand.IsHoldingObjects) return;

            ScrollRect? x = null, y = null;
            if (hand.Laser?.CurrentTouchable is Canvas canvas && hand.Laser.TouchSource is Component source)
                Find(canvas, source, ref x, ref y, 0);
            if (x == null && y == null) return;

            var controller = hand.InputInterface.GetControllerNode(hand.Side.Value);
            if (EsperTweaks.On(EsperTweaks.IndexJoystick) && controller is IndexController index)
                Routes[hand] = new Route(index.Joystick, x, y, Joystick: true);
            else if (controller?.Axis is Analog2D axis)
                Routes[hand] = new Route(axis, x, y, Joystick: false);
        }
    }

    [HarmonyPatch(typeof(InteractionHandler), "OnInputUpdate")]
    static class Scroll {
        static void Postfix(InteractionHandler __instance) {
            if (!Routes.TryGetValue(__instance, out var route)) return;
            var stick = route.Joystick ? route.Stick.Value : __instance.Inputs.Axis.Value.Value;
            var d = stick * EsperTweaks.Get(EsperTweaks.StickScrollSpeed) * __instance.Time.Delta;
            if (route.X == route.Y) {
                if (route.X is { IsRemoved: false } both) both.AbsolutePosition -= d;
                return;
            }
            if (route.X is { IsRemoved: false } sx) sx.AbsolutePosition -= new float2(d.x, 0f);
            if (route.Y is { IsRemoved: false } sy) sy.AbsolutePosition -= new float2(0f, d.y);
        }
    }

    [HarmonyPatch(typeof(InputGroup), nameof(InputGroup.Update))]
    static class Hide {
        record struct Saved(Analog2D Stick, float2 Value);

        static void Prefix(InputGroup __instance, out List<Saved>? __state) {
            __state = null;
            if (Routes.Count == 0 || __instance is InteractionHandlerInputs) return;
            foreach (var route in Routes.Values) {
                __state ??= new();
                var stick = route.Stick;
                if (__state.Any(s => s.Stick == stick)) continue;
                bool hideX = false, hideY = false;
                foreach (var other in Routes.Values) {
                    if (other.Stick != stick) continue;
                    hideX |= other.X != null;
                    hideY |= other.Y != null;
                }
                var v = stick.ValueRef.Value;
                __state.Add(new Saved(stick, v));
                stick.ValueRef.Value = new float2(hideX ? 0f : v.x, hideY ? 0f : v.y);
            }
        }

        static void Finalizer(List<Saved>? __state) {
            if (__state == null) return;
            foreach (var saved in __state) saved.Stick.ValueRef.Value = saved.Value;
        }
    }
}
