# Third-party software

EsperTweaks itself is under the PolyForm Noncommercial License (see `LICENSE.md`). These parts are other
people's work and keep their own licenses.

## Packed into EsperTweaks.dll

The mod writes these into the renderer folder when the game starts.

- **UnityDoorstop 4.4.1** (`winhttp.dll`): loads the renderer side into the renderer. By NeighTools,
  licensed under the GNU LGPL 2.1 (`licenses/Doorstop-LGPL-2.1.txt`). It's included unmodified, exactly the
  release build from https://github.com/NeighTools/UnityDoorstop/releases/tag/v4.4.1, where its source is.
  It's only written out when the renderer folder has no Doorstop yet (RenderiteHook brings the same one),
  as its own file (`Renderer/winhttp.dll`), so you can swap it for your own build.
- **Harmony 2.4.3** (`Renderer/BepInEx/core/0Harmony.dll`): patching library the renderer side runs on. By
  Andreas Pardeike, MIT licensed (`licenses/Harmony-MIT.txt`). https://github.com/pardeike/Harmony

## In this repository only (for builds without the game installed)

These aren't in the built mod. They're here so GitHub can compile the renderer side.

- **Renderite.Unity.dll, Renderite.Shared.dll** (`Renderer/lib`): by Yellow Dog Man Studios, MIT licensed
  (`Renderer/lib/LICENSE-Renderite.txt`).
- **SteamVR.dll** (`Renderer/lib`): Valve's SteamVR Unity plugin, BSD licensed
  (`Renderer/lib/LICENSE-SteamVR.txt`). https://github.com/ValveSoftware/steamvr_unity_plugin

## Referenced

- **NVIDIA NVAPI**: the foveation code calls NVAPI, with IDs, struct layouts and values written from
  NVIDIA's NVAPI SDK headers (MIT licensed). https://github.com/NVIDIA/nvapi
