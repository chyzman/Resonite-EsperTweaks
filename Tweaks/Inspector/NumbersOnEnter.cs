using System;
using System.Globalization;
using System.Numerics;
using FrooxEngine;
using HarmonyLib;

namespace EsperTweaks.Tweaks.Inspector;

[HarmonyPatch]
static class NumbersOnEnter {
    static System.Reflection.MethodBase[] TargetMethods() => new System.Reflection.MethodBase[] {
        AccessTools.Method(typeof(PrimitiveMemberEditor), "EditingChanged"),
        AccessTools.Method(typeof(QuaternionMemberEditor), "EditingChanged"),
    };

    static bool Prefix(MemberEditor __instance) {
        if (!EsperTweaks.On(EsperTweaks.ApplyNumbersOnEnter)) return true;
        var type = __instance.Accessor?.TargetType;
        return type == typeof(string) || type == typeof(System.Uri);
    }

    [HarmonyPatch(typeof(PrimitiveMemberEditor), "EditingFinished")]
    static class ClampWholeNumbers {
        static readonly AccessTools.FieldRef<PrimitiveMemberEditor, SyncRef<TextEditor>> Editor =
            AccessTools.FieldRefAccess<PrimitiveMemberEditor, SyncRef<TextEditor>>("_textEditor");

        static void Prefix(PrimitiveMemberEditor __instance) {
            if (!EsperTweaks.On(EsperTweaks.ApplyNumbersOnEnter)) return;
            var type = __instance.Accessor?.TargetType;
            if (type == null || Range(type) is not var (min, max)) return;
            var text = Editor(__instance).Target?.Text.Target;
            var typed = text?.Text?.Trim();
            if (typed == null || !BigInteger.TryParse(typed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return;
            if (number > max) text!.Text = max.ToString(CultureInfo.InvariantCulture);
            else if (number < min) text!.Text = min.ToString(CultureInfo.InvariantCulture);
        }

        static (BigInteger Min, BigInteger Max)? Range(Type type) {
            if (type == typeof(int)) return (int.MinValue, int.MaxValue);
            if (type == typeof(uint)) return (uint.MinValue, uint.MaxValue);
            if (type == typeof(long)) return (long.MinValue, long.MaxValue);
            if (type == typeof(ulong)) return (ulong.MinValue, ulong.MaxValue);
            if (type == typeof(short)) return (short.MinValue, short.MaxValue);
            if (type == typeof(ushort)) return (ushort.MinValue, ushort.MaxValue);
            if (type == typeof(byte)) return (byte.MinValue, byte.MaxValue);
            if (type == typeof(sbyte)) return (sbyte.MinValue, sbyte.MaxValue);
            return null;
        }
    }
}
