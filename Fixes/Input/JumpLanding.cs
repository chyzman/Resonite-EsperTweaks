using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Input;

// Don't end up in the floor when jumping to someone
[HarmonyPatch(typeof(UserRoot), nameof(UserRoot.JumpToPoint))]
static class JumpLanding {
    static bool Prefix(UserRoot __instance, float3 targetPoint, float distance) {
        var root = __instance;
        var up = root.Slot.Up;
        var head = root.HeadPosition;
        var toTarget = targetPoint - head;
        var sideways = toTarget - up * MathX.Dot(toTarget, up);
        var direction = sideways.Magnitude > 0.01f ? sideways.Normalized : root.HeadFacingDirection;
        var spot = targetPoint - direction * distance;

        root.HeadFacingDirection = direction;
        root.HeadPosition = spot;
        var height = MathX.Max(MathX.Dot(root.HeadPosition - root.FeetPosition, up), 0.5f);
        var floor = root.World.Physics.RaycastOne(spot, -up, height * 2f, c => c.CharacterCollider);
        if (floor.HasValue) root.Slot.GlobalPosition += up * MathX.Dot(floor.Value.Point - root.FeetPosition, up);
        return false;
    }
}
