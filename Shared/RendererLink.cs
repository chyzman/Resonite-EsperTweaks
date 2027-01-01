namespace EsperTweaks.Shared;

static class RendererLink {
    internal const string SettingsFile = "EsperTweaks.Renderer.cfg";
    internal const string LogFile = "EsperTweaks.Renderer.log";

    internal const string LessLag = "less_lag";
    internal const string Foveation = "foveation";
    internal const string VrHotswap = "vr_hotswap";
    internal const string Engine = "engine";

    internal static int GazePort(int enginePid) => 47000 + enginePid % 10000;

    internal static string WantVrEvent(int enginePid) => $"Local\\EsperTweaks.WantVR.{enginePid}";
}
