<p align="center"><img src="docs/apps.png" width="760" alt="Light Feather's Apps tab, listing what gaming mode will close"></p>

# Light Feather

Performance modes for Windows. One button closes the background apps and services a game does not need. The same button puts everything back.

Light Feather is a single 114 KB exe. It targets .NET Framework 4.8, which ships inside Windows 10 and 11, so there is nothing to install.

On the laptop in these screenshots, entering gaming mode took 3.7 seconds and raised free memory from 7.4 GB to 9.0 GB.

## Use it

1. Run `LightFeather.exe`. It asks for administrator rights, because stopping services and closing background apps needs them.
2. Look at the **Apps** tab. It lists every app that would close and how much memory each holds. Tick an app to keep it running.
3. Click **Enter gaming mode**. Click the same button again when you are done, and Windows goes back to how it was.

The first launch adds a Start menu shortcut, so typing "Light Feather" in Windows Search opens it.

## What gaming mode does

Each step is a switch on the **Options** tab.

<p align="center"><img src="docs/options.png" width="700" alt="The Options tab with a switch for each step"></p>

| Step | What happens |
| --- | --- |
| Close background apps | Ends every app that is not Windows itself, gaming-related, or ticked on the Apps tab |
| Stop background services | Pauses indexing, telemetry, updates, printing and the other services on the Services tab |
| Block anything new from starting | While gaming mode is on, ends apps that start by themselves and stops paused services that come back |
| Highest-performance power plan | Switches to Ultimate Performance, or High performance where that is missing |
| Remove the desktop wallpaper | Shows a plain background instead of the picture or slideshow |
| Turn off animations and transparency | Windows draws its own interface without effects |
| Windows Game Mode on, background recording off | Lets Windows prioritise the game and stops Game DVR |
| Free up memory | Pages out idle memory held by the processes that stay running |
| Close the Windows shell (extreme) | Also closes the taskbar, Start menu and desktop. Ctrl+Alt+F11 shows Light Feather again |
| Force-close apps that do not exit | Off by default. Apps asking to save are normally left open |
| Reopen closed apps on exit | Starts the apps gaming mode closed when you leave it |
| Ask before entering | Shows what will close and waits for your OK |

## What it keeps

Light Feather never closes Windows, Microsoft Defender or anything in another user's session.

It also keeps what a game needs without being told. That covers launchers (Steam, Epic, Battle.net, Riot, EA, Ubisoft, GOG, Xbox), Discord, anti-cheat (Vanguard, EasyAntiCheat, BattlEye, FACEIT), capture and tuning tools (OBS, MSI Afterburner, HWiNFO), GPU and audio drivers, peripheral software (Logitech, Razer, SteelSeries, Corsair) and laptop control software (Armoury Crate, Alienware, Legion, Omen). The full list is in `src/Core/Defaults.cs`.

For anything else, use **Keep an app** or **Keep a folder** on the Apps tab.

## Services

<p align="center"><img src="docs/services.png" width="700" alt="The Services tab"></p>

The Services tab starts from a built-in list of 40 Windows and updater services that games do not need, such as search indexing, telemetry, Windows Update, printing and the Edge, Google and Adobe updaters. It adds any running service that is not part of Windows. Tick a service to keep it running.

Some Windows services can be stopped by an administrator but only started by Windows itself. Light Feather leaves those alone, because it could not put them back on exit.

## The guard

Background apps come back. Updaters relaunch, and vendor agents restart each other. With **Block anything new from starting** on, a guard checks every two seconds while gaming mode is on.

- An app that starts by itself gets eight seconds to show a window. If it shows none, the guard ends it.
- Anything you open is left alone. That means apps started from the desktop, Start menu, taskbar or Task Manager, and apps started by an app that is already running.
- A paused service that starts again is stopped again.
- Something that comes back three times is left alone for the rest of the session, so the guard does not fight it all evening.

The **Activity** tab logs each of these, with the name of the process that did the launching.

<p align="center"><img src="docs/activity.png" width="700" alt="The Activity tab, showing blocked background apps and the restore steps"></p>

## Getting back to normal

Before it changes anything, Light Feather writes what it is about to change to `%ProgramData%\LightFeather\active.json`. The file holds the old power plan, the wallpaper, the registry values, the services it stopped and the apps it closed. Exit reads that file, so Windows can be put back after a crash or a restart too.

Exit restores the shell first, then the power plan and visual settings, then the services. The desktop looks normal while the services take their time.

## Command line

| Switch | Does |
| --- | --- |
| `--enter` | Turns gaming mode on without showing the window, for shortcuts |
| `--exit` | Turns it off the same way |
| `--settings-only` | With `--enter`, changes Windows settings only. No app is closed and no service stopped |
| `--dry-run [file]` | Writes what gaming mode would do and changes nothing. Default file is `%ProgramData%\LightFeather\dry-run.txt` |
| `--register` | Refreshes the Start menu shortcut and exits |
| `--no-elevate` | Development. Opens the window without asking for administrator rights |
| `--shot <file> --page <apps\|services\|options\|activity>` | Development. Renders one page of the window to a PNG and exits |

`--dry-run`, `--no-elevate` and `--shot` run without a UAC prompt. The screenshots in this README came from `--shot`.

## Build

Needs the .NET SDK. The project targets .NET Framework 4.8.

```
dotnet build -c Release
```

The exe is `bin\Release\LightFeather.exe`.

`tools\make-icon.ps1` redraws `assets\feather.ico`.

## Limits

- Windows 10 and 11 only.
- Gaming mode is the only mode so far. The header shows an AI mode that is not built yet.
- A closed app loses unsaved work only if **Force-close apps that do not exit** is on. With it off, an app that asks to save stays open.
- Closing the Windows shell removes the taskbar and Start menu until you exit. Ctrl+Alt+F11 is the way back to the window.

## Code map

| File | What |
| --- | --- |
| `src/Program.cs` | Entry point, command-line switches, elevation |
| `src/Core/GamingMode.cs` | Enter, exit and dry run, in order |
| `src/Core/Guard.cs` | The watcher that blocks background starts while gaming mode is on |
| `src/Core/ProcessScanner.cs` | Lists processes and decides which close, stay or are off-limits |
| `src/Core/Defaults.cs` | Built-in gaming apps, paths and the service list |
| `src/Core/Config.cs` | Settings and the snapshot file |
| `src/Core/StartMenu.cs` | The Start menu shortcut |
| `src/Core/Native.cs` | Win32 declarations |
| `src/Tweaks/AppCloser.cs` | Closes background apps and reopens them |
| `src/Tweaks/ServiceTweak.cs` | Pauses and restarts services |
| `src/Tweaks/PowerTweak.cs` | Power plan |
| `src/Tweaks/VisualTweak.cs` | Wallpaper, animations, transparency, game registry switches |
| `src/Tweaks/ShellTweak.cs` | The Windows shell and memory trimming |
| `src/UI/MainForm.cs` | The window |
| `src/UI/Theme.cs` | Colours, fonts and custom controls |

## License

Free for personal and other non-commercial use under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). You may not sell it or use it for any commercial purpose.
