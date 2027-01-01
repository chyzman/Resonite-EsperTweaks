using System;
using System.Runtime.CompilerServices;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Worlds;

static class StayPresent {
    static bool On => EsperTweaks.On(EsperTweaks.StayPresent);

    const double Margin = 30;
    const float Present = 1f;

    sealed class Counter { public int Value; }
    static readonly ConditionalWeakTable<World, Counter> Changes = new();
    static readonly ConditionalWeakTable<World, object> Watching = new();

    [HarmonyPatch(typeof(User), "OnPresentChanged")]
    static class Presence {
        static void Postfix(User __instance) {
            if (!__instance.IsLocalUser) return;
            var world = __instance.World;
            Changes.GetOrCreateValue(world).Value++;
            Schedule(world);
        }
    }

    internal static void Apply() {
        if (!On) return;
        var manager = Engine.Current?.WorldManager;
        if (manager == null) return;
        var worlds = new System.Collections.Generic.List<World>();
        manager.GetWorlds(worlds);
        foreach (var world in worlds) {
            if (world.IsDestroyed || world.IsUserspace()) continue;
            world.RunSynchronously(() => {
                Changes.GetOrCreateValue(world).Value++;
                Schedule(world);
            });
        }
    }

    static void Schedule(World world) {
        var user = world.LocalUser;
        if (!On || world.IsDestroyed || world.IsUserspace() || user == null || user.IsPresentInWorld) return;
        WatchSettings(world);
        var config = world.Configuration;
        if (!config.AwayKickEnabled.Value) return;
        var limit = config.AwayKickMinutes.Value * 60.0;
        var at = limit > 2 * Margin ? limit - Margin : limit / 2;
        var delay = (float)Math.Max(0, at - user.AwayDuration);
        var change = Changes.GetOrCreateValue(world).Value;
        world.Coroutines.RunInSeconds(delay, () => Refresh(world, change));
    }

    static void WatchSettings(World world) {
        if (Watching.TryGetValue(world, out _)) return;
        Watching.Add(world, new object());
        void Changed(IChangeable _) {
            Changes.GetOrCreateValue(world).Value++;
            Schedule(world);
        }
        world.Configuration.AwayKickEnabled.Changed += Changed;
        world.Configuration.AwayKickMinutes.Changed += Changed;
    }

    static void Refresh(World world, int change) {
        if (!On || world.IsDestroyed || Changes.GetOrCreateValue(world).Value != change) return;
        if (world.Focus != World.WorldFocus.Background || !world.Configuration.AwayKickEnabled.Value) return;
        var user = world.LocalUser;
        if (user == null || user.IsHost || user.Role == world.Permissions.Roles[0]) return;
        user.IsPresentInWorld = true;
        var shown = Changes.GetOrCreateValue(world).Value;
        world.Coroutines.RunInSeconds(Present, () => {
            if (world.IsDestroyed || Changes.GetOrCreateValue(world).Value != shown) return;
            if (world.Focus != World.WorldFocus.Background) return;
            world.LocalUser.IsPresentInWorld = false;
        });
    }
}
