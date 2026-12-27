# Sector Map

A script for the programmable block. It draws a map of the star system on an LCD or a cockpit screen and sends the ship along a course. It needs no mods.

![The map on a wide LCD](preview.jpg)

The picture comes from the lab. The game uses its own font and shapes. The script has not been tried in the game yet.

## Set up

1. Allow **In-game Scripts** in the world settings. They need Experimental Mode.
2. Open the programmable block, press **Edit**, replace everything with [Script.cs](Script.cs) and press **OK**.
3. Put `[MAP]` into the name of an LCD panel or cockpit, for example `Wide LCD [MAP]`. `[MAP:1]` takes the second screen of a cockpit, `[MAP:2]` the third. A wide LCD or a square one looks best. Without a marked block the map shows on the programmable block.
4. Drag the programmable block onto the toolbar, choose **Run** and type one of the arguments below.

| Argument | What it does |
|---|---|
| `next`, `prev` | Selects the next or previous territory |
| `down`, `up` | Selects a place in the territory, closest first |
| `here` | Goes back to the territory you are in |
| `go` | Sets a course to the selected place or territory |
| `stop` | Ends the course |

## Places

The planets of the game's Star System are built in. The script finds any other planet by itself once the ship is in its gravity, and remembers it.

A script cannot read your GPS points. Copy them in the GPS tab and paste them into the **Custom Data** of the programmable block, one on each line. A word before the point changes its mark:

```
GPS:Ore:1000:2000:3000:#FF75C9F1:
station GPS:Base:1000:2000:3000:
ship GPS:Miner:1000:2000:3000:
enemy GPS:Pirates:1000:2000:3000:
planet 60 GPS:My Planet:0:0:0:
system none
quiet
```

- `planet 60` is a planet with a radius of 60 km.
- `system none` hides the planets of the Star System. Use it in other worlds.
- `quiet` stops this ship from telling others where it is.

Ships and stations that run this script see each other on the map if they are friendly and their antennas connect them. A signal disappears after about five minutes of silence.

## Course

`go` needs a Remote Control on the ship and thrusters in all directions. It flies with the speed limit set in the Remote Control. The course ends above a planet, at two of its radii, and 500 m from a station, ship or enemy. A GPS point is flown to exactly. If a planet stands between the ship and the target, the script refuses and names it. Fly around it first.

Watch the flight. The autopilot does not know asteroids well and does not undock the ship. `stop` hands the ship back to you.

## The map

It looks at the X-Z plane of the world from above, and its centre is the middle of all planets. Distances shrink towards the rim, and marks move aside so that they do not cover each other. Read exact distances from the panel. "Ice +1" stands for two points close together.

Names and levels of the territories are at the top of the script. They are labels and do not change the game.

## Develop

The lab compiles the script with the game's libraries, counts its instructions and runs it with made-up blocks. It needs the .NET 8 SDK and the game. Set `SE_GAME` to the game's folder if it is not in the default Steam library. In this folder run:

```powershell
dotnet run --project _lab -- Script.cs pictures
python _lab\render.py pictures
```

The lab does not check the game's list of allowed types.

Found in the game's code of April 2023, not yet measured in the game:

- The server sends only those sprites of a `DrawFrame` that differ from the last one at the same position in the list. Keep the order steady.
- `IGC` broadcasts reach only programmable blocks whose owner is friendly.
- A script can read neither GPS points nor the signals on the HUD.
