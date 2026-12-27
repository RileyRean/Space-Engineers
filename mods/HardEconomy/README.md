# Hard Economy

A Space Engineers script mod that makes NPC trading harsher. It works on everything NPC stations
trade, including modded items.

**Partly tested in the game**: selling prices, limited demand, mission limits and auction bids were tried in the game.
The rest compiles against the real game files and passes tests with stand-in game classes.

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
- **Fewer expensive orders.** Stations want fewer of an expensive item, so a full order brings in about 2 million at most
  in Hard, like a good haul of ore. For example, 72 thruster components instead of 500. Cheaper components are wanted
  as much as before. `MostPerOrder` in the settings changes this.
- **No crafting profit.** A station never pays more for an item than it costs to buy it, or to buy the ore for it and
  craft it with the best yield modules and reputation discounts. In Hard with assembler speed 3x or more nothing reaches
  that limit. `NoCraftingProfit=false` switches it off.
- **Prices by location.** Ores and ingots pay half where the planet has plenty, and double where they are
  scarce, but never more than in the normal game. The lists match the mod *Procedurally Generated Ore*.
  Where an ore is scarce, stations also sell very little of it, at twice the price.
- **Limited stock.** Everything a station sells runs out: ores, ingots, components, tools, weapons, ammo, bottles, food,
  gas and ships, also from mods. A full stock is half the most the normal game puts up for sale. What is left costs
  15%, 35% and 60% more once a quarter, half and three quarters are sold. Stock comes back as slowly as demand, hydrogen
  and oxygen in 6 hours, and a sold ship after 24 hours. A station restock does not refill it. A little hydrogen and
  oxygen is always back within ten minutes, so nobody gets stranded.
- **Prices follow the total trade.** The more of an item players bought at all stations together, the more it costs at
  every station: up to 50% more once half of it is gone, on top of the local prices above, and up to 10% for hydrogen and
  oxygen. The more players sold, the less every station pays, down to 30% less. One station alone moves prices only a
  little. It fades as stock and demand come back, and how fast they come back does not change. Ships are not affected.
- **Slower store updates.** New listings and missions appear every 30 minutes instead of 10. The mod changes the world's own
  setting, so it stays at 30 if you remove the mod. `StoreUpdateMinutes=0` leaves the world's setting alone.
- **More to sell.** Mining stations also buy iron, nickel, silicon and ice. Builder stations also buy
  iron, nickel, silicon and cobalt ingots. Ingots pay 25% more than the ore they came from.
- **Limited missions.** Mining stations offer 3 missions, builders 4, traders 5, others 3, and deep space
  stations at most 2. An accepted mission is replaced after 2 hours. Delivery missions use up the same
  demand as selling.
- **Pirates come after your cargo.** Courier missions (packages) and hauling missions (containers) can attract pirates on
  the way: 25% of low risk missions, 50% of medium and 75% of high risk ones, which can be attacked twice. The normal game
  has this too, but rarely and so late that most trips are over first. Attacks happen in space, more than 10 km from both
  stations, after 30 seconds to 4 minutes of flight there. The risk is shown when you accept, and a message appears when
  pirates arrive, 500 m away. Nobody is attacked while offline.
- **Rarer tough bounties.** The better a bounty target pays, the rarer it is. In Hard, a target that pays 5 times
  as much comes up 5 times less often.
- **Wreck auctions.** Four auctions run at the same time, at different stations around the players. One ends about
  every 45 minutes of play and a new one starts. About 245 things can come up, modded ones included: wrecks from
  the salvage missions, damaged ships that stations normally sell, damaged cargo ships and drifting ships, captured
  drones and pirate ships, or a crate of components. Damage is different every time. Up to two NPCs bid too, and they
  know what a ship is worth. Outbid players get their money back and a message. What you win appears at the station
  when you fly there. A player can have two at a time, counting highest bids and what is not picked up yet.
- **Special auctions.** About one in three is a bargain at half the usual starting price, a well kept ship that is hardly
  damaged, or a ship with a sealed cargo hold. The hold is empty 40% of the time, and rarely it is worth more than the ship.
- **Vrakro, the auction LCD app.** Players see and bid on auctions only on LCD screens. On any LCD, set *Content* to
  *Apps* and pick *Vrakro wreck auctions*. With empty hands, left click the sides of the screen for the previous or next
  auction, and the middle to bid. Click again to confirm. F still opens the panel's settings. Middle-click also works,
  and on a gamepad it is RB.
- **Station prices, on LCDs and in chat.** Look up which stations buy or sell an item, at what price, how much they still
  want or have, and how far away they are. On any LCD, set *Content* to *Apps* and pick *Station prices*. Click the sides for
  the previous or next page, *Next item* and *Open* to see the best stations for one item, and *Mark on HUD* to go there.
  Each further click marks the next station. At a station, where screens cannot be used, type `/prices`. All stations are
  listed except those that are hostile to you, also ones you have not visited. Prices are the ones in the store window, without
  ships. They refresh about once a minute while you look, and right away when you click.
- **Faction stocks, on LCDs.** Buy and sell shares of every faction that has stations. On any LCD, set *Content* to *Apps*
  and pick *Faction stocks*. Open a faction to see its price over 24 hours of play and what moved it, choose an amount, and
  click *Buy* or *Sell* twice. A share starts at 100 credits. Trading at a faction's stations raises its price, 1 credit for every
  200,000, up to 10 credits in 6 hours of play. Prices also move at random every 30 minutes of play, and news moves them more.
  On average that wins nothing, so shares pay off only if players work for the faction. Buying and selling cost 3% each, and
  a player can own 20,000 shares per faction. Below 20 credits a faction goes bankrupt and its shares are worthless.
  Factions that are hostile to you sell you no shares. Prices stand still while nobody is playing. Missions, jobs against
  a faction and rivals are built in, but nothing uses them until the faction missions are added.
- **Shipyards.** Each builder, military and pirate faction that has stations turns one in space and one on a planet
  into a shipyard. It has about 40 ships for sale at a time, more than twice as many as other stations: the ones other
  stations sell, cargo ships, drifting ships, drones and pirate ships, modded ones included. A ship nobody buys leaves
  after 8 hours of play and another takes its place, so in time every one comes up.
  The place of a ship that was bought stays empty for 24 hours of play, so buying ships drains a shipyard.
  Only ships that work at that location are sold. Prices follow the preset and include any cargo on board. Type
  `/shipyard` to find the nearest ones.

The preset's buy multiplier covers everything stations sell, including ships, which the game prices separately.

## Chat commands

- `/hardeconomy` shows the active preset.
- `/hardeconomy station` shows what the nearest station buys and how much demand is used up.
- `/hardeconomy stock` shows what the nearest station sells and how much of it is sold.
- `/hardeconomy report` shows counters that help to check that the mod works.
- `/prices` shows what the nearest station trades and which station has a better price. `/prices gold` compares all stations
  for matching items, `/prices mark 2` puts number 2 of that list on your HUD, and `/prices mark` removes the marker.
- `/shipyard` lists the three nearest shipyards and marks the first on your HUD, `/shipyard 2` marks the second.
- Admins only: `/shipyard here` makes the station you are at a shipyard, or stops it, `/shipyard restock` changes all its
  ships, `/shipyard report` shows counters.
- `/stocks` lists the share prices of all factions and what you own.
- Admins only, for testing: `/stocks move 10` moves prices as if 10 times 30 minutes passed, `/stocks help 1` and `/stocks harm 1`
  act like a mission for or against number 1 of the `/stocks` list.
- `/ambush` shows how likely pirates are, and whether something in the world keeps them away.
- Admins only: `/ambush now` sends pirates to you, `/ambush next` makes the next courier or hauling mission certain to be
  attacked soon after you leave, `/ambush report` shows counters.
- Admins only, for testing auctions: `/auction start` (add `bargain`, `kept` or `cargo` to choose), `/auction finish`
  (add a number or `all`), `/auction list`, `/auction wreck <number>`.

## Install

1. Copy the `HardEconomy` folder into `%AppData%\SpaceEngineers\Mods\`.
2. Add it to a world's mod list. Test on a copy of your save first.
3. Load the world and type `/hardeconomy` in chat to see what is active.

## Change the settings

Edit `HardEconomy.ini` inside the world's `Storage` folder, set `Preset=` to one of the names above,
then reload the world. The multipliers and `BountyRarity` at the top of that file are only used with `Preset=Custom`.
The amounts, recovery times, location lists and mission limits are in the same file, and each feature
can be switched off there. Auctions have their own file, `HardEconomyAuctions.ini`, so do shipyards, `HardEconomyShipyards.ini`, pirate
attacks, `HardEconomyAmbushes.ini`, and the stock market, `HardEconomyStocks.ini`.
A brand new world gets this file the second time it is loaded.

Component prices and the extra orders show up when a station restocks. Ore and ingot prices change right away.

## Multiplayer

Multiplayer needs the Workshop version, because joining players cannot download a mod from your
local Mods folder. For testing, publish it with friends-only visibility.

The host or dedicated server applies the settings for everyone, and anyone can type `/hardeconomy` to see what is active. Only whoever runs the server can change it.

## Known limits

- Pirates never attack cargo missions in a planet's gravity, and a short trip or a jump straight to the other station can be
  over before they come. They need Pirate PCU above 0 in the world settings. The game does not check for asteroids where
  they appear.
- Player-owned stores set their own prices and are not affected. Neither are store blocks on NPC ships and bases that
  are not economy stations.
- "Obtain and deliver" missions still pay the item's normal value; only their base reward is scaled.
- Search and repair missions have a distance, fuel or repair-cost part that is not scaled.
- Repair and grid storage fees are not changed.
- Mods that script their own shops may ignore these settings.
