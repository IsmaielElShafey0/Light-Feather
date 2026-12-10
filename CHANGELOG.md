# Changelog

## 0.3.0 (2026-12-10)

### New

- **Setup and uninstaller.** `LightFeather-0.3.0-Setup.exe` shows what the PC supports, then installs Light Feather in Program Files and adds it to the Start menu and to Windows' installed apps. Light Feather needs no drivers or runtimes of its own. It runs on Windows 10 version 1903 or later, or Windows 11, in 64 bits, with the .NET Framework 4.8 that Windows includes, and uses the graphics driver already installed. A newer setup updates Light Feather, keeps its settings and game list, and puts it back in the tray if it was running. Uninstalling first puts back everything Light Feather changed: a boost that is on, the games' launch settings and frame rate caps, its power plan, and start with Windows. Then the files go. The settings stay unless you choose to delete them. `/quiet` and the other switches serve scripts.
- **Start with Windows.** Light Feather can start in the tray when you sign in, with its administrator rights and no UAC prompt, so Smart Boost catches every game without being opened first. It is on by default in the setup, and can be switched in Options. Only an installed copy offers it, because the task runs the exe with administrator rights.
- **Crisp picture.** While the game is in front, it gets richer colour (NVIDIA digital vibrance) and more contrast (a curve on the screen's gamma ramp). The display hardware applies both after each frame, so no frames are lost. **Sharpening** (AMD's CAS filter) works through Windows' own capture and a click-through window over the game. Nothing is loaded into the game, so anti-cheat has nothing to object to. There are three strengths.
- **Sharpening that costs no frames.** A guard lets the sharpening run only while the game runs at up to 1.5 times the screen's refresh rate and the graphics card has room. A faster game is held at that rate by NVIDIA's own frame rate limiter, from its next launch. Measured on ULTRAKILL held at 248 fps (165 Hz screen): 248 fps with a 1% low of 236 with the crisp picture, against 248 and 238 without it, and every screen refresh showed a new sharpened frame.
- **Network priority for online games.** A Windows QoS policy marks the game's traffic as real-time (DSCP 46). Apps held back during the boost share 1 Mbit/s of upload, at least 250 kbit/s each, so a backup, a sync or a torrent cannot fill the upload the game needs. Measured on DDNet: during a background upload, lost pings went from 8–28% down to 2–4%, the same as with no upload at all.
- **Router tip.** Recognises the home router's maker (Huawei fiber routers, for example) and shows how to turn on its QoS or gaming priority for this PC. Only the router can put the game's downloads, and other devices' traffic, in order.
- **Slow-link tip.** Says when a gigabit network adapter links at 100 Mbps or less, which usually means the cable or the router's port.
- **G-Mode on Dell G-series laptops** during the boost: higher power limits and full fan speed. The mode from before comes back afterwards.

### Changed

- Opening Light Feather from the Start menu while it runs in the tray shows its window, without a UAC prompt.
- Turning off "Raise the game" keeps the sharpening's frame rate caps: they belong to the crisp picture.
- The README's measured results now include real games. On ULTRAKILL against background load, a boost raised the average frame rate by 21% and the 1% low by 26%, and a boosted PC gave 99% of the frame rate of a clean one. DDNet covers the network side.

### For developers

- New switches: `--tray`, `--autostart on|off` and `--uninstall [--purge] [--out file]`.
- Tests: `--crisp-test`, `--sharpen-test`, `--frame-cap`, `--net-test`, `--laptop-test`, `--bench-undo`, and `--bench-boost --state/--out`.
- FrameBench modes: `online`, `ddnet`, `upload`, `gpugame`, `helper`, and `noise --kind gpu`.
- `setup\` is the setup's project; `tools\build-release.ps1` builds the app, the setup and the zip.

## 0.2.0 (2026-12-07, test build)

- **Smart Boost.** One click turns it on. Light Feather then watches for games, boosts each one as it starts, and puts Windows back about 20 seconds after it closes.
- **Game-aware.** It keeps what the game needs (launcher, anti-cheat, overlays, voice chat, anything playing audio) and closes or holds back the rest. Apps that ask to save stay open.
- **Holding back** uses efficiency mode and low memory and disk priority, for background apps that stay open.
- **Raising the game.** The game gets above-normal priority. From its next launch it also gets the high-performance GPU on hybrid graphics, windowed-game optimizations, and start-up priority for games with anti-cheat, without opening the game.
- Each game keeps a frame rate history. A guard blocks new background apps during a boost. Running virtual machines keep their services. Windows Search finds the app.

## 0.1.0

- First release: a gaming mode that closes background apps, stops services, switches Windows to its fastest settings, and puts everything back afterwards.
