# Shared Cargo

A Space Engineers script mod that makes all cargo containers on a ship or station share one storage limit.

Three containers with room for 10, 20 and 5 m³ act as one 35 m³ storage: you can put all 35 m³ in any one of
them, and then the others are full too. It works with every cargo container, modded ones included.

**Simulator only**: compiled against real game files from 2023 and tested with stand-in game classes, not yet
confirmed in the game.

## What shares

| Connected by | Shared? |
|---|---|
| Same grid, including merge blocks | Yes |
| Rotors, hinges, pistons | Yes |
| Connectors | No |
| Landing gear, magnetic plates | No |

Only cargo containers share. Cockpits, connectors, refineries, assemblers, drills and tanks keep their own limits.

## Install

1. Copy the `SharedCargo` folder into `%AppData%\SpaceEngineers\Mods\`.
2. Add it to a world's mod list. Test on a copy of your save first.

There is nothing to set up. Open the inventory screen to see it: every container's limit is what it holds plus
all the free room on the ship.

## Good to know

- Items stay in the container you put them in. Only the room is shared, so you still need conveyors to move items.
- The world's inventory size setting still counts.
- Unfinished or broken containers add no room.
- If you lose containers or detach a part, nothing is deleted. The ship is over its limit and takes nothing more
  until there is room again.
- You can remove the mod from a world. Containers keep everything in them, and overfull ones keep a limit just
  big enough for it.

## Known limits

- Scripts and mods that add up the limit of every container will show too much total room, because each container
  reports the shared room. The used amount is still right.
- When a ship is completely full, you can't move items from one container to another.
- Blueprints made while the mod is on can store the shared limits. Pasting them in a world without the mod may
  give containers that are too big.
- Mods that change container sizes by script while playing are overruled. Mods that change block definitions work.
