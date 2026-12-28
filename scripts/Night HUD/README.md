# Night HUD

Shows terrain and obstacles on a transparent LCD in front of the pilot, for flying in the dark. Cameras measure where the ground, rocks and ships are, and the LCD draws dots over the real places. It warns in time to brake.

> **It warns, it does not brake.** Cameras only see 45° around where they point, and a thin obstacle can slip between two scans. An oncoming ship gives only a few seconds: turn away.

## Setup

1. Load the script into its own Programmable Block, on the same grid as the cockpit.
2. Put a transparent LCD in front of the cockpit, with its front towards you, and put `[hud]` in its name.
3. Put **4 cameras** on the nose, facing forward. One works, but scans a quarter as often and often misses things that only clip a wing. Another one facing down helps for landing.
4. Sit in the cockpit, in first person. It starts by itself and stops when you leave the seat.

No transparent LCD? `[hud:2]` in a cockpit's name uses its second screen instead.

## Line it up (once)

By day over a planet, look straight ahead. The faint line should lie on the edge of the planet.

- Too high or low, or the dots don't sit on the ground: run `eye up` or `eye down` a few times. The other directions work the same way.
- Far off: try `glass near` or `glass mid`. This is which side of its block the glass is on.

## Reading it

| Symbol | Meaning |
|---|---|
| Dots | Ground, rock and ships. Red is within braking distance, yellow is getting close |
| Circle with wings | Where you are really going. Keep it off the dots |
| Long line, short bars | Level, and pitch in steps of 10° |
| Square | The thing you are about to hit |
| `CAUTION` | Something is in your path |
| `BRAKE` | Brake now and you still stop in time |
| `PULL UP` / `TURN AWAY` | Too late to stop, steer clear |
| `NO CAMERA SEES YOUR PATH` | You are moving where no camera points |

`TO STOP` counts only thrusters that are switched on, and assumes they have enough power or fuel. During a [Long Range Cruise](../Long%20Range%20Cruise/) the braking thrusters are off, so it shows `NO BRAKES` and warns early.

## Commands

| Command | Effect |
|---|---|
| `on` `off` `toggle` | Switch the HUD |
| `eye up` `down` `left` `right` `forward` `back` | Move the picture's viewpoint 5 cm |
| `eye reset` | Back to the default viewpoint |
| `glass near` `mid` `far` | Which side of its block the glass is on |
| `clear` | Forget the measured terrain |

Cameras with `[nohud]` in their name are left alone. Range, brightness and other settings are at the top of `Script.cs`.
