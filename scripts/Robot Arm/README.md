# Robot Arm

A workshop arm in the style of Tony Stark's robots. It finds damage, reaches over, welds it, nods and goes back to its resting pose. It stays there until there is something to do.

It works with any mix of rotors, hinges and pistons. The script follows the joints from the welder back to the base, so there are no lengths or angles to enter.

## Blocks

| Block | Name | Needed for |
|---|---|---|
| Programmable Block | any | Runs the script. Sits on the grid the arm is bolted to, or on the hand next to the welder. On the hand, check that the status shows the right number of joints: it can't notice a joint that is upside down there. |
| 1 Advanced Rotor, 4 Hinges, 2 Pistons | any | The arm. At least 3 joints, 6 or 7 move best. |
| 1 Welder (more if they face the same way) | `[arm]` | The hand |
| Conveyors to a cargo container with components | any | Welding. Without components the arm gives up on a block. |
| Camera | `[arm]` | Optional: armor, ships that are not docked, projections |
| Sensor, detects ships and players | `[arm]` | Optional: scans a ship when it parks. Set `LookAtYou` to `true` to have the arm look at you as well |
| Sensor, detects players | `[arm-stop]` | Recommended: freezes the arm while someone is near. Welders hurt players. |
| Projector | `[arm]` | Optional: builds the projection. Needs the camera. |
| LCD panel | `[arm]` | Optional: status |

Example names: `Welder [arm]`, `Door Sensor [arm-stop]`.

## Build the arm

From the floor to the hand, each part placed on the head of the one before:

1. Advanced Rotor, flat on the floor: turns the whole arm
2. Hinge: shoulder
3. Piston: upper arm
4. Hinge: elbow
5. Piston: forearm
6. Hinge: wrist, up and down
7. Hinge turned 90 degrees: wrist, left and right
8. Welder, pointing away from the arm

- Shoulder, elbow and the first wrist hinge must bend in the same direction, like a finger.
- Every rotor, hinge and piston has its **base toward the floor** and its head toward the hand.
- One joint per part. Two pistons side by side pushing the same part don't work.
- Turn on **Share Inertia Tensor** on all joints and give rotors and hinges high torque.

Floor plans, one per block level:

![Floor plans for levels 0 to 18](floor-plans.png)

## Space needed

The arm above, on a large grid, works between about 15 and 45 m from its center. Closer than that it can't fold tightly enough. Keep the ring clear of walls and pillars and leave about 35 m of free height.

### Small grid

A simpler arm without pistons, using 3x3 parts so large components fit through: 3x3 Advanced Rotor, 3x3 Hinge (shoulder), 3 m of conveyor, 3x3 Hinge (elbow), 3 m of conveyor, 3x3 Hinge (wrist), Welder. In the simulator it worked between 7.5 and 15 m from its center.

## First start

1. Load the script. The arm does not move yet.
2. Pose the arm by hand with the joint sliders: folded up, elbow bent, clear of everything, hand pointing the way it will usually work. Set all velocities back to 0.
3. Run `sethome`, then `on`. Stand back and keep `stop` on a button.

## Commands

| Command | Effect |
|---|---|
| `on` `off` `toggle` | Switch automatic work. `off` finishes by going home. |
| `stop` | Freeze right now and switch off |
| `home` | Go to the resting pose |
| `sethome` | Save the current pose as the resting pose. Run `stop` first. |
| `scan` | Look around once with the camera, weld what it finds and go home |
| `armor` or `polish` | Go over all armor within reach on the base and on docked ships, then go home. Takes minutes on a bigger ship |
| `follow` | Weld the armor in front of you, wherever you go. Run it again to stop. See below |
| `reload` | Reread the blocks after rebuilding or a fault |

## What it can detect

| Target | How |
|---|---|
| Damaged machines, doors, cargo, thrusters and so on, on the base or a ship **docked with a connector** | Exactly, by itself |
| Armor of the base and of docked ships | The game shows scripts where armor is, but not whether it is damaged. After fixing a machine block the arm also goes over the armor within 2.5 m of it (`ArmorNear`). `armor` does all of it. Armor that is gone completely needs a projector. |
| Ships that are not docked | Not possible: the game does not show scripts their damage. The camera maps the surface and the arm goes over all of it. |
| Blocks that are gone completely | Only with a projector |

## Limits

- It keeps the hand off the hull, but does not know where walls, pillars or the ground are. Give it free space.
- The camera must see the front of the object, and the arm approaches from the camera's side. Mount it above and behind the arm.
- **Looking around:** with the `[arm]` camera next to the welder, facing the same way, `scan` makes the arm turn all the way around once and look for objects within reach. It never does this by itself, unless you set `LookEvery` to the seconds between rounds. The first joint must be a rotor. It goes over each object it finds, and again after five minutes (`LookAgain`), or sooner if it moves or comes back. That includes what stands on its own base, armor too, but not the floor itself (`LookAtBase`). The camera sees shapes, not damage, so undamaged objects get the same treatment.
- The hand sweeps a full circle at the height of the rest pose, so keep that circle free. In the simulator the small arm covered a test object completely; the large arm found objects but welded only about a third of them.
- Projections are built from the camera's side, slowly, a few blocks per scan. With the full arm above, the simulator finished only 18 of 20 blocks and touched some new ones.
- Before each job the script rehearses the move and skips sides it can't reach or where the arm would hit the base or a docked ship. Ships that are not docked are not part of that check.
- If it can't get home it stops and says so. After a power cut it carries on by itself.
- The arm goes at a damaged block straight on if it can, otherwise at a slant over one of its edges. That lets it reach blocks close to its base or under a roof. Under a low roof (2.5 m) the hand sometimes touched the roof in the simulator.
- Damaged blocks and objects lower than the floor the first joint stands on are ignored. If the arm stands on a pedestal, raise `Below` at the top of the script by the pedestal's height in meters.
- The status lists every rotor and hinge with its angle and limits, and says why a block can't be reached. `TOO NARROW` means the limits leave less than about 115° of movement: set hinges to -90° and 90°.
- If the rehearsal ends within a meter of a damaged block, the arm goes there anyway and sees if the welder reaches. The status counts the damaged machine blocks and why each is left alone.
- While resting, the arm welds whatever is right in front of the welder without moving: damaged machine blocks always, anything else if the camera is on the hand.
- If a rehearsal only grazes the base, the arm still makes a careful attempt at half speed, so it can touch the base there.
- Before moving, the arm checks the whole way there against the blocks of its base. If the direct way is blocked it goes by its rest pose, or straightens up, turns above the obstacle and comes down again.
- Things on another grid (a parked ship, rocks, you) are not known beforehand. If the arm bumps into one, it backs up, remembers the spot for five minutes and tries other ways round: folded differently, lifted differently or turning the other way. If the planned way home fails, it retraces the way it came. Only when it stays trapped for about two minutes does it stop.
- **Follow:** needs a sensor named `[arm]`, best placed on the platform and not on the arm. `follow` sets it up by itself: switched on, Detect Players, Owner and Friendly on, and at least 25 m range to every side (`SensorRange`, never makes a range smaller). The arm comes to you, keeps about 3 to 5 m away, looks at you and moves along when you walk. Stand about 3 to 5 m from the damage, face it and stand still: then it welds the armor in front of you, up to 6 m away (`FollowFar`). It leaves out everything closer than about 2.5 m to you (`KeepOff`), plans around you and freezes if you walk up to it. It does each spot once; run `follow` twice to do it again. While it follows, it doesn't repair machine blocks. Out of the sensor's sight, it goes home.
- **Work area:** the arm works only on what is on or above the grid it is bolted to, plus 1 m around it. The size is read from the grid, so it grows when you expand the foundation. The area is a rectangle around the whole grid. A foundation less than 6 m wide has no limit. Docked ships count even where they stick out over the edge. Set `OnlyFoundation` to `false` to work all around, for example on scanned ships that are parked beside it. Projections are built wherever they are.
- **Chairs, seats and other odd shapes:** the welder has to touch the real shape of a block, which can fill only part of its space. If a block doesn't get better, the arm slowly moves in closer, at most to the middle of the block, then a little to each side, then tries from another direction. It can push against the block while it does that. With no parts in the welder it goes through the same steps before it gives up, about half a minute per block.
- **Any angle:** when a block can't be reached straight on or at a slant, the arm looks for any pose that puts the welder on it without touching anything, and goes there.
- **Too close:** an arm with three hinges can't fold tight enough to touch some blocks within about 4 m of the first joint. The status says so. Move the work further away, or build a double elbow: two hinges right after each other in the middle of the arm, both bending the same way. The script finds the extra hinge by itself. In the simulator the double elbow reached every block of a docked ship next to the arm, except one buried in armor. Rest it well folded, or `scan` can look past things that stand close.
- **Folded resting pose:** the arm may rest fully folded with the welder pointing up. The script then finds a ready pose by itself, unfolds before it works and keeps the parts of the arm away from each other. In the simulator, a double elbow arm parked like this fixed 6 of 7 blocks on a docked ship in five positions; the seventh was buried in armor. From this pose `scan` often misses small objects. Damaged blocks on the base and on docked ships don't need `scan`.
- After two trips that don't get to a block, the arm leaves that block alone until you run `on` again.
- Speeds and distances are at the top of `Script.cs`. If the welder stops too far away, lower `Gap`.
