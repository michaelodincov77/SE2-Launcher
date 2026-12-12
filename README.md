<img src="logo.png" width="96" align="right">

# SE2 Launcher

A small Windows launcher for joining a community **Space Engineers 2** test server.

Space Engineers 2 has no official dedicated servers yet. This project runs the game's own
built-in server mode and joins it with a small in-memory patch (loaded only when you start
the game through this launcher; a normal Steam launch is untouched).

## For players

1. Download `SE2Launcher.exe` from the [latest release](../../releases/latest) into an
   empty folder, e.g. `Documents\SE2-Launcher`.
2. Run it. It downloads the join patch automatically.
3. Enter the server address the server owner gave you, click **Join**.

You need:
- Space Engineers 2 on your own Steam account, Steam running.
- The .NET 9 Desktop Runtime (Windows offers it on first start if missing).
- Your Steam account on the server's whitelist (send the server owner your SteamID64).

The launcher checks for updates on start (and with **Check for updates**) and installs new
patch versions by itself. **Collect logs** zips your game logs to the Desktop for bug reports.

## What the patch does

- points the game's hidden "join dedicated server" mode at the server address,
- works around network-sync bugs in the unfinished server mode (skips or fixes bad data,
  splits large world downloads into pieces Steam can deliver),
- turns off automatic crash-report uploads to Keen (crash logs stay on your PC).

It uses [Harmony](https://github.com/pardeike/Harmony), the open-source patching library used
by most game mods. If the game crashes, its dialog mentions "0Harmony.dll"; that is the
game's generic warning for any patched game.

Not affiliated with or endorsed by Keen Software House.
