# Hard Economy Station Test

A throwaway test mod. It finds out whether a script can limit what one NPC station buys, which the
planned demand system in [HardEconomy](../HardEconomy/) depends on. Do not publish it as a real mod.

**Simulator only**: compiled and tested against stand-in game classes, not yet confirmed in the game.

It takes one buy order at the nearest station, cuts it to a quarter of its amount at half price, and
checks every 5 seconds whether that still holds. If the game changes it, the script puts it back and says so.

## Test it

Use a **copy** of a save that has NPC stations. You need to be the host or an admin.

1. Copy the `HardEconomyStationTest` folder into `%AppData%\SpaceEngineers\Mods\` and add it to the world.
2. Go to an NPC station and type `/stationtest list`. It shows what the station buys.
3. Type `/stationtest start 1`, with the number of an item you can sell. Then open the store and check that
   the amount and price match the chat message.
4. Sell a few of that item. The amount should go down.
5. Wait for a restock (every 10 minutes by default) and check the store again.
6. Fly far away, wait for another restock, then come back and check again.
7. Save, reload the world, and check again.
8. Type `/stationtest report` for the results, and `/stationtest stop` to put the listing back to normal.

Stop the test before removing the mod.

## Commands

| Command | What it does | Who |
|---|---|---|
| `/stationtest list` | Shows what the nearest station buys | Everyone |
| `/stationtest start <number>` | Starts the test on that item | Admins |
| `/stationtest report` | Shows the results so far | Everyone |
| `/stationtest stop` | Ends the test and restores the listing | Admins |

Results also go to the game's log file, on lines starting with `[StationTest]`.

## Multiplayer

Joining players need the Workshop version, so test alone first, then upload it as friends-only.
With two players, both should see the same amount in the store after one of them sells.

## Not tested here

Delivery missions, and demand that slowly recovers. Those come after this test works.
