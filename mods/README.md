# Mods

One folder per mod, laid out the way the game expects:

```
mods/<ModName>/
  Data/                      .sbc definitions
  Data/Scripts/<ModName>/    C# code
  Models/                    .mwm
  Textures/                  .dds
  thumb.png                  Workshop picture
```

Only add the folders a mod needs. For testing, copy the mod folder to `%APPDATA%\SpaceEngineers\Mods`.

## Mods

| Mod | What it does | Status |
|---|---|---|
| [HardEconomy](HardEconomy/) | Makes NPC stations charge more and pay less, modded items included, and cuts mission payouts | Simulator only |
| [HardEconomyStationTest](HardEconomyStationTest/) | Throwaway test: can a script limit what an NPC station buys? | Simulator only |
