# Light Feather

Performance modes for Windows. One button turns on Smart Boost. From then on, when a game starts, Light Feather closes or holds back background apps the game does not need and pauses background services. About 20 seconds after the game closes, it puts its changes back and reopens the apps it closed, with the exceptions under [Getting back to normal](#getting-back-to-normal). The game's launch settings stay for its next launch.

Light Feather is a single small exe. It targets .NET Framework 4.8, which ships with Windows 11 and with Windows 10 from version 1903, and it brings no drivers of its own: it uses Windows and the graphics driver already installed.

## Install

Run `LightFeather-0.3.0-Setup.exe`. It shows what the PC supports, then installs Light Feather in `C:\Program Files\Light Feather` and adds it to the Start menu and to Windows' installed apps. By default it also starts Light Feather with Windows and opens it when it finishes. The checks cover Windows 10 1903 or later in 64 bits, .NET Framework 4.8, the graphics driver (NVIDIA for the digital vibrance, the frame rate cap and free sharpening), network priority, Wi-Fi and Dell G-Mode. Setup installs no drivers or runtimes: Light Feather needs nothing beyond Windows and the graphics driver.

**Start with Windows** starts Light Feather in the tray when you sign in, with its administrator rights and without a UAC prompt, so Smart Boost catches every game from the start. It is a scheduled task named "Light Feather", and **Start with Windows** on the Options tab turns it off or back on. Only an installed copy offers it. The task runs the exe with administrator rights, and in a folder you can write to, any program could put itself in the exe's place.

Running a newer setup updates Light Feather. It closes the running Light Feather the way the tray's **Quit** does, keeps your settings and game list, and puts Light Feather back in the tray if it was running.

To uninstall, use **Installed apps** in Windows' Settings, or run `Uninstall.exe` in the install folder. Light Feather first ends a boost that is on, takes back the launch settings and frame rate caps it gave your games, and removes its power plan and its start with Windows. Then its files go. Its settings, game list and log stay in `%ProgramData%\LightFeather` unless you tick **Also delete Light Feather's settings, game list and log**.

| Setup switch | Does |
| --- | --- |
| `/quiet` | No window and no questions. Exit code 0 when done, 1 when something failed, 2 when the PC is not supported or a switch is unknown, 1223 when administrator rights were refused |
| `/noautostart` | Does not start Light Feather with Windows |
| `/desktop` | Adds a desktop shortcut |
| `/run` | With `/quiet`: opens Light Feather when setup finishes |
| `/uninstall` | Uninstalls. With `/purge` it also deletes the settings, game list and log |
| `/log <file>` | Writes setup's log there instead of `%TEMP%\LightFeather-Setup.log` |
| `/check <file>` | Writes what the PC supports and exits, without installing or asking for administrator rights |

`LightFeather-0.3.0.zip` holds the same `LightFeather.exe`, to run from any folder without installing. It cannot start with Windows.

## Use it

1. Open Light Feather from the Start menu, or run `LightFeather.exe`. It asks for administrator rights, because stopping services and closing background apps needs them.
2. Look at the **Apps** tab. It lists the running apps, how much memory each holds and which ones a boost would close. Tick an app to keep it running.
3. Click **TURN ON SMART BOOST**. With **Ask before turning on** (on by default), Light Feather first lists what a boost will do and waits for your OK. The button then reads **SMART BOOST ON**, and the status line says "Smart Boost is on. Waiting for a game."
4. Start a game. Light Feather boosts it, and the status line shows "Boosting" with the game's name and the time the boost began. Below that, it lists how many processes it closed and held back, how many services it stopped, how much memory that freed and what it kept for the game. The boost ends 20 seconds after the game closes.

Click **SMART BOOST ON** to turn Smart Boost off. That also ends a boost that is on. A boost started from the tray while Smart Boost is off shows **BOOST ON**, and clicking it ends that boost. Smart Boost stays on between runs: the next time Light Feather starts, it waits for games again.

The Apps tab does not know which game you will play. A boost also keeps what that game needs, so it can close fewer apps than the tab shows.

The tray icon's menu has **Show Light Feather**, **Turn on Smart Boost** or **Turn off Smart Boost**, **Boost now, without waiting for a game** or **End the boost now**, and **Quit**. **Boost now** boosts the game that is running, or boosts without a game if none is. A boost started this way stays on after the game closes, until you end it.

Closing the window while Smart Boost is on, or during a boost, keeps Light Feather running. The tray icon or Ctrl+Alt+F11 brings the window back. Otherwise, closing the window quits. **Quit** ends Light Feather: a boost that is on stays on, but nothing blocks new background apps until Light Feather runs again.

A normal launch adds a Start menu shortcut, so typing "Light Feather" in Windows Search opens it. **Show in Windows Search** on the Options tab turns it off.

## How Smart Boost decides

**Finding the game.** Light Feather looks at new processes once a second and scores each one. Most points come from facts about the exe: a store's install record or library folder (Steam, Epic, GOG, Ubisoft, EA, Battle.net, Riot, Rockstar, Xbox), Windows' own game lists, engine and SDK files, emulators and anti-cheat. Live signals add more: Steam reporting the game as running, the launcher that started it, a full-screen window in front. At 60 points a program is a game. From 35 to 59 it counts after 10 seconds full screen in front, and only with at least 20 points of game evidence, so a full-screen window alone is not enough. Launchers, installers, crash reporters, anti-cheat and dedicated servers never count, and neither do browsers, video players, Office, code editors and creative apps. The boost ends 20 seconds after the game's last process closes, so a game that restarts within that time keeps its boost. `--detect` writes the scores and reasons for what is running.

**The rest.** With the default options, apps the game does not need are closed the way Windows Update closes apps before a restart. An app with a window is asked first, and one that says it cannot close stays open and is held back instead. Terminals and command-line jobs are held back rather than closed, so nothing running in them is cut off. During a game's boost, game stores that game does not use are held back too, except the EA app, Ubisoft Connect and GOG Galaxy, which stay for their overlays. During a Remote Desktop session, apps that would be closed are held back instead. Wallpaper Engine is paused with its own command; other live wallpapers are closed. Held back means efficiency mode (idle priority and EcoQoS), low memory priority and low disk priority. On CPUs with four or more cores, no efficiency cores and one last-level cache, held-back apps also share the last core, or the last two from 12 cores up. Game launchers get EcoQoS only, because a game inherits the launcher's priority. [What it keeps](#what-it-keeps) lists what a boost leaves open.

**The game itself.** The game runs at above-normal priority, and Windows does not power-throttle it. Light Feather never sets High: in FrameBench it won no more frames than above normal and made a stand-in for an app the game needs, such as voice chat, wait longer. A game with anti-cheat is never opened for changes. It gets above-normal priority from its next launch instead, through a setting Windows applies when it starts the game. If its exe name is too common to tie that setting to, such as game.exe or client.exe, it is not raised at all. On PCs with hybrid graphics, such as laptops with two GPUs, the game is set to the high-performance GPU from its next launch. DirectX 10 and 11 games get Windows' optimizations for windowed games from their next launch. Settings already made by you, Windows or other software are left alone. These launch settings stay between boosts until you turn off **Raise the game and tune its launch settings** or Smart Boost.

## Measured results

FrameBench, the benchmark in `bench/`, runs a fake game next to five background processes that act like browser tabs, an updater and a tray agent. With the game using half the CPU, they cut its 1% low from 158 to 95 fps. Light Feather's own code, run through `--bench-boost`, brought it to 162 fps, both when it closed them and when it only held them back. With the game using every CPU thread, the 1% low fell from 123 to 82 fps; closing brought it to 136 and holding back to 116.

These are medians of five 10-second runs on one laptop that was not idle at the time, and runs varied widely (the clean 1% low ranged from 76 to 151 fps in the second test). The fake game draws nothing, and CPUs with efficiency cores or two core dies were not tested. The runs used development builds from before this release.

On a real game, ULTRAKILL at its main menu with no frame cap (about 1,200 fps alone on the same laptop, limited by the CPU), the same kind of background load, started as an ordinary user, cut the frame rate to 591 to 1063 fps. Holding that load back and raising the game, with Light Feather's own code, gave 1040 to 1175 fps. Over four alternating pairs of 20-second windows, the average went from 892 to 1082 fps (+21%) and the 1% low from 409 to 517 fps (+26%), and every pair improved. Holding back cannot remove the load, since it still runs on its core. When the boost closed the same kind of load instead, as it closes ordinary apps, the game ran at 1217 and 1224 fps: 99% of the 1230 and 1232 it reached with nothing else running, so it had the PC to itself. A GPU-heavy app beside the game cost it 23% of its frames, and lowering that app's GPU priority won none of them back; closing it does. The crisp picture's colour and contrast cost nothing measurable: 1232 fps with them, 1226 without. Its sharpening runs only while it takes nothing: with the game held at 248 fps (1.5 times the screen's 165 Hz, the cap that goes with sharpening), ULTRAKILL ran 248 fps with a 1% low of 236 with the crisp picture and 238 without, and every screen refresh showed a new sharpened frame. Uncapped, and on a stand-in game that kept the graphics card 98% busy, sharpening held back and the game kept every frame; left to run there, it cost them 4% and 9% of their frames, most of it Windows' capture. G-Mode added nothing on this laptop. The CPU held 4.21 GHz at about 66 W with or without it, because the default mode never limited it. Details: `notes/smart-boost/bench/findings.md`.

On the network, an app uploading in the background made a stand-in online game lose 9 to 20% of its packets in every run, while its ping stayed the same. With that app's uploads capped, as a boost caps the apps it holds back, it lost none in four runs. A cap made during an upload took effect within a second. A real online game, DDNet, on an official server, lost 8 to 28% of its own pings during the upload and 2 to 4% with the upload capped, the same as with no upload. Its ping stayed at 64 ms throughout. Details: `notes/smart-boost/research/network.md`.

## What a boost does

Each step is a switch on the **Options** tab. Some labels still call a boost "gaming mode".

| Switch | What happens |
| --- | --- |
| Close background apps | Closes the apps the game does not need. Its launcher, anti-cheat, overlays, voice chat and anything playing audio stay, and so do apps ticked on the Apps tab. With this off, those apps stay open and are held back if the next switch is on. Apps on your Close list are closed either way, except during a Remote Desktop session |
| Hold back apps that stay open | Efficiency mode, low memory priority and low disk priority for background apps that are not closed. Apps you keep only get low memory priority |
| Raise the game and tune its launch settings | Above-normal priority for the game. From its next launch: the high-performance GPU on hybrid graphics, windowed-game optimizations for DirectX 10 and 11, and above-normal priority for a game with anti-cheat, unless its exe name is too common. Turning this off removes those launch settings |
| Crisp picture | Off by default. While the game is in front, its screen gets richer colour (NVIDIA digital vibrance) and more contrast in the mid-tones (a curve on top of the screen's gamma ramp). The display hardware applies both after the frame is drawn, so no frames are lost, and screenshots and recordings do not show them. **Sharpening**, on by default: AMD's CAS filter over a full-screen or borderless game, for sharper detail without halos. Windows' capture hands Light Feather each frame and a click-through window over the game shows it sharpened; nothing is loaded into the game. It runs only while it takes no frames from the game: while the game runs at up to 1.5 times the screen's refresh rate and the graphics card has room. A faster game is held at that rate from its next launch by NVIDIA's own frame rate limiter, in the game's driver profile; Light Feather takes it away again when sharpening, the crisp picture or Smart Boost is turned off. Each frame shows one screen refresh later (6 ms at 165 Hz), so sharpening has its own switch: turn it off for competitive shooters. When another window comes to the front, the screen goes back to normal. **Crisp picture strength**: Light is sharpening 30%, vibrance 60% and contrast +7%; Medium 50%, 70% and +12%; Strong 80%, 80% and +18%. Vibrance needs an NVIDIA GPU |
| Network priority for online games | Marks the game's network traffic as real-time (DSCP 46) with a Windows QoS policy, from the moment the game is boosted until it closes. Wi-Fi and routers with QoS send marked packets ahead of the home's other uploads. What the game downloads, and what other devices send, only the router can put in order: turn on its QoS or gaming priority for this PC. Apps held back during the boost share 1 Mbit/s of upload, at least 250 kbit/s each, so a cloud backup, a sync or a torrent on this PC cannot fill the upload the game shares; apps that are part of Windows, and hosts many apps share (WebView2, Java, Python, Node), are left alone. The first boost's log names the router's settings page and this PC's MAC and IP address, which is what the router's QoS asks for, and for routers it recognises (Huawei, TP-Link, ASUS, Netgear, FRITZ!Box and others), where their QoS setting is. Windows clears the policies at every restart, so they never outlive a crash for long |
| G-Mode during the boost | Dell G-series laptops only. Turns on G-Mode for the boost: higher CPU and GPU power limits and full fan speed, so the laptop keeps its clocks when it heats up. The mode from before comes back when the boost ends, unless you changed it meanwhile |
| Stop background services | Pauses the services left unticked on the Services tab, such as indexing, telemetry, updates and printing |
| Block anything new from starting | Runs the guard described below |
| Best power settings for this PC | Desktops: Light Feather's copy of Ultimate Performance, or High performance if that copy cannot be made, and the power mode at Best performance. If one of the two plans is on already, it stays and only the power mode is set. A desktop that offers only Balanced keeps it, with the power mode at Best performance. Laptops: Balanced with the power mode at Best performance, which leaves more power for the graphics chip. CPUs with two core dies: Balanced with the power mode left as it is, so Windows can keep the game on the faster core die |
| Remove the desktop wallpaper | Shows a plain background instead of the picture or slideshow |
| Turn off animations and transparency | Windows draws its own interface without effects |
| Windows Game Mode on, background recording off | Lets Windows prioritise the game and stops Game DVR |
| Free up memory when it runs low | If more than 65% of memory is in use when the boost starts, pages out held-back apps that use 196 MB or more. With more than 24 GB of memory: above 75%, and 512 MB or more. Needs **Hold back apps that stay open** |
| Close the Windows shell (extreme) | Off by default. Also closes the taskbar, Start menu and desktop. Ctrl+Alt+F11 shows Light Feather again |
| Force-close apps that do not exit | Off by default. Ends an app that still shows a window after it was asked to close, with any unsaved work |
| Reopen closed apps on exit | Starts the apps a boost closed when the boost ends |
| Ask before turning on | Shows what a boost will do and waits for your OK before Smart Boost turns on |
| Show in Windows Search | Keeps a Start menu shortcut, so typing "Light Feather" in Windows Search opens it |
| Start with Windows | Installed copies only. Starts Light Feather in the tray when you sign in, so Smart Boost catches every game without opening Light Feather first |

In a Remote Desktop session, the power plan, visual effects, wallpaper and shell are left as they are. With a screen reader running, the visual effects, wallpaper and shell are left alone, and with high contrast on, the visual effects and wallpaper.

During a boost, Light Feather also lowers its own priority to below normal and keeps the screen and the PC awake. It asks Windows to pause background Wi-Fi scans on connected adapters. That also stops roaming to a stronger access point until the boost ends. It measures the game's frame rate from DirectX 9 to 12 events, without touching the game. When the game closes or the boost ends, the Activity tab shows its average frame rate, 1% low and stutters, and `%ProgramData%\LightFeather\games.json` keeps the last 20 results for each game.

The Activity tab also gives tips that Light Feather does not act on: the laptop is on battery, a display runs 10 Hz or more below the highest refresh rate it offers at its current resolution, multiplane overlay is turned off, a gigabit network adapter links at 100 Mbps or less (usually the cable or the router's port), or another booster (Razer Cortex, Wise Game Booster, Process Lasso) is running.

## What it keeps

A boost never closes or slows Windows' own processes, Microsoft Defender or anything in another user's session. It also leaves alone software that must never be closed or slowed, when the boost starts and when that software starts later: screen readers and other assistive technology, input methods, password managers, remote-access and backup tools, and programs Windows protects or that run as administrator. Where every program runs as administrator (UAC turned off, or the built-in Administrator account), that last rule covers programs of other accounts, and programs whose file asks for administrator rights or whose name or description says setup, install, update or patch, as most installers and updaters do.

During a game's boost it keeps what that game needs: the game and everything it started, the program that started it, its store, every anti-cheat that runs, and a server on this PC that the game is connected to. It also keeps these when they run: the Steam and Epic overlays, the NVIDIA overlay, AMD Software, Overwolf and Xbox Game Bar; Discord, TeamSpeak and Mumble; OBS Studio, Streamlabs, XSplit and Medal; RivaTuner and MSI Afterburner; Lossless Scaling, Magpie and SteamVR. The EA app, Ubisoft Connect and GOG Galaxy stay too, because their overlays may sit inside the game. In every boost, apps playing or recording sound, apps using the microphone or camera, and a connected VPN stay.

It also keeps the software games and hardware rely on: launchers and frontends, Discord, anti-cheat, capture and tuning tools (OBS, MSI Afterburner, HWiNFO), controller tools, GPU and audio drivers, peripheral software (Logitech, Razer, SteelSeries, Corsair) and laptop control software (Armoury Crate, Alienware, Legion, Omen). With **Hold back apps that stay open** on, two exceptions are held back instead: Killer's control panel, which stays busy in the background, and, during a game's boost, the other game stores that game does not use. The full lists are in `src/Core/Defaults.cs` and `src/Smart/GameKnowledge.cs`.

For anything else, tick the app on the Apps tab, or use **Keep an app** or **Keep a folder**. Kept apps stay open; a boost only lowers their memory priority. Unticking an app that a built-in rule keeps puts it on your Close list, and a boost then closes it, even with **Close background apps** off. During a Remote Desktop session it stays open instead. The Close list wins over the built-in rules and over the overlay, voice, recording, scaling and VR apps kept for the game. It does not win over the rest of what a boost keeps. That includes the game, its launcher and store, anti-cheat, and the software in the first paragraph. It also includes apps playing or recording sound or using the microphone or camera, and a connected VPN.

## Services

The Services tab starts from a built-in list of 39 Windows and updater services that games do not need, such as search indexing, telemetry, Windows Update, printing and the Edge, Google and Adobe updaters. SysMain is not on the list. Windows needs SysMain to set up memory compression, and no test found so far shows that stopping it helps games. The tab also lists running services that are not part of Windows; those start ticked. Tick a service to keep it running.

Some services are never stopped and are not on the tab: audio, controllers, Xbox and Game Pass, laptop fan and performance control, NVIDIA and AMD driver helpers, Windows Hello and other sign-in services, BitLocker, and Windows' own repair and install services.

During a boost these keep running even if unticked: services the game or its store needs, anti-cheat services, the services of a connected VPN, the update services while Windows or an installer is installing something, and the print spooler while documents wait to print. So do the services of a virtual machine that is running, because stopping them ends the machine and what runs in it: WSL and Docker Desktop, Claude's Cowork, VMware, VirtualBox, Multipass, Google Play Games and Android emulators such as BlueStacks. With the guard on, they are stopped once the machine has been gone for about 30 seconds.

Some Windows services can be stopped by an administrator but only started by Windows itself. Light Feather leaves those alone, because it could not put them back on exit.

## The guard

Background apps come back. Updaters relaunch, and vendor agents restart each other. With **Block anything new from starting** on, a guard checks every two seconds during a boost. It watches apps when **Close background apps** is on, and services when **Stop background services** is on. It runs inside Light Feather, so it stops when you quit.

- An app that starts by itself gets eight seconds to show a window. If it shows none, the guard ends it.
- Anything you open is left alone. That means apps started from the desktop, Start menu, taskbar or Task Manager, and apps started by an app that is already running. An app on your Close list is the exception: it gets 1.5 seconds, whoever opened it.
- What the game needs is left alone too: what the game or its launcher starts, anti-cheat, and the apps kept for the game.
- So is the software a boost never closes (see [What it keeps](#what-it-keeps)), such as a backup tool, a password manager or an installer running as administrator, even when it starts by itself during the boost.
- A paused service that starts again is stopped again within 20 seconds, except the services a boost keeps running (see above).
- Something that comes back three times is left alone for the rest of the boost, so the guard does not fight it all evening.
- A held-back app that raises its own priority is held back again within 10 seconds, unless it is the app in front.
- An app opened from a held-back app, such as a browser opened from a link, starts with its low priority. If it shows a window within 30 seconds, it gets normal priority back.

The **Activity** tab logs each of these, with the name of the process that did the launching.

## Getting back to normal

Before a boost changes anything, Light Feather writes a record to `%ProgramData%\LightFeather\active.json`. Stopped services, held-back processes, the closed shell, a paused Wallpaper Engine and the apps to reopen are written down before each change. The old power plan and power mode, wallpaper, visual effects and registry values are saved as each step ends. Ending a boost reads that record, so Windows can be put back after a crash or a restart too.

Ending a boost puts back the held-back processes first, so apps respond again, then the shell, Wallpaper Engine, the power plan, the wallpaper and visual settings, and the services. With **Reopen closed apps on exit** on, closed apps are reopened last, without administrator rights. Apps are not reopened after you sign out or restart. Store apps, apps that ran from the temp folder and apps whose command line holds an `--accessToken` sign-in token are never reopened. Neither are apps the guard ended during the boost.

When Windows signs out or shuts down during a boost, Light Feather ends the boost before the session ends, and gives Windows the reason "Putting back the settings Light Feather changed for gaming." to show while it works. The power plan goes back first, the shell is not started again and closed apps are not reopened. Light Feather waits up to 20 seconds; a boost that has not ended by then keeps its record, so it can still be ended later. A cancelled shutdown keeps the boost.

The QoS policy and G-Mode are recorded in the same file and come back with the rest; Windows also drops the policy at every restart. The crisp picture's earlier vibrance and gamma ramp are written to `%ProgramData%\LightFeather\crisp.json` before they change, and put back when the game leaves the front, when the boost ends, or the next time Light Feather starts after a crash.

If Light Feather quits or crashes during a boost, the boost stays on. The next time Light Feather runs, it shows the boost and can end it. With Smart Boost on, a boost Smart Boost started ends about 25 seconds after Light Feather starts if its game is gone. A boost started by hand stays on until you end it. The Wi-Fi scan pause and the request that keeps the screen awake end with Light Feather, even after a crash, and come back when it runs again.

A damaged record, for example one cut short by a crash, is moved to `active.json.bad`, or to a dated name if that file exists already. The Activity tab then says what may need to be put back by hand. A record that cannot be opened, for example because another program has it open, is left as it is, and nothing is changed until it can be read. Once Light Feather has run as administrator, only administrators can change files in `%ProgramData%\LightFeather`. A record that a program without administrator rights could have written is moved to a name ending in `.untrusted` and never acted on.

A boost changes the wallpaper, visual effects, game settings and shell of the Windows account that started it. If another account ends the boost, those come back the next time Light Feather runs in the first account.

A game's launch settings are not part of the boost. Light Feather keeps what undoes them in `%ProgramData%\LightFeather\games.json`, and they stay until you turn off **Raise the game and tune its launch settings** or Smart Boost, or uninstall Light Feather.

If a boost changed the power mode while plugged in and ends on battery, the old power mode goes back the next time Light Feather sees the PC plugged in, and the other way round.

## Command line

| Switch | Does |
| --- | --- |
| `--enter` | Starts a boost without showing the window, for shortcuts. The boost is for the game running at that moment, if there is one |
| `--exit` | Ends the boost the same way |
| `--settings-only` | With `--enter`: that boost stops no services, leaves the shell, frees no memory and closes only apps on your Close list. Your other switches still apply, so with **Hold back apps that stay open** on, the other background apps are held back instead |
| `--dry-run [file]` | Writes what a boost would do now and changes nothing. Default file is `%ProgramData%\LightFeather\dry-run.txt`, or `%LOCALAPPDATA%\LightFeather\dry-run.txt` without administrator rights |
| `--detect [file]` | Writes the installed games Light Feather found and which running programs look like games, with the reasons. Default file is `%ProgramData%\LightFeather\detect.txt`, or `%LOCALAPPDATA%\LightFeather\detect.txt` without administrator rights |
| `--register` | Creates, repairs or removes the Start menu shortcut to match **Show in Windows Search**, and exits |
| `--tray` | Starts with only the tray icon showing, as start with Windows does. Exits if Light Feather is running already |
| `--autostart on\|off` | Turns start with Windows on or off, and exits. Only a copy in Program Files can turn it on |
| `--uninstall [--purge] [--out <file>]` | Puts back everything Light Feather changed and exits: a boost that is on, the games' launch settings and frame rate caps, its power plan, start with Windows and the Start menu shortcut. The uninstaller runs it before it removes the files. `--purge` also deletes `%ProgramData%\LightFeather`, and `--out` gets the report |
| `--frame-test [file]` | Development. Measures the frame rate of every program that shows frames for 20 seconds. Default file is `%ProgramData%\LightFeather\frame-test.txt`, or `%LOCALAPPDATA%\LightFeather\frame-test.txt` without administrator rights |
| `--bench-boost` | Development, for FrameBench. Closes or holds back only the processes listed after `--scope` and raises the one after `--game`. Writes no boost record; with `--state <file>` it writes what it changed there, and `--out <file>` gets its summary line |
| `--bench-undo --state <file>` | Development. Puts back what a `--bench-boost` with that state file changed, with the same undo a boost's end runs, so a test can switch the boost on and off while the game keeps running |
| `--crisp-test screens\|live --out <file> [--exe <path>] [--strength 1-3] [--sharpen] [--capped] [--state <file>] [--seconds N]` | Development. `screens` reports what each screen supports; `live` runs the crisp picture on a running game for N seconds and checks the screens are exactly as before afterwards. With `--sharpen` the sharpening's guard runs too; with administrator rights it reads the game's frame rate in a trace session of its own, so a `--frame-test` can run beside it. `--capped` tells the guard that the NVIDIA cap was in place when the game started; the cap the guard asks for is only reported. Without administrator rights, give `--state` a file of your own |
| `--sharpen-test --exe <path> --out <file> [--strength 1-3] [--seconds N] [--snapshot <dir>]` | Development. Sharpens the running game for N seconds, without the guard, and reports frames, GPU time and delay; `--snapshot` saves a frame before and after |
| `--frame-cap show\|cycle --exe <path> --out <file> [--hz N] [--release <file>] [--seconds N]` | Development. `show` reports the game's NVIDIA frame rate cap and what sharpening would set; `cycle` sets the cap as a boost would, for a screen of N Hz (the main screen's rate by default), with a game list of its own, and takes it away when the release file appears or after N seconds |
| `--net-test mark\|unmark\|cap\|uncap\|share\|clean\|list --out <file> [--exe <path>] [--exe2 <path>]` | Development, needs administrator rights. Makes, removes or lists the network priority's QoS policies for an exe: the game's mark, or the upload cap of an app held back; `share` caps two apps, then one, then none, to show the shared budget; `clean` removes every Light Feather policy |
| `--laptop-test read\|cycle --out <file> [--seconds N]` | Development. Reads the laptop's thermal mode; `cycle` (administrator rights) turns G-Mode on for N seconds and puts the earlier mode back |
| `--no-elevate` | Development. Opens the window without asking for administrator rights |
| `--shot <file> --page <apps\|services\|options\|activity>` | Development. Renders one page of the window to a PNG and exits |

If Light Feather is already running, `--enter` and `--exit` hand the request to it. Otherwise they make the change and exit, and the guard starts only when Light Feather next opens.

`--dry-run`, `--detect`, `--register`, `--bench-boost`, `--bench-undo`, `--no-elevate`, `--shot` and the tests (`--crisp-test`, `--sharpen-test`, `--frame-cap`, `--net-test`, `--laptop-test`) run without a UAC prompt. A test that needs administrator rights must be started from an elevated prompt; each report's first line says whether it had them. Without administrator rights, `--dry-run` and `--detect` write to `%LOCALAPPDATA%\LightFeather` unless you give a file, because once Light Feather has run as administrator, only administrators can write to its data folder.

## Build

Needs the .NET SDK. The project targets .NET Framework 4.8.

```
dotnet build -c Release
```

The exe is `bin\Release\LightFeather.exe`.

`tools\build-release.ps1` builds Light Feather, then the setup in `setup\`, which carries that exe, and writes `bin\LightFeather-<version>-Setup.exe` and `bin\LightFeather-<version>.zip` with their SHA-256. The version is `<Version>` in `LightFeather.csproj` and in `setup\LightFeatherSetup.csproj`, and the two must match.

`tools\make-icon.ps1` redraws `assets\feather.ico`.

## Limits

- Windows 10 and 11 only.
- Smart Boost watches for games only while Light Feather runs. **Start with Windows** keeps it running from sign-in, in installed copies.
- The exe and the setup are not signed with a code-signing certificate, so Windows SmartScreen can warn about them when they come from the internet.
- Smart Boost is the only mode so far. The header shows an AI mode that is not built yet.
- The window has no list for marking a program as a game, or as not a game. `--detect` shows the score and reasons for every running program that scored 20 points or more.
- Frame rates are measured for DirectX 9 to 12 games. Vulkan and OpenGL games that present through the driver get no summary.
- A game with anti-cheat is never opened for changes, so it runs at above-normal priority only from its next launch. With a common exe name, such as game.exe, it is not raised at all.
- Light Feather does not lift the hold when you switch to a held-back app during a boost. Tick an app on the Apps tab if you need it at full speed while playing.
- With **Force-close apps that do not exit** off, an app that still shows a window after it was asked to close stays open, with its unsaved work. An app that says it cannot close always stays open.
- Closing the Windows shell removes the taskbar and Start menu until the boost ends. Ctrl+Alt+F11 is the way back to the window.
- Network priority marks and caps only what this PC sends. It speeds nothing up on a network that is not busy, and whether the mark counts beyond Wi-Fi depends on the router. What the game downloads, and what other devices in the home send, only the router can order: Light Feather never changes the router and never touches other devices.
- The crisp picture's vibrance needs an NVIDIA GPU, and HDR mode ignores the contrast curve and turns sharpening off. Sharpening shows each frame one refresh later, ends variable refresh (G-Sync, FreeSync) while it is on, and needs the game full screen or borderless. It is held back on a game that keeps the graphics card busy, and on a game faster than 1.5 times the screen's refresh rate until the NVIDIA cap applies at the game's next launch; without NVIDIA graphics, such a game needs a frame rate cap of its own. A game whose frame rate Light Feather cannot read (Vulkan, OpenGL) is sharpened only with the NVIDIA cap. On screens faster than 60 Hz it needs Windows 11 24H2 or later.
- A kept app that works the GPU hard, such as a stream encoder, still costs the game frames: Windows' GPU priorities made no difference in testing, so only closing it helps.
- G-Mode is switched on Dell G-series laptops only. Other makers' modes (Alienware, Lenovo Legion, ASUS, HP Omen, MSI) are not done yet. In testing it gained no frames, because the laptop never hit its power or heat limits; it can only help a laptop that does, and it makes the fans loud.

## Code map

| File | What |
| --- | --- |
| `src/Program.cs` | Entry point, command-line switches, elevation |
| `src/Core/GamingMode.cs` | Starting, ending and dry-running a boost, step by step |
| `src/Core/Guard.cs` | The guard that blocks background starts during a boost |
| `src/Core/ProcessScanner.cs` | Lists processes and sorts them into close, keep and off-limits |
| `src/Core/Defaults.cs` | Built-in gaming apps and paths, and the service lists |
| `src/Core/Config.cs` | Settings, the boost record and the log |
| `src/Core/StartMenu.cs` | The Start menu shortcut |
| `src/Core/AutoStart.cs` | Start with Windows: the sign-in task that starts Light Feather in the tray |
| `src/Core/Native.cs` | Win32 declarations |
| `src/Smart/BoostController.cs` | Turns Smart Boost on and off, and starts and ends boosts one at a time |
| `src/Smart/GameDetector.cs` | Notices games starting and ending, and explains its scores for `--detect` |
| `src/Smart/GameLibrary.cs` | Reads the stores' install records and Windows' game lists |
| `src/Smart/GameKnowledge.cs` | Stores, anti-cheat, overlays, voice and recording apps, VPN clients |
| `src/Smart/GameNeeds.cs` | Works out what the running game needs kept |
| `src/Smart/InUse.cs` | Finds apps playing or recording sound, using the microphone or camera, or carrying a VPN |
| `src/Smart/Planner.cs` | Decides for each process: keep, close, hold back or pause |
| `src/Smart/Closer.cs` | Closes apps the way Windows Update does |
| `src/Smart/Throttle.cs` | Holds back background processes and raises the game |
| `src/Smart/SafetyNet.cs` | Software never to close or slow, and the protected data folder |
| `src/Smart/BoostSteps.cs` | The game list, start-up priority, Wallpaper Engine, keeping the screen awake, services a boost keeps |
| `src/Smart/VmHosts.cs` | Keeps the services of a running virtual machine: WSL, Docker, Cowork, VMware, VirtualBox and others |
| `src/Smart/GpuChoice.cs` | The high-performance GPU and windowed-game optimizations for a game's next launch |
| `src/Smart/WifiScan.cs` | Pauses background Wi-Fi scans during a boost |
| `src/Smart/CrispPicture.cs` | The crisp picture: vibrance and a contrast curve while the game is in front, and the watcher that runs the sharpening |
| `src/Smart/Sharpener.cs` | Sharpening: Windows' capture of the game's window, AMD CAS, and the click-through window over the game |
| `src/Smart/SharpenGuard.cs` | Lets the sharpening run only while it takes no frames: the game's frame rate and the graphics card's load |
| `src/Smart/FrameCap.cs` | The NVIDIA frame rate cap for a game too fast for free sharpening, from its next launch |
| `src/Smart/Nvapi.cs` | NVIDIA digital vibrance and driver profile settings through NVAPI |
| `src/Smart/NetPriority.cs` | Network priority: the QoS policy that marks the game's traffic, the upload caps of apps held back, and the router and slow-link tips |
| `src/Smart/LaptopMode.cs` | Dell G-Mode through the BIOS's AWCC WMI interface |
| `src/Smart/DevTest.cs` | `--crisp-test`, `--sharpen-test`, `--frame-cap`, `--net-test` and `--laptop-test` |
| `src/Smart/FrameMeter.cs` | Measures the game's frame rate from DirectX events |
| `src/Smart/Diagnostics.cs` | Tips about settings that cost games performance |
| `src/Smart/PeFile.cs` | Reads exe files: subsystem, imported DLLs and the manifest |
| `src/Smart/GameTypes.cs` | Shared types: library entries, game sessions, needs, the user's registry hive |
| `src/Smart/BenchBoost.cs` | `--bench-boost`, FrameBench's boost of its own processes |
| `src/Tweaks/AppCloser.cs` | Remembers closed apps and reopens them |
| `src/Tweaks/ServiceTweak.cs` | Pauses and restarts services |
| `src/Tweaks/PowerTweak.cs` | Power plan and power mode |
| `src/Tweaks/VisualTweak.cs` | Wallpaper, animations, transparency, game registry switches |
| `src/Tweaks/ShellTweak.cs` | The Windows shell, memory trimming, starting apps without admin rights |
| `src/UI/MainForm.cs` | The window and the tray menu |
| `src/UI/Theme.cs` | Colours, fonts and custom controls |
| `setup/Program.cs` | The setup's switches, elevation and exit codes |
| `setup/Installer.cs` | Install, update and uninstall: files, Windows' installed apps entry, shortcuts, closing and restarting Light Feather |
| `setup/Checks.cs` | What the PC supports, shown before installing |
| `setup/SetupForm.cs` | The setup's window |

## License

Free for personal and other non-commercial use under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). You may not sell it or use it for any commercial purpose.
