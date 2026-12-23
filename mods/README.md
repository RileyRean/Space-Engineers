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
| [HardEconomy](HardEconomy/) | Harsher NPC trading: worse prices, limited station demand, prices by planet, fewer and cheaper missions, and wreck auctions | Simulator only |
