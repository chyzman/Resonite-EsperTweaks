using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using AmplifyOcclusion;
using HarmonyLib;
using UnityEngine;
using UnityEngine.XR;

namespace EsperTweaks.Renderer.Fixes;

// Use correctly sized AO buffers for cameras
[HarmonyPatch(typeof(AmplifyOcclusionCommon), nameof(AmplifyOcclusionCommon.UpdateGlobalShaderConstants))]
static class AmbientOcclusionSize {
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var xrEnabled = AccessTools.PropertyGetter(typeof(XRSettings), nameof(XRSettings.enabled));
        var stereo = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.stereoEnabled));
        var replaced = false;
        foreach (var code in instructions) {
            if (!replaced && code.Calls(xrEnabled)) {
                replaced = true;
                yield return new CodeInstruction(OpCodes.Ldarg_2).WithLabels(code.labels);
                yield return new CodeInstruction(OpCodes.Callvirt, stereo);
                continue;
            }
            yield return code;
        }
        if (!replaced) throw new InvalidOperationException("XRSettings.enabled check not found");
    }
}
