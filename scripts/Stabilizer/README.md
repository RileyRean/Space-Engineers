# Stabilizer

Holds a ship's attitude with its gyros. Works on vanilla, and detects Realistic Thrusters and Aerodynamic Physics by how the ship behaves.

## Setup

1. Put a cockpit or remote control, gyros and a Programmable Block on the same grid.
2. Load the script.
3. Optional: put `[stab]` in an LCD's name, or `[stab:2]` on a cockpit for its second screen, then run `scan`.

Gyros with `[nostab]` in their name are left alone. Other settings are at the top of `Script.cs`.

## Commands

| Command | Effect |
|---|---|
| `on` `off` `toggle` | Switch the script |
| `level` | Stay horizontal in gravity and hold the heading |
| `hold` | Keep the attitude you let go at |
| `scan` | Reread blocks and LCDs. Run it after rebuilding or loading cargo. |
