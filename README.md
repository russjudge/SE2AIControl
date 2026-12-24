# AI Control Prototype

Space Engineers 2 prototype plugin. Adds a small block, AI Control, that flies the ship it is on: it follows you or
another of your ships, or flies a route you recorded, and it can defend itself or attack.

## Before you run it

This is a prototype plugin, not part of the game. A plugin is code that runs inside Space
Engineers 2 with the same access to your PC as any program you start, and it is not signed or
checked by anyone. Only run it if you trust the person who gave you this zip, and back up any
save you care about first.

## Try it

1. Unzip anywhere.
2. Double-click `launch.cmd`. It finds Space Engineers 2 through Steam and starts it with the plugin.
   If it can't find Steam, run `powershell -ExecutionPolicy Bypass -File find-game.ps1 -SteamDir "<folder containing steam.exe>"` once from that folder
   (in the source project the script is in `tools\`).
3. Load a world and put an AI Control block (one small-grid cell, 0.25 m) on a ship that has power, a gyroscope and
   thrusters in all six directions.
4. Open the ship's terminal, Control page, and pick the block in the list. Its settings are below the name and on/off switch.
5. Choose **Follow**, leave the seat and move away: the ship comes after you.

Prefer starting from Steam? Add this to the game's Launch Options instead:
`-plugins:"C:\full\path\to\SE2AIControl.dll"`

## What it does

- **Enable / disable**: the block's own on/off switch. It can go on a toolbar too.
- **Follow**: keeps between the minimum and maximum range (10-500 m each) of you or of another ship you own. Ships within
  100 m are offered; once chosen, one is followed anywhere. It waits while you sit at its own controls.
  When it follows you, it never backs away: the minimum range only limits how near it flies by itself.
- **Free Roam**: records a route and plays it back. GPS markers are set at regular intervals, by hand, or both.
  It also records toolbar slots, lights, landing gear, docking, undocking and firing. Playback starts at the beginning and
  does each action at its place, with the same waits. You may stay in the seat; your stick is off until it stops.
- **... and Defend**: on a threat, a following ship moves between it and what it follows, and shoots if it has weapons.
  A roaming ship shoots and gets away.
- **... and Offensive**: hunts the threat, or rams it without weapons or ammunition. While following, it never plans to
  go past its maximum range.
- When the threat is over it goes back to what it was doing, a route from where it was interrupted.
- Everything, the route included, is kept in the save.

A threat is an armed enemy grid, or an enemy on foot with a gun in hand, that is close, coming closer or firing nearby.
People count from 150 m, or from 250 m if they come closer or shoot. Guns hold fire while a friend, a wall or a
friendly ship is in the way; the status line says so.

### On a cockpit toolbar

Add the AI Control block to a toolbar slot and choose **Start / stop recording**, **Set GPS marker** or
**Start / stop playback**.

## Keys

None. Use toolbar slots.

## Known limits

- Prototype: single player only.
- Movement keys and dampeners aren't replayed key by key: the ship flies through the recorded markers by itself.
- Switching the whole ship's power on or off is not recorded.
- The game doesn't say who fired a shot, so any armed enemy nearby counts.
- A ship can't always get at people who stand under a roof or close to walls.
- Turrets choose their own targets; the block aims and fires fixed weapons.
- It doesn't undock or release landing gear in order to follow or fight; it says so instead.
- Where a recorded line passes very close to something, it creeps along that line at 2 m/s without looking for obstacles.
- One AI Control block flies a ship; others on it wait. Don't let another autopilot plugin fly it at the same time.
- After removing the plugin the blocks are gone from the world, and a route's GPS markers stay in your list.
- Built against Space Engineers 2 4.1.1.97 (Steam). A game update can break it.

## Logs

- Plugin: `%APPDATA%\SpaceEngineers2\AIControl\`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\` (search for "Plugin NOT loaded" if nothing happens)

## Third-party

Uses [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`), MIT licence - see
`0Harmony-LICENSE.txt`.

## Build from source

`run-game.ps1` builds, deploys a copy to `bin\Deploy` and launches the game.
`package.ps1` makes the shareable zip in `dist\`.
