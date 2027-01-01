using EsperTweaks.Core.Patching;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;

namespace EsperTweaks.Fixes.Worlds;

static class KeepRunning {
    static volatile bool _any;

    static readonly ConditionalWeakTable<World, object> Ours = new();
    static readonly ConditionalWeakTable<SessionControlDialog, Checkbox> Boxes = new();
    static readonly object Mark = new();

    static readonly AccessTools.FieldRef<SessionControlDialog, SyncRef<Text>> LinkPort =
        AccessTools.FieldRefAccess<SessionControlDialog, SyncRef<Text>>("_resoniteLinkPort");

    static bool IsKept(World world) => world.ForceFullUpdateCycle;

    static bool RunsByItself(World world) => world.ForceFullUpdateCycle && !Ours.TryGetValue(world, out _);

    static void Keep(World world, bool keep) {
        if (keep == world.ForceFullUpdateCycle) return;
        if (keep) {
            world.ForceFullUpdateCycle = true;
            Ours.AddOrUpdate(world, Mark);
            _any = true;
        } else {
            if (!Ours.TryGetValue(world, out _)) return;
            world.ForceFullUpdateCycle = false;
            Ours.Remove(world);
        }
        EsperTweaks.Log($"Keep running: {world.Name} {(keep ? "keeps running in the background now" : "goes back to sleep in the background")}.");
    }

    static bool OursInBackground(World world) =>
        _any && world.Focus == World.WorldFocus.Background && Ours.TryGetValue(world, out _);

    static bool IsMine(IUpdatable updatable) => updatable switch {
        UserComponent c => c.User?.IsLocalUser == true,
        Component c => c.IsUnderLocalUser,
        _ => false,
    };

    [HarmonyPatch(typeof(UpdateManager), nameof(UpdateManager.RunUpdates))]
    static class AwayFromBackground {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code, AccessTools.Method(typeof(IUpdatable), nameof(IUpdatable.InternalRunUpdate)), AccessTools.Method(typeof(AwayFromBackground), nameof(RunUpdate)));

        static void RunUpdate(IUpdatable updatable) {
            if (_any && OursInBackground(updatable.World) && IsMine(updatable)) return;
            updatable.InternalRunUpdate();
        }
    }

    [HarmonyPatch]
    static class MouseNodes {
        static IEnumerable<MethodBase> TargetMethods() {
            var open = AccessTools.TypeByName("ProtoFlux.Runtimes.Execution.Nodes.FrooxEngine.Input.Mouse.MouseNode`1")
                ?? throw new InvalidOperationException("no MouseNode<T>");
            var seen = new HashSet<Type>();
            foreach (var type in AccessTools.GetTypesFromAssembly(open.Assembly))
                if (PatchTools.GenericBase(type.BaseType, open) is { } b && b.GetGenericArguments()[0].IsValueType && seen.Add(b))
                    yield return AccessTools.Method(b, "Compute");
        }

        static bool Prefix(FrooxEngine.ProtoFlux.FrooxEngineContext context) => !OursInBackground(context.World);
    }

    [HarmonyPatch(typeof(World), "NextRefreshStage")]
    static class NoInputInBackground {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            PatchTools.ReplaceCalls(code, AccessTools.PropertyGetter(typeof(World), nameof(World.ShouldRunFullUpdateCycle)), AccessTools.Method(typeof(NoInputInBackground), nameof(RunInput)));

        static bool RunInput(World world) => world.ShouldRunFullUpdateCycle && !OursInBackground(world);
    }

    [HarmonyPatch(typeof(World), nameof(World.StartResoniteLink))]
    static class WithResoniteLink {
        static void Postfix(World __instance, bool __result) {
            if (__result) Keep(__instance, true);
        }
    }

    [HarmonyPatch(typeof(SessionControlDialog), "GenerateUi")]
    static class AddBox {
        static void Postfix(SessionControlDialog __instance, SessionControlDialog.Tab tab) {
            if (tab != SessionControlDialog.Tab.Settings) return;
            try {
                var port = LinkPort(__instance).Target;
                var ui = new UIBuilder(port.Slot.Parent);
                RadiantUI_Constants.SetupDefaultStyle(ui);
                ui.Style.MinHeight = 24f;
                ui.Style.PreferredHeight = 24f;
                var box = ui.Checkbox((LocaleString)"Keep running in background");
                var button = box.Slot.GetComponent<Button>();
                button.SendSlotEvents.Value = false;
                button.LocalPressed += (_, _) => {
                    var world = __instance.Engine.WorldManager.FocusedWorld;
                    if (world != null && !world.IsUserspace()) Keep(world, !IsKept(world));
                };
                Boxes.AddOrUpdate(__instance, box);
            } catch (Exception e) {
                EsperTweaks.LogWarning($"Keep running: couldn't add the checkbox, the session settings probably changed ({e.Message}).");
            }
        }
    }

    [HarmonyPatch(typeof(SessionControlDialog), "OnCommonUpdate")]
    static class Show {
        static void Postfix(SessionControlDialog __instance) {
            if (!Boxes.TryGetValue(__instance, out var box) || box.IsRemoved) return;
            var world = __instance.Engine.WorldManager.FocusedWorld;
            box.State.Value = world != null && IsKept(world);
            box.Slot.GetComponent<Button>().Enabled = world == null || !RunsByItself(world);
        }
    }
}
