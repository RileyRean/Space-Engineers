# Sector Map

A script for the programmable block. It draws a map on an LCD or a cockpit screen and sends the ship along a course. In space the map shows the planets and your places. In the gravity of a planet it changes by itself to the ground around the ship. It needs no mods.

![The space map and the ground map on a wide LCD](preview.jpg)

The pictures come from the lab. The game uses its own font and shapes. The script runs in the game, but the scan with cameras has not been confirmed there yet.

## Set up

1. Allow **In-game Scripts** in the world settings. They need Experimental Mode.
2. Open the programmable block, press **Edit**, replace everything with [Script.cs](Script.cs) and press **OK**.
3. Put `[MAP]` into the name of an LCD panel or cockpit, for example `Wide LCD [MAP]`. `[MAP:1]` takes the second screen of a cockpit, `[MAP:2]` the third. A wide LCD or a square one looks best. Without a marked block the map shows on the programmable block.
4. Drag the programmable block onto the toolbar, choose **Run** and type one of the arguments below.

| Argument | What it does |
|---|---|
| `down`, `up` | Selects a place in the list, closest first |
| `here` | Selects nothing |
| `go` | Sets a course to the selected place |
| `stop` | Ends the course |
| `in`, `out` | On a planet: shows less or more of the ground, from 100 m to 10 km around the ship |
| `follow NAME` | On a drone: stays above the ship with this name. `stop` ends it |
| `view` | On a planet: changes between the ground and the space map |

`next` and `prev` do the same as `down` and `up`.

## The ground

The script needs a cockpit or a Remote Control to notice the gravity of a planet.

A script cannot read the ground of a planet, it has to measure it. It does so in two ways:

- **Below the ship.** This always works, but the map then knows only the ground you have crossed.
- **With cameras.** Put `[MAP]` into the name of one or more cameras that look down. They scan the ground around the ship.

A camera sees 45 degrees to each side. From 1 km above the ground it reaches about 1 km around the ship, close to the ground much less. It also needs time: in the lab one camera filled 80 % of a map of 1 km around the ship in about 14 minutes, while the ship hovered 1.2 km up. The finer details take much longer. More cameras are faster, and a larger map takes longer.

Dark squares are not known yet. While most of the map is dark, the screen says what is missing: a camera, power, height or only time. The colours go from green (the lowest ground on the map) to white (the highest). The light comes from the upper left. The arrow is the ship and N is the direction of -Y in the world. Heights are counted from the sea level of the planet.

The picture has 100 x 100 dots. The cameras measure 25 x 25 squares first and then 50 x 50 for the details. Between them the script draws a smooth surface. `Dots` at the top of the script changes the picture, not the measurements.

**Landing:** use `in` until the map shows 100 m around the ship. The squares are then 4 m wide. In the lab one camera filled 80 % of this map in 80 seconds from 120 m up. The panel shows the slope below the ship. Trees, rocks and buildings do not show, so look before you touch down.

The ground is saved with the world, about 13,000 squares of 40 m and more, for the last planet only. Compiling the script again keeps it too.

## A drone as a satellite

Ships, bases and drones that run this script send each other the ground they have measured, if they are friendly and their antennas connect them. They pass on what they got from others. A base or a rover without cameras then shows the ground that a drone has scanned.

1. Build a drone with a Remote Control, thrusters in all directions, an antenna, a programmable block with this script and cameras named `[MAP]` that look down.
2. The ship to follow needs this script and an antenna too. A script cannot follow a player on foot.
3. Run the drone's block with `follow NAME`, where NAME is the name of the ship's grid or a part of it. Without a name it takes the closest ship.

The drone climbs first, then stays 1500 m above the highest ground it knows (`Watch` at the top of the script). It works only in the gravity of the planet, and hovering costs energy all the time. If the signal is lost, it waits. `in` and `out` on the drone choose how much it scans.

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
- `quiet` stops this ship from telling others where it is and what ground it has measured.

Ships and stations that run this script see each other on the map if they are friendly and their antennas connect them. A signal disappears after about five minutes of silence.

## Course

`go` needs a Remote Control on the ship and thrusters in all directions. It flies with the speed limit set in the Remote Control.

**In space** the course ends above a planet, at two of its radii, and 500 m from a station, ship or enemy. A GPS point is flown to exactly. If a planet stands between the ship and the target, the script refuses and names it. Fly around it first.

**On a planet** the ship climbs to 300 m above the highest ground that the map knows on the way, follows the curve of the planet and stops 100 m above the place. If parts of the way were never measured, the panel says "Unknown ground ahead!". There may be a mountain that the script does not know.

Watch the flight. The autopilot does not know asteroids well and does not undock the ship. `stop` hands the ship back to you.

## The map

In space it looks at the X-Z plane of the world from above, and its centre is the middle of all planets. The circles show the distance from there. Distances shrink towards the rim, and marks move aside so that they do not cover each other. Read exact distances from the panel. "Ice +1" stands for two points close together.

On a planet the scale is even, the marks stand exactly on their places, and only places on this planet are listed. A selected place outside the map shows on its edge.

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
