using HarmonyLib;
using Renderite.Unity;

namespace EsperTweaks.Renderer;

static class Engine {
    static readonly AccessTools.FieldRef<RenderingManager, int> MainProcessId = AccessTools.FieldRefAccess<RenderingManager, int>("_mainProcessId");

    internal static int ProcessId(RenderingManager manager) => MainProcessId(manager);
}
