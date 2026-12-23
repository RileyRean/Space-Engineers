# Long Range Cruise

Flies far on planets for the least energy per kilometer. It measures drag and lift as it speeds up, then picks the most efficient speed.

> **While cruising, the braking thrusters are off.** If the Programmable Block is destroyed or loses power, they stay off. Keep a toolbar button that switches your thrusters on.

## Setup

1. Load the script into its own Programmable Block, on the same grid as the cockpit and thrusters.
2. Optional: put `[cruise]` in an LCD's name, or `[cruise:2]` on a cockpit for its second screen.
3. Sit in the cockpit, fly level, point where you want to go and run `on`.

Pressing S, switching dampeners off, leaving the seat or getting too close to the ground ends the cruise.

Thrusters with `[nocruise]` in their name are left alone. Other settings are at the top of `Script.cs`.

## Commands

| Command | Effect |
|---|---|
| `on` `off` `toggle` | Start or stop the cruise |
| `<number>` | Fixed speed in m/s, for example `80` |
| `auto` | Back to the most efficient speed |
| `sweep` | Measure again |
