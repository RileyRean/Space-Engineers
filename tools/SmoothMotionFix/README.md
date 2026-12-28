# SmoothMotionFix

Lets Space Engineers 1 start with **NVIDIA Smooth Motion** (2x frame generation) turned on. Without it, the game can crash at startup with a `NullReferenceException` in `MyFileTextureManager.DisposeAll()`.

**Status:** a test build with the same two changes got the game running on one PC (RTX 5080 Laptop, driver 621.47, game 1.211.019, Windows 11). This clean version 1.0.0 is **not yet confirmed in the game**.

## Install

1. Download this repo (**Code** > **Download ZIP**) and unpack it.
2. Close the game, open `tools/SmoothMotionFix` and double-click **Install.cmd**. It finds the game in your Steam libraries.
3. In the NVIDIA App: **Graphics** > **Space Engineers** > **Smooth Motion** > **On**.

**Uninstall.cmd** removes it again. If the game is not found:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\SpaceEngineers'
```

The installer adds one file, `Bin64\d3d11.dll`, and changes no game file. It never overwrites a `d3d11.dll` from ReShade, DXVK or anything else, so it cannot be used together with those.

## Is it working?

With a 90 FPS limit, the game's own counter (Shift+F11) shows about 45 and the Steam or NVIDIA counter about 90. `%AppData%\SpaceEngineers\SmoothMotionFix.log` lists what the fix did at the last start.

## Good to know

- **Multiplayer is not tested.** Try it in single-player first.
- The DLL is not signed, so Windows or an antivirus may warn about it. The source is in [`src`](src/).
- Keen's crash reports lose their NVIDIA Aftermath details while it is installed.
- One "out of memory" crash was seen shortly after loading a big save with the test build. The cause is unknown.

## How it works

Windows loads the `d3d11.dll` next to the game before its own. This one passes every call on to the real one and changes two things in memory during startup:

| Setting | Change |
|---|---|
| `aftermath` | `GFSDK_Aftermath_DX11_Initialize`, NVIDIA's crash reporting library from 2017, answers "failed" and never starts. The game carries on without it. |
| `overlay` | The game creates a second, throwaway device for the Steam overlay. It gets its first device back instead. |

With `overlay` alone the game still crashed. With both it started. So `aftermath` is most likely the real fix, but the exact cause is not proven. To help find out, turn one off in `%AppData%\SpaceEngineers\SmoothMotionFix.ini`:

```ini
[fix]
overlay=0
```

## Build

On Linux, with `gcc-mingw-w64-x86-64` installed: `./src/build.sh`. It writes `d3d11.dll` and `d3d11.dll.sha256`.
