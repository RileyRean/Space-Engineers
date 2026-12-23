# Hard Economy

A Space Engineers script mod that makes NPC trading harsher. It works on everything NPC stations
trade, including modded items.

**Simulator only**: compiles against the real game files and passes tests with stand-in game classes, but has
not run in the game yet.

| Preset | You pay | You receive | Missions | Bounties on NPC ships |
|---|---|---|---|---|
| Tough | x1.5 | x0.75 | x0.75 | x0.5 |
| **Hard** (default) | x2.5 | x0.5 | x0.5 | x0.25 |
| Brutal | x4 | x0.25 | x0.35 | x0.15 |
| Custom | your own numbers | | | |

## What it does

- **Limited demand.** A station wants a fixed amount of each item. It pays 100%, 85%, 65% and 40% for
  each quarter of that amount, then stops buying. Demand comes back slowly while the world runs:
  6 hours for iron, nickel, silicon and ice, 24 for gold, platinum and uranium, 12 for the rest.
  A station restock does not reset it.
- **Prices by location.** Ores and ingots pay half where the planet has plenty, and double where they are
  scarce, but never more than in the normal game. The lists match the mod *Procedurally Generated Ore*.
  Where an ore is scarce, stations also sell very little of it, at twice the price.
- **More to sell.** Mining stations also buy iron, nickel, silicon and ice. Builder stations also buy
  iron, nickel, silicon and cobalt ingots. Ingots pay 25% more than the ore they came from.
- **Limited missions.** Mining stations offer 3 missions, builders 4, traders 5, others 3, and deep space
  stations at most 2. An accepted mission is replaced after 2 hours. Delivery missions use up the same
  demand as selling.
- **Rarer tough bounties.** The better a bounty target pays, the rarer it is. In Hard, a target that pays 5 times
  as much comes up 5 times less often.
- **Wreck auctions.** About every 2 hours of play, a station auctions one of about 245 things, modded ones
  included: wrecks from the salvage missions, damaged ships that stations normally sell, damaged cargo ships and
  drifting ships, captured drones and pirate ships, or a crate of components. Damage is different every time.
  Crates never start below the shop price. Bid in the auction window (`/auction`, also shown when you open an NPC store),
  by buying *AUCTION: bid on the wreck* in a store's Buy tab, or with `/auction bid <amount>`. Outbid
  players get their money back. Winners collect at the station with `/auction claim`.
- **Vrakro, the auction LCD app.** On any LCD, set *Content* to *Apps* and pick *Vrakro wreck auctions*. It shows the
  wreck, the highest bid, the time left and the station. Middle-click the screen from up to 5 m away to open
  the auction window with its bid button.
- **Shipyards.** Each builder, military and pirate faction that has stations turns one in space and one on a planet
  into a shipyard. It has about 40 ships for sale at a time, more than twice as many as other stations: the ones other
  stations sell, cargo ships, drifting ships, drones and pirate ships, modded ones included. A ship nobody buys leaves
  after 8 hours of play and another takes its place, so in time every one comes up.
  Only ships that work at that location are sold. Prices follow the preset and include any cargo on board. Type
  `/shipyard` to find the nearest ones.

The preset's buy multiplier covers everything stations sell, including ships, which the game prices separately.

## Chat commands

- `/hardeconomy` shows the active preset.
- `/hardeconomy station` shows what the nearest station buys and how much demand is used up.
- `/hardeconomy report` shows counters that help to check that the mod works.
- `/auction` shows the auction, `/auction bid <amount>` bids and `/auction claim` collects a won wreck.
- `/shipyard` lists the three nearest shipyards and marks the first on your HUD, `/shipyard 2` marks the second.
- Admins only: `/shipyard here` makes the station you are at a shipyard, or stops it, `/shipyard restock` changes all its
  ships, `/shipyard report` shows counters.
- Admins only: `/auction start`, `/auction finish`, `/auction list`, `/auction wreck <number>`.

## Install

1. Copy the `HardEconomy` folder into `%AppData%\SpaceEngineers\Mods\`.
2. Add it to a world's mod list. Test on a copy of your save first.
3. Load the world and type `/hardeconomy` in chat to see what is active.

## Change the settings

Edit `HardEconomy.ini` inside the world's `Storage` folder, set `Preset=` to one of the names above,
then reload the world. The multipliers and `BountyRarity` at the top of that file are only used with `Preset=Custom`.
The amounts, recovery times, location lists and mission limits are in the same file, and each feature
can be switched off there. Auctions have their own file, `HardEconomyAuctions.ini`, and so do shipyards, `HardEconomyShipyards.ini`.
A brand new world gets this file the second time it is loaded.

Component prices, the extra orders and the auction item show up when a station restocks. Ore and ingot prices change right away.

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
