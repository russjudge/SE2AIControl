# Change log

What changed with each commit, newest first. Changes that are not in a commit yet are under "Not committed yet".
A commit can't contain its own id, so the newest entry gets its id with the next update of this file.

## Not committed yet

- Added this change log.

## 2026-12-24 - Add project files (`4dde9da`)

First version of the plugin.

- The AI Control block: one small-grid cell (0.25 m), with its own model (including damaged ones), icon and recipe.
- Its settings are on the terminal's Control page, and are kept in the save together with the recorded route.
- Follow: keeps between a minimum and a maximum range (10-500 m) of you or of another ship you own.
- Free Roam: records a route with GPS markers, toolbar slots, lights, landing gear, docking, undocking and firing, and
  plays it back.
- Follow or Free Roam with Defend or Offensive: reacts to threats, then goes back to what it was doing.
- Toolbar actions to start and stop recording and playback, and to set a GPS marker.
- `launch.cmd` to start the game with the plugin, and scripts to build, deploy and package it.
- The Blender and definition scripts that make the block, in `Art\`.
- README.

Fixed during testing, before this commit:

- The back of the block couldn't be attached to a grid. All six sides can now.
- A ship following you backed away when you walked up to it. The minimum range now only limits how near it flies by
  itself.
- Armed people on foot weren't treated as threats, so the ship neither moved in between nor fired its guns at them.
  People now count from 150 m, or from 250 m if they come closer or shoot. Guns hold fire while a friend, a wall or a
  friendly ship is in the way, and the status line says so.
- Quitting the game or leaving the world while the ship was flying left collision shapes behind, which the game
  reported as a crash on exit. They are now freed.
- An asteroid could be read after the game had unloaded it, which would also be reported as a crash on exit. It is now
  kept loaded while it is measured, and the look-ahead skips asteroids that have been unloaded.

## 2026-12-24 - Add .gitattributes (`f11fa0a`)

- Set up the repository.
