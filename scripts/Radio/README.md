# Radio

Plays the game's music, and music from sound block mods, as stations with a playlist and a now-playing screen.

It can only play sounds the game already has. Internet radio and your own files don't work from a script; your own songs need a mod that adds them, and the radio then finds them by itself.

## Setup

1. Put a Sound Block or Jukebox and a Programmable Block on the same ship or base.
2. Put `[radio]` in the Sound Block's name. Several speakers work too. If a Jukebox is already playing its own list, stop it first.
3. Load the script and run `play`.
4. Optional: put `[radio]` in an LCD's name, or `[radio:2]` on a cockpit for its second screen, then run `scan`.

Range is set on the Sound Block itself.

## Commands

| Command | Effect |
|---|---|
| `play` `stop` `toggle` | Switch the radio |
| `next` `prev` | Change track |
| `station` | Next station |
| `station <name>` | A station by name |
| `vol +` `vol -` `vol <0-100>` | Volume |
| `shuffle` | Random order on or off |
| `end` | The track finished just now: remember its length and go on |
| `list` | Write the id of every available sound to Custom Data |
| `scan` | Reread Custom Data, speakers and LCDs |

## Stations

Stations are in the Programmable Block's Custom Data. Run `list` to see the sound ids, edit, then run `scan`.

```ini
[radio]
length=180

[station:Chill]
play=SomeSoundId, AnotherSoundId

[station:Everything]
play=*, !SoundBlock*

[tracks]
SomeSoundId=95, My Favorite Song
```

`*` stands for anything and `!` leaves sounds out. Under `[tracks]` is the length in seconds, and optionally a name to show.

## Good to know

- **Track lengths:** the game doesn't tell scripts when a track ends. Until you teach it a track's length with `end`, the radio waits 3 minutes (`length`), so there is silence after a short track, and a longer one is cut off. A `~` on the screen marks a length that isn't known yet.
- **Tracks longer than 3 minutes:** raise `length` and run `scan` first, so the track can play to its end before you run `end`.
- **Range:** a player who comes into range in the middle of a track hears the radio from the next track on.
