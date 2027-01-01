using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Renderite.Shared;
using Renderite.Unity;

namespace EsperTweaks.Renderer.Fixes;

[HarmonyPatch(typeof(RenderingManager), "RunAssetIntegration")]
static class ParticleCatchUp {
    static bool _idled;

    static readonly AccessTools.FieldRef<RenderingManager, FrameSubmitData> FrameData =
        AccessTools.FieldRefAccess<RenderingManager, FrameSubmitData>("_frameData");

    static bool Prepare() => Settings.LessLag;

    static void Prefix() => _idled = false;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var wait = AccessTools.Method(typeof(ManualResetEventSlim), nameof(ManualResetEventSlim.Wait), new[] { typeof(int) });
        var particles = AccessTools.Method(typeof(AssetIntegrator), nameof(AssetIntegrator.ProcessParticleQueueTask));
        int waits = 0, drains = 0;
        var list = new List<CodeInstruction>(instructions);
        foreach (var code in list) {
            if (code.Calls(wait)) {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.Method(typeof(ParticleCatchUp), nameof(Wait));
                waits++;
            } else if (code.Calls(particles)) {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.Method(typeof(ParticleCatchUp), nameof(CatchUp));
                drains++;
            }
        }
        if (waits != 1 || drains != 1)
            throw new InvalidOperationException($"RunAssetIntegration changed (found {waits} waits and {drains} particle drains, expected 1 each)");
        return list;
    }

    static bool Wait(ManualResetEventSlim ready, int milliseconds) {
        _idled = true;
        return ready.Wait(milliseconds);
    }

    static bool CatchUp(AssetIntegrator integrator) {
        if (_idled && FrameData(RenderingManager.Instance) != null) return false;
        return integrator.ProcessParticleQueueTask();
    }
}
