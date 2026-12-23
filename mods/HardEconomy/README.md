# Hard Economy

A Space Engineers script mod that makes NPC trading harsher. It works on everything NPC stations
trade, including modded items, because it scales the stations' own pricing instead of a list of items.

**Simulator only**: compiled and tested against stand-in game classes, not yet confirmed in the game.

| Preset | You pay | You receive | Missions |
|---|---|---|---|
| Tough | x1.5 | x0.75 | x0.75 |
| **Hard** (default) | x2.5 | x0.5 | x0.5 |
| Brutal | x4 | x0.25 | x0.35 |
| Custom | your own numbers | | |

## Install

1. Copy the `HardEconomy` folder into `%AppData%\SpaceEngineers\Mods\`.
2. Add it to a world's mod list. Test on a copy of your save first.
3. Load the world and type `/hardeconomy` in chat to see what is active.

## Change the settings

Edit `HardEconomy.ini` inside the world's `Storage` folder, set `Preset=` to one of the names above,
then reload the world. The three multipliers in that file are only used with `Preset=Custom`.
A brand new world gets this file the second time it is loaded.

Stations keep their current listings until they restock, so new prices take a while to show up.

## Multiplayer

Multiplayer needs the Workshop version, because joining players cannot download a mod from your
local Mods folder. For testing, publish it with friends-only visibility.

The host or dedicated server applies the settings for everyone, and anyone can type `/hardeconomy` to see what is active. Only whoever runs the server can change it.

## Known limits

- Player-owned stores set their own prices and are not affected.
- "Obtain and deliver" missions still pay the item's normal value; only their base reward is scaled.
- Search, courier and repair missions have a distance, fuel or repair-cost part that is not scaled.
- Repair and grid storage fees are not changed.
- Mods that script their own shops may ignore these settings.
