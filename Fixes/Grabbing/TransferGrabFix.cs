using System.Collections.Generic;
using System.Linq;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Fixes.Grabbing;

// this only kinda works ish?
static class TransferGrabFix {
    [System.ThreadStatic] static Grabber? _transferring;

    static readonly AccessTools.FieldRef<Grabber, List<IGrabbable>> Grabbed =
        AccessTools.FieldRefAccess<Grabber, List<IGrabbable>>("_grabbedObjects");

    [HarmonyPatch(typeof(Grabber), nameof(Grabber.OnFocusChanged))]
    static class WithoutHolderOffset {
        static bool Prefix(Grabber __instance, World.WorldFocus focus) {
            var grabber = __instance;
            if (!grabber.World.CanTransferObjectsOut()) return false;
            grabber.BeforeUserspaceTransfer?.Invoke();
            var grabbed = Grabbed(grabber);
            grabbed.RemoveAll(g => g.IsRemoved);
            if (focus != World.WorldFocus.Background || !grabber.IsHoldingObjects) return false;
            foreach (var g in grabbed)
                if (g.Slot.GetComponentInChildren((IItemPermissions p) => !p.CanSave) != null) return false;
            var any = false;
            _transferring = grabber;
            try {
                foreach (var g in grabbed.ToList())
                    if (Userspace.TryTransferToUserspaceGrabber(g.Slot, grabber.LinkingKey)) any = true;
            } finally { _transferring = null; }
            if (any) grabber.DestroyGrabbed();
            return false;
        }
    }

    [HarmonyPatch(typeof(Userspace), nameof(Userspace.TransferGrabbableToUserspace), typeof(Slot))]
    static class CopyPose {
        static void Postfix(Slot root, Job<TransferGrabbable> __result) {
            var from = root.World;
            var to = Userspace.UserspaceWorld;
            var position = WorldManager.TransferPoint(root.GlobalPosition, from, to);
            var rotation = WorldManager.TransferRotation(root.GlobalRotation, from, to);
            var scale = WorldManager.TransferScale(root.GlobalScale, from, to);
            var hand = _transferring == null ? null : Userspace.TryGetUserspaceGrabber(_transferring.LinkingKey)?.Slot;
            var relPos = hand?.GlobalPointToLocal(position) ?? float3.Zero;
            var relRot = hand?.GlobalRotationToLocal(rotation) ?? floatQ.Identity;
            var relScale = hand?.GlobalScaleToLocal(scale) ?? float3.One;
            __result.OnResultDone += copy => {
                if (copy == null || copy.IsRemoved) return;
                if (hand != null && !hand.IsRemoved) {
                    position = hand.LocalPointToGlobal(relPos);
                    rotation = hand.LocalRotationToGlobal(relRot);
                    scale = hand.LocalScaleToGlobal(relScale);
                }
                copy.Slot.GlobalPosition = position;
                copy.Slot.GlobalRotation = rotation;
                copy.Slot.GlobalScale = scale;
            };
        }
    }
}
