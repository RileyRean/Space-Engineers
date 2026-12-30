# GraphicsFix

Two fixes for Space Engineers 1 in one small DLL. The same installer works for **NVIDIA and AMD** (Intel should work too).

| Fix | Cards | What it does |
|---|---|---|
| **Video memory** | Any card with 3 GB or more | Stops the game from filling video memory past its limit |
| **Smooth Motion** | NVIDIA | Lets the game start with NVIDIA Smooth Motion (2x frame generation) turned on |

**Status**

| | Tested |
|---|---|
| Video memory, NVIDIA | In game with a 2500 MB reserve: 2 h 40 min without a crash, never over the limit (RTX 5080 Laptop, 16 GB). The automatic 10 % is not yet confirmed in game |
| Smooth Motion, NVIDIA | An earlier test build started the game with Smooth Motion on. This version is not yet confirmed with it |
| AMD and Intel | Simulator only |

## Install

1. Download this repo (**Code** > **Download ZIP**) and unpack it.
2. Close the game, open `tools/GraphicsFix` and double-click **Install.cmd**. It finds the game in your Steam libraries.
3. NVIDIA, if you want frame generation: NVIDIA App > **Graphics** > **Space Engineers** > **Smooth Motion** > **On**.

**Uninstall.cmd** removes it again. If the game is not found:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\SpaceEngineers'
```

The installer adds one file, `Bin64\d3d11.dll`, and changes no game file. It never overwrites a `d3d11.dll` from ReShade, DXVK or anything else, so it cannot be used together with those.

## Settings

By default 10 % of the video memory is kept free. To change it:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -VramReserveMB 2500
```

More if the memory still overflows, less if textures look blurry, `0` for off, `-1` for automatic. It is saved in `%AppData%\SpaceEngineers\GraphicsFix.ini`:

```ini
[fix]
vramReserveMB=2500
aftermath=0
overlay=0
vramLog=0
```

The last three turn off single parts, see below.

## Is it working?

`%AppData%\SpaceEngineers\` gets two files:

- `GraphicsFix.log`: what the fix did at the last start.
- `GraphicsFix.vram.csv`: every 30 s how much video memory the game uses and may use. `shared_mb` is what did not fit and went to normal RAM.

For Smooth Motion: with a 90 FPS limit the game's own counter (Shift+F11) shows about 45 and the Steam or NVIDIA counter about 90.

## Good to know

- **Multiplayer is not tested.** Try it in single-player first.
- The DLL is not signed, so Windows or an antivirus may warn about it. The source is in [`src`](src/).
- On NVIDIA, Keen's crash reports lose their Aftermath details while it is installed.
- The pool for ground textures also gets a little smaller. If the ground looks wrong on planets with many modded materials, lower the reserve.

## How it works

Windows loads the `d3d11.dll` next to the game before its own. This one passes every call on to the real one and changes these things in memory:

- **`vramReserveMB`**: the game (1.211.019) asks Windows how much video memory it may use and sets its texture pool to *all of it* minus render targets, meshes and ground textures. It leaves no margin and forgets the pool for generated textures, about 11 % of the total. The DLL answers with 10 % less.
- **`aftermath`** (NVIDIA): `GFSDK_Aftermath_DX11_Initialize`, a crash reporting library from 2017, answers "failed" and never starts. The game carries on without it.
- **`overlay`** (NVIDIA): the game creates a second, throwaway device for the Steam overlay. It gets its first device back instead.

With Smooth Motion on, `overlay` alone still crashed and both together started. So `aftermath` is most likely the real fix, but the exact cause is not proven.

## Build

On Linux, with `gcc-mingw-w64-x86-64` installed: `./src/build.sh`. It writes `d3d11.dll` and `d3d11.dll.sha256`.
