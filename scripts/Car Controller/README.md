# Car Controller

Makes a wheeled vehicle drive like a real car.

## Setup

1. Load the script into a Programmable Block on the car and run it once. It writes its settings to the block's Custom Data.
2. Add tags to block names, for example `Cockpit [Car]`. Wheels and gyroscopes are found automatically.
3. If you use cameras, mount them high, facing straight ahead and straight back. A low camera cannot see into holes.
4. Stop on level ground so the cameras can calibrate.
5. Run `gyrotest yaw`. The car should turn left.

After editing Custom Data, recompile the script.

| Tag | Block |
|---|---|
| `[Car]` | Cockpit or remote control |
| `[CamF]` `[CamR]` | Front and rear camera |
| `[Dash]` `[Terrain]` | LCDs for the dashboard and ground profile |
| `[Head]` `[High]` `[Tail]` `[Brake]` `[Rev]` `[Int]` | Lights |
| `[SigL]` `[SigR]` | Turn signals |
| `[Horn]` `[Door]` | Sound block, doors |
| `[Engine]` | Extra blocks switched with the ignition (power sources are never switched off) |
| `[Fuel]` | Hydrogen tanks for the fuel gauge |
| `[Sun]` | Solar panel for automatic headlights |

## Commands

| Command | Effect |
|---|---|
| `ign [on\|off]` | Ignition |
| `p` `r` `n` `d` | Park, reverse, neutral, drive |
| `gear up\|down\|auto\|<1-6>` | Gearbox |
| `cruise [kmh]`, `limit <kmh\|0>` | Cruise control, speed limiter |
| `hold` | Hill hold |
| `abs` `tc` `esc` `hole` + `[on\|off]` | Driver assists |
| `hole cautious\|normal` | Brake before crests, or only warn there |
| `lights [auto\|off\|low\|high]`, `left`, `right`, `hazard`, `horn` | Lights and horn |
| `lock`, `unlock` | Doors |
| `ride low\|normal\|high`, `susp comfort\|sport` | Suspension |
| `trip` | Reset the trip meter |
| `camcal` | Recalibrate the cameras |
| `gyrotest yaw\|pitch\|roll` | Check gyro directions |
| `setup` | Rescan blocks |
| `help` | List commands |

Hole detection has limits: in simulation the car did not stop before a pit at 80 km/h. Try it slowly first.
