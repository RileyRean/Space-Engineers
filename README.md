# Space Engineers

Programmable Block scripts and mods for Space Engineers 1.

## Scripts

| Script | What it does | Status |
|---|---|---|
| [Car Controller](scripts/Car%20Controller/) v1.2 | Gearbox, ABS, traction and stability control, cruise, lights, dashboard, hole detection | Simulator only |
| [Stabilizer](scripts/Stabilizer/) | Holds a ship's attitude with its gyros, including unbalanced ships | Simulator only |
| [Long Range Cruise](scripts/Long%20Range%20Cruise/) | Flies far on planets for the least energy per kilometer | Simulator only |

## Mods

| Mod | What it does | Status |
|---|---|---|
| [HardEconomy](mods/HardEconomy/) | Makes NPC stations charge more and pay less, modded items included, and cuts mission payouts | Simulator only |

## Tools

| Tool | What it does | Status |
|---|---|---|
| [GraphicsFix](tools/GraphicsFix/) | Stops video memory overflow (NVIDIA and AMD) and lets the game start with NVIDIA Smooth Motion. Has an installer | Partly tested in game on NVIDIA, AMD simulator only |

**Simulator only** means tested outside the game, not yet confirmed in it. Change it to **Tested in game** once it is.

## Install

Copy every script into the game (Windows):

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy.ps1
```

Add `-WhatIf` to see what would be copied. Other scripts in the game folder are not touched. If one has the same name but different content, the old version is kept as `Script.cs.<date>.bak`.

Then in the game: Programmable Block > **Edit** > **Browse Scripts** > pick the script > **Check Code** > **OK**. Blocks that already run a script need it loaded again to get an update.

You can also paste a `Script.cs` straight into the block's editor.

## Only our own work goes in here

The game's folders also hold scripts and mods made by other people. Never copy a whole game folder into this repo. Add files one at a time, and only if we made them.

If something builds on someone else's work, check that its license allows it, keep the license and credit the author. If there is no license, link to it instead.

## Layout

```
scripts/<Script Name>/Script.cs    the exact file the game loads
scripts/<Script Name>/README.md    setup and commands
mods/<ModName>/                    one folder per mod
tools/<ToolName>/                  programs that run outside the game's mod system
deploy.ps1                         copies scripts into the game
```

To add a script, make a new folder in `scripts/` with a `Script.cs` in it. The folder name is the name shown in the game.
