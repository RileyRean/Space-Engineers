# Hard Economy

A Space Engineers script mod that makes NPC trading harsher. It works on everything NPC stations
trade, including modded items, because it scales the stations' own pricing instead of a list of items.

**Simulator only**: compiled and tested against stand-in game classes, not yet confirmed in the game.

| Setting | Default | Meaning |
|---|---|---|
| `BuyPriceMultiplier` | 2.7 | What stations charge you, compared with normal |
| `SellPercentOfBuyPrice` | 10 | What stations pay you, as a percent of what they charge |
| `MissionPayMultiplier` | 0.46 | Mission payouts, compared with normal |

## Install

1. Copy the `HardEconomy` folder into `%AppData%\SpaceEngineers\Mods\`.
2. Add it to a world's mod list. Test on a copy of your save first.
3. Load the world and type `/hardeconomy` in chat to see what is active.

## Change the settings

Edit `HardEconomy.ini` inside the world's `Storage` folder, then reload the world.
A brand new world gets this file the second time it is loaded.

Stations keep their current listings until they restock, so new prices take a while to show up.

## Known limits

- Player-owned stores set their own prices and are not affected.
- "Obtain and deliver" missions still pay the item's normal value; only their base reward is scaled.
- Search, courier and repair missions have a distance, fuel or repair-cost part that is not scaled.
- Repair and grid storage fees are not changed.
- Mods that script their own shops may ignore these settings.
