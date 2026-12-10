# Background noise and how to neutralize it

This note covers what steals performance in the background on Windows 10 and 11 gaming PCs, and the least destructive way to stop each source. It is research for the Smart Boost update.

Memory priority, IO priority, working-set trimming, SysMain, Windows Search and Defender internals are in `memory-storage-io.md` in this folder. I point there instead of repeating it.

I changed nothing on this machine. The machine facts come from read-only queries run without elevation, so details about session 0 processes are partial. The web search budget ran out near the end of the research. Claims I could not check are marked "not verified" and collected under open questions.

## Bottom line

1. Idle background software costs close to nothing in frame rate. The measured studies agree.
   - TechSpot ran a Discord voice call plus a 1080p YouTube stream next to games on a Ryzen 5 5600 with an RX 6950 XT. The two apps averaged 4% of the CPU. The worst result was a 10% drop in 1% lows in two CPU-bound games at 1080p medium. At 1440p the loss was 5% or less, and several games lost nothing.
   - LTT Labs ran the WinUtil debloat in November 2026. Idle RAM fell 15 to 24%. Average FPS and 1% lows did not change on a Ryzen 7 1800X and moved by 2 FPS at most on a 9800X3D. They left "Services - Set to Manual" unticked, so this tested telemetry and app removal, not service stopping.
   - GameStar's game booster test found about 5% at best, and Smart Game Booster caused constant stutter in two games. gHacks found no significant gain back in 2015.
2. So Smart Boost should not sell background cleanup as an FPS feature. It can honestly promise more free RAM, which matters on 8 and 16 GB machines, and protection from the few things that do hurt. Those are an update installing, a sync client uploading, background recording, a live wallpaper drawing on a second screen, a browser playing video, a vendor agent with a CPU bug, and Wi-Fi background scans.
3. Measure before acting. One `NtQuerySystemInformation` call returns CPU time, IO counts and thread states for every process without opening a single handle. Sample it for 3 to 5 seconds before the boost and every few seconds during the game. Throttle only processes that do measurable work. An idle process has nothing to give back, and every action carries some risk.
4. Use the gentlest treatment that works, in this order.
   1. Leave it alone.
   2. Efficiency mode, which is EcoQoS plus idle CPU priority, together with very low IO and memory priority.
   3. The app's own pause control, such as Wallpaper Engine's `-control stop`.
   4. A polite close with the session-end messages that Restart Manager uses.
   5. Terminate, for windowless agents and updaters only.
   6. Service stop, only from the curated list of services Light Feather can restart.
5. Never suspend processes in the user's session. A suspended process that owns a top-level window blocks every broadcast `SendMessage`, and that includes the `SPIF_SENDCHANGE` broadcasts in Light Feather's own `VisualTweak`. It also stalls DDE, gets ghosted as "Not Responding" after 5 seconds, can block the clipboard, and can freeze a game that calls a suspended RGB SDK server. If Light Feather crashes, the process stays frozen. Grade harmful.
6. Job object CPU caps work, but they make a poor default. A process can never leave a job. Children inherit the job, so a capped launcher means a capped game. A job cannot span sessions, so services in session 0 are out of reach. The job's name disappears when its last handle closes, so after a Light Feather crash nothing can find the job to lift the cap. Keep it as an opt-in for one named hog at most.
7. Never throttle, close or suspend a process that plays audio, captures a microphone, carries voice chat, draws an in-game overlay, handles input or macros, or controls fans and performance modes. On this laptop the last group is Dell TechHub, its AWCC sub-agents and OCControl.Service.
8. Today's rules have three gaps on this machine.
   - `\steamapps\` in `Defaults.GamingPaths` keeps Wallpaper Engine, because it installs under steamapps\common.
   - `\killer` and `\rivetnetworks` keep Killer.exe, the busiest background process on this laptop.
   - `ServiceTweak.IsPartOfWindows` treats any ImagePath under \Windows\ as Windows. The Killer, Nahimic and Wallpaper Engine services all install into System32, so they never appear as candidates.
9. New cheap wins worth shipping.
   - A display-required power request for the length of the boost. The screen stays on with a controller, and the PC is less likely to look idle to Task Scheduler and Defender.
   - Wi-Fi background scans off through `WlanSetInterface` while the boost is on.
   - Wallpaper Engine stopped through its own command line.
   - An audio-session check so nothing audible or recording gets throttled or closed.
10. Placebo to drop or stop advertising. Closing apps to fix timer resolution, removing a static wallpaper for speed, blanket working-set trimming, and stopping idle services for FPS.

## Measured evidence

| Source | Setup | Result | What it means here |
| --- | --- | --- | --- |
| TechSpot, 2022 | Ryzen 5 5600 and Ryzen 7 5700X, RX 6950 XT, Discord call with voice processing plus 1080p YouTube | The apps used 4% CPU on average, spikes to 9%. 1% lows fell up to 10% in ACC and Halo Infinite at 1080p medium, 0 to 5% elsewhere and at 1440p. Discord screen share used about 11% of the CPU. | Light apps matter only when CPU-bound. GPU-bound play loses nothing. |
| LTT Labs, November 2026 | WinUtil debloat on a 9800X3D and a 1800X | Idle RAM down 15% and 24%. Four games unchanged on the 1800X, at most 2 FPS either way on the 9800X3D. Productivity within 1%. | Removing telemetry and bloat frees RAM, not frames. |
| LTT Labs, August 2026 | Recording while gaming | Game Bar about 1 FPS, Steam recording 3 to 5%, ShadowPlay about 3%, ReLive 4 to 7%, OBS 5 to 19%, Streamlabs 11 to 20% | Recording is the largest measured background cost. Light Feather already turns off Game DVR background recording. |
| GameStar | Razer Cortex, Smart Game Booster and other free boosters | About 5% at best. Smart Game Booster caused persistent stutter in RDR2 and Metro Exodus. | One-click boosters mostly do nothing and sometimes harm. |
| gHacks, 2015 | Several boosters on a fast PC | No significant gain, some small losses | Same |
| How-To Geek, syndicated on Yahoo | SignalRGB on and off in several games | Worse 0.2% and 1% lows and more uneven frame times with SignalRGB on | One author, short runs. Weak, but it points at RGB sync apps. |
| PC Gamer | The claim that Discord's process priorities hurt esports games | The article's summary line says the author found no serious problem. I only got the page metadata. | Leave Discord's priorities alone. |
| Microsoft, Task Manager team | Efficiency mode under a synthetic full-CPU load | Foreground responsiveness 14% to 76% better | Efficiency mode helps when a background process is busy. It says nothing about games directly. |
| Microsoft, `SetSocketMediaStreamingMode` docs | Wi-Fi driver background scans | Each scan can open a gap of 100 ms or more | Network hitches on Wi-Fi, not frame drops |

## Facts from the dev machine

| Item | Finding |
| --- | --- |
| Killer.exe | Busiest background process. 993 CPU-seconds in 7.3 hours of uptime, 3.8% of one core on average. It is a packaged app under WindowsApps\RivetNetworks.KillerControlCenter. Kept by the `\rivetnetworks` and `\killer` fragments. |
| Killer services | Killer Analytics Service, Killer Network Service and Killer Provider Data Helper Service run from C:\Windows\System32\drivers\RivetNetworks\Killer. `IsPartOfWindows` hides all three. |
| audiodg.exe | 8.8% of one core on average. NahimicService is installed, so this is most likely audio enhancement work inside audiodg. |
| Dell TechHub | The DellTechHub service runs Dell.TechHub.exe 1.8.33. It hosts the AWCC 6.14.2 sub-agents and OCControl.Service.exe, which held 606 MB, through AWPerformance.SCSubAgent. AWCC.UCSubAgent used 1.7%, GameEyeApp 0.6% and AlienFXSubAgent 0.6% of one core. |
| Other Dell services | SupportAssistAgent at about 286 MB, Dell SupportAssist Remediation, Dell Digital Delivery Services and DellClientManagementService. All Automatic and running. |
| Razer | Chroma SDK Server, Chroma SDK Service, Chroma Stream Server, Game Manager Service 3 and CortexLauncherService. Razer Cortex is installed. |
| Other boosters | GearUP is installed as well as Razer Cortex. Two boosters plus Light Feather can fight over the same settings. |
| Wallpaper Engine | Wallpaper Engine Service runs from System32\wallpaperservice64.exe. The program lives under steamapps\common\wallpaper_engine. Its settings say keep running when another app has focus, pause on fullscreen, pause on maximized. wallpaper64.exe was not running at the last check. |
| Xbox | XblAuthManager, XblGameSave, XboxGipSvc and XboxNetApiSvc are Disabled. GamingServices is not installed. |
| SysMain, WSearch | Stopped and Disabled, per `memory-storage-io.md`. |
| Defender | ScanAvgCPULoadFactor 50, ScanOnlyIfIdleEnabled True, DisableCpuThrottleOnIdleScans True, daily scan at 02:00, EnableLowCpuPriority False. These are the defaults. |
| Task Scheduler | 38 maintenance tasks and 14 idle-trigger tasks are enabled. The Schedule\Maintenance key has no values, so Automatic Maintenance is on. |
| WaaSMedicSvc | Its security descriptor lets Administrators stop and start it on this build. |
| Office | ClickToRunSvc is running, Automatic. |
| Shell and WebView2 | Six msedgewebview2.exe processes. WidgetService.exe runs from WindowsApps, SearchHost.exe from SystemApps. |
| Other | Google Play Games Services is running, Automatic. |
| Light Feather build | AnyCPU with Prefer32Bit false, so it runs 64-bit and the x64 layouts below apply. |

## Noise sources

### Windows Update and its helpers

wuauserv downloads and installs updates. UsoSvc, the Update Orchestrator, schedules scans, downloads, installs and restarts. DoSvc, Delivery Optimization, downloads update content and by default shares it with peers, which uses upload bandwidth. BITS carries background downloads for Windows Update and many third-party updaters. WaaSMedicSvc repairs these services when something breaks them.

The cost comes in bursts. A download competes for bandwidth. The install phase runs TiWorker.exe under TrustedInstaller and hits CPU and disk hard. Microsoft's Game Mode help text says Game Mode stops Windows Update from installing drivers and from sending restart notifications. The support page returned 404 during research, so that wording comes from third-party copies.

BITS uses only idle bandwidth, measured at the internet gateway device when it can query one and at the network card otherwise. When it can only see the network card, it cannot see a congested upstream link, so it can still fill a slow DSL line and raise ping.

Delivery Optimization has bandwidth policies. `DOPercentageMaxBackgroundBandwidth` takes a percentage and needs 1803 or later. `DOMaxBackgroundDownloadBandwidth` takes KB/s and needs 2004 or later. The default of 0 means dynamic. `DODownloadMode` 0 means HTTP only with no peering. Bypass mode 100 is deprecated in Windows 11.

Treatment
- Keep Game Mode on. Light Feather already does.
- Stop wuauserv, UsoSvc, DoSvc and BITS for the session. All four are in the curated list. Stopping wuauserv mid-download is safe, because the job resumes later.
- Never stop TrustedInstaller or kill TiWorker.exe. Interrupting servicing can leave pending operations behind.
- Never stop or disable WaaSMedicSvc. Its only job is repair, so stopping it buys nothing, and on many builds administrators cannot stop it anyway.
- If the user keeps updates running, a temporary `DOMaxBackgroundDownloadBandwidth` cap is the gentle alternative. I could not confirm that Delivery Optimization reads it mid-download. Grade weak.

### Search, SysMain, telemetry and diagnostics

- WSearch backs off while the user is active. Stopping it saves some RAM and avoids index work after big file changes such as a game patch. The FPS effect is close to zero. See `memory-storage-io.md` section 9.
- SysMain should stay running. `memory-storage-io.md` section 7 says to take it off the default stop list.
- DiagTrack uploads small amounts and uses little CPU. Stopping it for a session is harmless and nearly worthless.
- CompatTelRunner.exe is the Microsoft Compatibility Appraiser task under \Microsoft\Windows\Application Experience\. Community reports describe CPU and disk at up to 100% for up to 20 minutes, mostly after boot or after wake when it catches up on a missed run. I found no Microsoft documentation of its schedule. It lives under System32, so Light Feather's Protected rule already keeps it from being killed. Task Scheduler starts tasks at priority level 7 by default, which maps to below-normal CPU priority, so it already yields to a game. If the noise meter sees it busy during a boost, apply EcoQoS. Do not disable the task.
- DPS hosts SRUM, the System Resource Usage Monitor, which records per-app CPU, network and energy use into C:\Windows\System32\sru\SRUDB.dat. It is normally light. One Microsoft Q&A thread reports 6 MB/s of constant writes, which reads like a bug. Stopping DPS for a session pauses SRUM and the built-in troubleshooters. Low value, low risk. Its write interval is not verified.
- WerSvc and PcaSvc idle unless something crashes. With WerSvc stopped, a game crash during the session produces no Windows Error Reporting data.

### Print Spooler and other idle services

Spooler, Fax, stisvc, MapsBroker, lfsvc, RetailDemo, WMPNetworkSvc, RemoteRegistry, TrkWks, WalletService and the contact and calendar services in the curated list sit idle in normal use. Stopping them frees a little RAM. They do not change frame rate. Keep the option, do not promise FPS, and remember that restarting them on exit costs a few seconds of CPU at a time the user is back on the desktop.

### Xbox and gaming services

GamingServices, GamingServicesNet, XblAuthManager, XblGameSave, XboxNetApiSvc, XboxGipSvc, GameInputSvc and BcastDVRUserService handle sign-in, cloud saves, multiplayer networking, controller accessories, the GameInput API and Game Bar capture. A boost must never stop them. Light Feather's lists do not include them, and they live under System32, so `ServiceTweak` never offers them.

This machine has the opposite problem. An earlier debloat disabled four of them, and Gaming Services is not installed. Smart Boost should notice when the game is a Game Pass or GDK title, for example by a MicrosoftGame.config next to the exe or an install under XboxGames or WindowsApps, and warn when these services are Disabled. It should only warn. The user disabled them on purpose. Not verified against Microsoft documentation, because the search budget ran out. The service roles above are the standard Windows service descriptions.

### Scheduled tasks and Automatic Maintenance

Microsoft's Task Scheduler documentation says maintenance tasks run only while the machine is idle and on AC power. If the user is active, the system defers maintenance, and it suspends a running maintenance task when the user returns. Tasks marked critical are not suspended. A task that misses its deadline extends the maintenance window.

Idle detection on Windows 8 and later works like this. Task Scheduler asks the power subsystem about user presence. The user counts as absent after 4 minutes without keyboard or mouse input. The CPU and IO thresholds are 80%. The Windows 7 text adds that an app holding `ES_DISPLAY_REQUIRED` keeps the system from counting as idle. The Windows 8 text does not repeat that.

The gap is controller-only play. `GetLastInputInfo` tracks keyboard and mouse only. Forum and bug reports conflict on whether gamepad input resets the idle timer on Windows. A game that loads 2 to 4 threads on a 16-thread CPU can leave the CPU more than 80% idle. So during a long controller session the PC may look idle, and idle tasks and maintenance can start. That includes Defender's scheduled scan. With ScanOnlyIfIdleEnabled and DisableCpuThrottleOnIdleScans both on, which is the default and is this machine's setting, Microsoft documents that ScanAvgCPULoadFactor is ignored and idle scans run without a CPU throttle.

Treatment
- Hold a display-required and system-required request for the whole boost. It is free, Windows drops it when the thread or process ends, and it stops the screen from dimming during controller play. Whether it also blocks maintenance on Windows 10 and 11 is documented only for Windows 7. Grade moderate for keeping the display on, weak for blocking maintenance.
- Optionally set `MaintenanceDisabled` to 1 during the boost and restore it on exit. Only third parties such as Winaero and Windows Central document it. I do not know whether it stops a maintenance run already in progress. Grade weak, opt-in.
- Do not disable scheduled tasks. That is persistent, breaks updates and cleanup, and feature updates re-enable many of them.

### Antivirus scans

Defender's real-time scanning cost lands on file open and write, so it shows up in load times and shader cache writes, not in frames. `memory-storage-io.md` section 10 has the details and the one measured study. Never disable Defender, never add exclusions automatically, never touch MsMpEng.exe, which is protected anyway.

The only scan-related risk is the idle scan described above. The display-required request is the fix. `EnableLowCpuPriority` is a documented Set-MpPreference parameter that makes scheduled scans use low CPU priority. It is a persistent setting with an unmeasured effect on games. Offer it once as a setting with the user's consent, not as part of every boost. From C#, set it through WMI class `MSFT_MpPreference` in namespace `root\Microsoft\Windows\Defender`, method `Set`, using System.Management, which ships with .NET Framework.

Third-party antivirus products have their own game or silent modes. Leave them alone.

### Vendor software

Split every vendor stack in two. The control plane handles fans, performance modes, Fn keys, battery charge limits and the keyboard backlight. Everything else is telemetry, diagnostics, support, updaters, marketing and game libraries. Keep the control plane at normal priority. Stop or throttle the rest.

Dell and Alienware with AWCC 6
- DellTechHub hosts the AWCC sub-agents and OCControl.Service.exe, which handles overclocking, fans and power modes. Stopping DellTechHub kills AWCC's fan and mode control. Never stop it.
- Its telemetry sub-agents, Analytics, DataManager, Diagnostics and Instrumentation, are EcoQoS candidates. They run in session 0 as SYSTEM, so Light Feather needs SeDebugPrivilege to open them with `PROCESS_SET_INFORMATION`.
- Dell KB 000306758 documents high CPU in AWCC 6.6.x after days of uptime, blamed on a display driver implementation and fixed in 6.7.37.0.
- Dell KB 000263857, going by its title, covers high CPU use after upgrading to SupportAssist for Home PCs 4.6.2. Search snippets name Dell Data Manager and Dell Instrumentation. The page returned 404 when fetched.
- A Dell community user reported CPU spikes to 100% about every 15 minutes from Dell services, milder after turning off SupportAssist's System Repair.
- SupportAssistAgent, Dell SupportAssist Remediation, Dell Digital Delivery Services and DellClientManagementService can stop for a session if `CanStart` passes. As far as I can tell none of them drives fans or modes. Not verified with Dell documentation.

ASUS
- The G-Helper FAQ lists services it can stop. They are ArmouryCrateControlInterface, AsHidService, ASUSOptimization, AsusAppService, ASUSLinkNear, ASUSLinkRemote, ASUSSoftwareManager, ASUSLiveUpdateAgent, ASUSSwitch, ASUSSystemAnalysis, ASUSSystemDiagnosis and AsusCertService.
- That list assumes G-Helper replaces Armoury Crate. The same FAQ says the Fn keys need G-Helper or the ASUS Optimization service.
- For someone using Armoury Crate, keep ASUSOptimization, ArmouryCrateControlInterface and AsHidService. The Link, SoftwareManager, LiveUpdateAgent, SystemAnalysis, SystemDiagnosis and CertService services look like telemetry and support and can stop for a session. That split is my judgment, not ASUS documentation.

Lenovo
- Lenovo Legion Toolkit can disable Lenovo Vantage, Legion Zone and the Lenovo Hotkeys service, and its README recommends doing that while LLT runs.
- Without LLT, keep ImControllerService, Lenovo Hotkeys and the Vantage service. Not verified further.

HP Omen
- OmenMon's documentation says custom fan settings take effect for a limited duration, and software has to keep extending a countdown in the embedded controller, 120 seconds by default, or the fans revert to default.
- If a boost closes OMEN Gaming Hub's background process while max fan is on, the fans may fall back to default in the middle of a game. Keep every Omen process and service.

Intel Killer
- Intel's support article says Intel Killer Control Center has caused high CPU use for some users, and it suggests disabling the Killer Network service. Intel would not suggest that if the adapter stopped working without it.
- On this machine Killer.exe is the busiest background process, and the path rules keep it.
- Treat Killer as a vendor agent instead of a gaming app. Put Killer.exe in efficiency mode. Offer to stop Killer Analytics Service during the boost. Offer Killer Network Service only as an opt-in, because some users want its traffic prioritization.

Audio enhancement software
- NahimicService, Realtek, Dolby, DTS and Waves install audio processing objects that run inside audiodg.exe. On this machine audiodg averages 8.8% of one core.
- Never touch audiodg or the audio services. The fix is a user setting. Turn off Audio enhancements for the output device in Settings, or turn off the vendor's virtual surround. Smart Boost can detect audiodg above a few percent of one core and suggest it.

Razer, Logitech, Corsair, SteelSeries
- Keep them. They run software macros, DPI profiles, headset features and, in SteelSeries Sonar's case, virtual audio devices the game may be playing through. Closing Sonar mid-game silences or reroutes game audio.
- Razer's Chroma SDK services serve games with Chroma lighting built in. A frozen or killed SDK server can stall those calls. Not tested.
- Razer Cortex and GearUP are boosters. Detect them and warn. Do not fight them.

### RGB software

Animated, audio-reactive and screen-ambience effects run all the time, and screen-ambience modes capture the desktop. The How-To Geek test found worse 0.2% and 1% lows and more uneven frame times with SignalRGB running. The explanation offered was small CPU spikes and constant communication with the motherboard, GPU, RAM and peripherals. Grade weak.

Light Feather cannot reliably switch a vendor's lighting to static. Keep RGB apps by default, because the same apps often handle input. For processes that only do lighting, such as AlienFXSubAgent or Razer's Chroma Stream Server, offer efficiency mode as an opt-in. Lighting may stutter, and that is cosmetic. Suggest static or hardware lighting mode to the user.

### Live wallpapers

Wallpaper Engine pauses on fullscreen and maximized apps by default. A paused wallpaper still holds RAM and VRAM. The official performance page says "Stop (free memory)" frees memory while a game runs, and a developer post on the Steam forum says stop unloads wallpapers from both RAM and VRAM. Borderless games on one monitor can leave a wallpaper animating on the other monitor, and this machine is set to keep running when another app merely has focus.

The command line is official and needs the app to be running. `wallpaper64.exe -control stop` halts all wallpapers, `-control pause` suspends playback, and `-control play` resumes from either state. Launch it de-elevated with Light Feather's existing `Deelevate`, so a failed forward cannot start an elevated second copy. Send `play` on exit, after the shell is back, because the wallpaper draws behind explorer's desktop window.

Lively Wallpaper's wiki documents `--play true|false` and `closewp --monitor -1`. Check the executable name for the installed build. Not tested.

Removing a static wallpaper is placebo for speed. With a fullscreen game the desktop is not drawn, and in windowed mode DWM redraws only changed regions. The saving is one desktop-sized surface per monitor, about 33 MB at 4K. Keep the switch as a cosmetic option. Stop listing it as a performance step.

### Sync clients

OneDrive, Dropbox and Google Drive hash files, read and write the disk, and upload or download. Idle, they cost almost nothing. During a large sync they compete for disk and, on a slow uplink, for upload bandwidth, which raises ping.

- OneDrive pauses by itself on battery saver and on metered networks. It has no documented command to pause sync. `OneDrive.exe /shutdown` closes it cleanly according to secondary sources, and `/background` starts it again without a window. Neither switch is in Microsoft's documentation that I found.
- Closing OneDrive makes Files On-Demand placeholders unavailable until it restarts. A game that saves into a OneDrive-backed Documents folder keeps working, because those files are local. Saves sync later.
- Google Drive for desktop mounts a virtual drive. Closing it makes that drive disappear. Anything open from it breaks.
- Never suspend a sync client. It holds file locks and network sessions.

Treatment. If the sync client is idle, put it in efficiency mode with very low IO priority, so a sync that starts mid-game yields. If it is actively syncing and the user plays online, offer to close it and reopen it on exit. Grade weak, because no measurement of sync clients during games exists that I found.

### Browsers

- Hidden Chrome and Edge tabs are throttled hard. Timers align to 1 second right away and to 1 minute after 5 minutes hidden. Pages that played audio in the last 30 seconds or use WebRTC are exempt. So a background YouTube tab or a browser voice call costs CPU and video decode the whole time, and silent hidden tabs cost very little.
- Edge has its own gaming efficiency mode that reduces its resource use while a PC game runs and turns off when the game closes. Since Edge 125 it can cap its own RAM, by default only while gaming. Microsoft gives no numbers.
- Chrome's background mode and Edge's Startup Boost keep windowless browser processes running. Edge's StartupBoostEnabled policy description says Startup Boost starts Edge at sign-in and restarts it in the background once the last window closes.

Treatment
- Leave Edge's gaming mode on.
- Terminate windowless browser instances, meaning no visible window anywhere in the browser's process tree and no audio session. There is no tab or session to lose.
- Never close a browser that is playing audio or has a call open. The audio session check covers both.
- A visible browser with silent tabs is the user's call. Keep the current Apps tab choice.
- Setting `BackgroundModeEnabled` and `StartupBoostEnabled` to 0 as machine policy stops the windowless instances for good. Any browser policy makes the browser say it is "managed by your organization", so offer this once, with that warning, outside the boost.

### Electron, CEF and WebView2 apps

Electron windows throttle timers and animations when minimized, hidden or occluded, because `backgroundThrottling` defaults to true. Slack, Spotify, Discord, Notion, the new Teams, Copilot, Widgets and Phone Link all embed Chromium in some form. Their real cost is RAM, 200 MB to 1 GB each, plus occasional sync work.

- msedgewebview2.exe processes belong to the app that hosts them. Act on the host, found through the parent process chain, never on the WebView2 child. Killing the child breaks the host's UI.
- A tray-only Electron app is a tray agent. Use the session-end close and reopen on exit.
- Discord and other voice apps stay. Spotify stays while playing. The audio check handles it.

### Shell components

SearchHost.exe, StartMenuExperienceHost.exe, ShellExperienceHost.exe and TextInputHost.exe are packaged apps that Windows suspends itself when they are not visible. They show as Suspended in Task Manager and cost no CPU. They also live under SystemApps, so Light Feather already protects them. TextInputHost handles typing in modern UI, so it must never be touched.

Widgets.exe, WidgetService.exe, PhoneExperienceHost.exe for Phone Link, and the Copilot app live under WindowsApps, so the current rules can close them. WidgetService and similar components start through COM when the taskbar asks for them. Killing them starts a fight with the Guard that ends after three strikes. Treatment. Skip a process when all of its threads are suspended. If one is busy, use efficiency mode. Close Phone Link or Copilot only as ordinary apps on the Apps tab.

### Updaters

Edge, Google, Adobe and Mozilla updater services are in the curated list. Their scheduled tasks start processes at logon and every few hours. Vendor updaters from Dell, ASUS, Lenovo and NVIDIA behave the same. Stopping the services and terminating the windowless updater processes is safe, because updaters are written to be interrupted and retried. Do not disable their scheduled tasks. Keep game launcher updaters such as Steam, Battle.net and EA, because launchers patch games and the game may need them.

### Recording and overlays

Recording while playing is the costliest background job anyone has measured, from about 1 FPS for Game Bar to 20% for Streamlabs. Light Feather already turns off Windows Game DVR background recording. It cannot reliably turn off ShadowPlay's Instant Replay, ReLive or Steam's background recording, so the right move is to detect them and tell the user what it costs.

Overlays from Discord, Steam, RivaTuner, NVIDIA and Game Bar hook the game's Present call. Keep their helper processes at normal priority, because the game can wait on them.

### Wi-Fi background scans

Microsoft's `SetSocketMediaStreamingMode` documentation says 802.11 drivers periodically scan other channels, cannot receive packets while they do, and that each scan can leave a gap of 100 ms or more. Dual-band adapters scan longer. Media streaming mode tells the driver to stop scanning, and the documentation warns this affects every app on the machine.

The WLAN API exposes two switches per interface, `wlan_intf_opcode_background_scan_enabled` and `wlan_intf_opcode_media_streaming_mode`. Both work only while connected, and both take effect if at least one client requests them, so Windows tracks them per client. Hold a WLAN handle open for the whole boost, turn background scan off and media streaming on, and re-apply after a reconnect. Closing the handle on exit withdraws the request. A crash should do the same, because the process's handles close. Verify that on a test machine.

Side effect. While scans are off the adapter will not roam to a stronger access point. That is fine for a desk, less fine for a laptop moving between rooms.

The common advice to run `netsh wlan set autoconfig enabled=no` is worse. It is persistent and stops Windows from reconnecting.

### Timer resolution

Since Windows 10 version 2004, a `timeBeginPeriod` request no longer changes timer resolution for other processes. Since Windows 11, a window-owning process that is minimized, fully occluded, or otherwise invisible and inaudible no longer gets a guaranteed higher resolution. Closing background apps because they raise the timer resolution does nothing for the game. Tools that set a global 0.5 ms resolution are placebo on current Windows. Grade placebo.

## Ways to neutralize a process

| Method | API | Frees CPU | Frees RAM | Undo | After a Light Feather crash | Main risks | Verdict |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Leave alone | none | no | no | nothing to undo | nothing | none | default for idle processes |
| Efficiency mode | `SetProcessInformation` ProcessPowerThrottling, `SetPriorityClass` IDLE | yes, when the CPU is contended | no | restore class and masks | stays until the process exits, harmless | audio underruns if used on audible apps, children inherit idle priority | should, for busy survivors |
| Low IO and memory priority | `NtSetInformationProcess` class 33, `SetProcessInformation` ProcessMemoryPriority | disk contention | under pressure | restore values | stays until exit, harmless | slow file access for that app | should, together with efficiency mode |
| App's own control | Wallpaper Engine `-control stop`, OneDrive `/shutdown` | yes | yes | `-control play`, `/background` | the app stays stopped | vendor-specific | must for Wallpaper Engine |
| Polite close | `WM_QUERYENDSESSION` and `WM_ENDSESSION` with `ENDSESSION_CLOSEAPP`, then `WM_CLOSE` | yes | yes | reopen | reopen list in active.json | the app may refuse, which is correct | should |
| Terminate | `TerminateProcess` | yes | yes | reopen | reopen list | lost state, relaunch loops | should, windowless agents only |
| Suspend | `NtSuspendProcess` | yes | no | `NtResumeProcess` | stays frozen | broadcast hangs, DDE, ghosting, clipboard, frozen SDK servers, network timeouts | avoid |
| Job CPU cap | `AssignProcessToJobObject`, `JOBOBJECT_CPU_RATE_CONTROL_INFORMATION` | bounded | no | lift the cap, membership is permanent | cap stays until exit | children and launched games inherit it, same session only | could, opt-in only |
| Working-set trim | `EmptyWorkingSet` | no | looks like it | pages fault back in | nothing | soft and hard faults later | see `memory-storage-io.md` |
| Service stop | `ControlService` SERVICE_CONTROL_STOP | yes | yes | restart | active.json | dependents, services only Windows can restart | should, curated list |

### WM_CLOSE

`AppCloser` posts WM_CLOSE to visible windows, waits 4 seconds, and terminates unless ForceClose is off and a window is still showing. Tray apps answer WM_CLOSE by hiding their window, so most of them end up terminated. That works, but it skips the path apps are written to handle.

### Session-end messages

This is how Restart Manager closes apps for Windows Update and installers, so apps are built for it.

1. Restart Manager sends `WM_QUERYENDSESSION` with lParam `ENDSESSION_CLOSEAPP`, 0x1. An app returns TRUE if it is ready to close and restart. Apps are not supposed to exit on this message.
2. If nobody returned FALSE, it sends `WM_ENDSESSION` with wParam TRUE and the same lParam. Apps save their data and state and shut down.
3. It sends `WM_CLOSE` to GUI apps that did not exit on `WM_ENDSESSION`.
4. Console apps get `CTRL_C_EVENT`.
5. Forced shutdown kills unresponsive apps after 30 seconds and services after 20.

Tray apps that only hide on WM_CLOSE usually exit on WM_ENDSESSION, and apps registered with `RegisterApplicationRestart` save state for the restart. An app that returns FALSE to `WM_QUERYENDSESSION` is saying it has unsaved work. Keep it, and send `WM_ENDSESSION` with wParam FALSE to any window that already said yes, so it knows the session is not ending.

Send the messages directly instead of calling `RmShutdown`. `RmRestart` only works while the Restart Manager session stays open, and Restart Manager can only force-close windowless processes it cannot classify, which is what `TerminateProcess` does anyway. For reopen, read the app's registered restart command line with `GetApplicationRestartSettings` before closing it and store it in active.json. How Chromium and Electron apps answer `ENDSESSION_CLOSEAPP` is not verified.

### TerminateProcess

Fine for windowless updaters and agents, which are built to be killed at shutdown, logoff and by their own watchdogs. Keep the PID plus creation-time check that `ProcessScanner.Kill` already does. Some agents restart each other or get restarted by their service. The Guard gives up after three strikes. When that happens, switch the process to efficiency mode instead of starting the fight again next session.

### Suspend, and why not

- Broadcasts. `SendMessage(HWND_BROADCAST, ...)` and `SystemParametersInfo` with `SPIF_SENDCHANGE` wait for every top-level window. Raymond Chen explains that such a broadcast hangs until the unresponsive window responds again. Explorer, Settings, installers and Light Feather's own `VisualTweak` at lines 95 and 141 all broadcast.
- DDE. Chen also explains that one unresponsive program can stall DDE initiation for every other program. Opening files that use DDE associations hangs.
- Ghosting. Windows treats a window as hung after 5 seconds without pumping messages and replaces it with a ghost. A user who clicks it is offered to end the task, which loses data.
- Clipboard. A suspended process that owns the clipboard with delayed rendering, or sits in the old clipboard viewer chain, blocks copy and paste elsewhere.
- Locks and servers. A suspended process can hold a mutex, a file lock or shared memory that something else needs. A game that calls a suspended RGB SDK server or overlay helper can stall.
- Network. TCP sessions time out. Chat and sync clients reconnect in a burst after resume.
- Crashes. If Light Feather crashes, the process stays frozen until someone resumes or kills it.

Windows suspends packaged apps itself, but those apps get lifecycle notifications and are written for it. Win32 apps are not. Grade harmful.

### Efficiency mode

Task Manager's Efficiency mode lowers the base priority to idle and sets EcoQoS. Microsoft measured 14% to 76% better foreground responsiveness with it under a synthetic full-CPU load.

Microsoft's QoS table explains why it matters while gaming. High QoS goes to the focused window and to audible apps. Medium goes to visible but unfocused windows. Low goes to windows that are neither visible nor audible, but Low only selects efficient frequencies and cores on battery. Utility, for background services, is battery-only too. Eco always runs at the efficient frequency and on the efficient cores. Gaming laptops game on AC power, so the automatic Low QoS does nothing then, and explicit EcoQoS is the only switch that keeps background work off the performance cores of a hybrid CPU.

On a non-hybrid CPU such as this i7-11800H, EcoQoS mostly lowers frequency requests, and whether that saves anything depends on whether the cores share a clock. The idle priority still helps.

Notes for the implementation
- Restore by setting ControlMask and StateMask to 0, which hands control back to Windows, and by restoring the journaled priority class.
- Skip processes whose ControlMask already has `PROCESS_POWER_THROTTLING_EXECUTION_SPEED` set. They manage their own QoS.
- Never apply it to audible or recording processes, overlays, input software, voice apps or vendor control planes.

### CPU, IO and memory priority

An idle-class thread runs only when nothing at a higher priority is ready, apart from the scheduler's anti-starvation boost. IO and memory priority are covered in `memory-storage-io.md` sections 2 and 6, including the C# declarations.

One trap. A process started by an IDLE or BELOW_NORMAL process inherits that priority class unless its creator passes a priority flag. That is documented for `CreateProcess`. If a user clicks a link in a throttled chat app, the browser that opens runs at idle priority. The Guard should watch for new processes whose parent is in the throttled set and that show a window, and set them back to normal.

### Job objects with CPU caps

`JOBOBJECT_CPU_RATE_CONTROL_INFORMATION` is 8 bytes, a DWORD of flags and a DWORD rate. `CpuRate` is the share of all processor cycles times 100, so 500 means 5% of the whole machine. Weight-based mode takes 1 to 9. Flags are ENABLE 0x1, WEIGHT_BASED 0x2, HARD_CAP 0x4, NOTIFY 0x8, MIN_MAX_RATE 0x10.

- `AssignProcessToJobObject` needs `PROCESS_SET_QUOTA` and `PROCESS_TERMINATE` on the process handle.
- Since Windows 8 a process already in a job can join another job as a nested job, if the new job is empty or in the same hierarchy and neither job sets UI limits.
- The `AssignProcessToJobObject` documentation requires every process in a job to run in the job's session. Services in session 0 cannot be capped from Light Feather's session.
- There is no call to remove a process from a job. The cap can be lifted by setting the flags to 0, which I have not verified on a test machine.
- Child processes join the job unless they break away with `CREATE_BREAKAWAY_FROM_JOB` and the job allows it. A capped launcher caps every game it starts.
- Kernel object names disappear when the last handle closes. After a Light Feather crash the job cannot be opened by name, and its processes stay capped until they exit. This is expected kernel behavior, not verified here.
- A hard cap stops the process's threads in bursts. Audio or network work inside a capped process stutters.

Efficiency mode already gives a busy background process only spare cycles. A cap adds a hard power and cache budget on top, which matters only for one sustained hog. Grade weak, opt-in only.

### Working-set trimming

See `memory-storage-io.md` section 1. Blanket trimming is placebo at best and hits dwm.exe and audiodg.exe today. Gate it on memory pressure.

### Service stop

Light Feather already stops curated services, checks `CanStart` and records what it stopped. Changes for Smart Boost are in the Light Feather section below.

## Treatment by class

| Class | Examples | Default | Fallback | Never |
| --- | --- | --- | --- | --- |
| Windowless tray agents and updaters | Adobe, Google, Edge and vendor updaters, helper agents that start at logon | Session-end messages to their hidden windows, then terminate. The Guard blocks relaunches. | Efficiency mode after three relaunches | Suspend |
| Windowed apps that may hold unsaved work | Office, editors, IDEs, browsers with open forms | Stay, unless the user ticks them for closing. Then session-end messages or WM_CLOSE, and keep the app if it objects. | Efficiency mode with very low IO if measured busy | Force-kill, suspend |
| Apps playing audio | Spotify, a browser playing video, media players | Stay at normal priority | none | Throttle, close, suspend |
| Voice chat | Discord, TeamSpeak, Mumble, Teams or Zoom in a call, Steam voice | Stay at normal priority | none | Throttle, close, suspend |
| Sync clients | OneDrive, Dropbox, Google Drive, iCloud | Idle: efficiency mode with very low IO. Actively syncing on a slow uplink: offer close and reopen on exit. | none | Suspend |
| Shell components | Widgets, WidgetService, Phone Link, Copilot, SearchHost, Start menu host | Leave suspended ones alone. Efficiency mode if busy. | Close Phone Link or Copilot as ordinary apps | Touch SystemApps, explorer.exe, ctfmon.exe or TextInputHost.exe |
| Windows services | Windows Update stack, BITS, Delivery Optimization, WSearch, DiagTrack, Spooler | Curated stop list, restartable services only | none | WaaSMedicSvc, TrustedInstaller, audio, input, GameInput, Xbox, anti-cheat |
| Vendor control plane | DellTechHub with AWCC and OCControl, ASUSOptimization, Armoury Crate, Omen services, Lenovo ImController, G-Helper | Stay at normal priority | none | Stop, throttle, suspend |
| Vendor telemetry and support | SupportAssistAgent, SupportAssist Remediation, Dell Digital Delivery, Dell Update, TechHub telemetry sub-agents, ASUS Link and diagnosis services, Killer Analytics | Stop the service if it can be restarted, or efficiency mode for the sub-agent | none | none |
| RGB and peripherals | iCUE, G HUB, Synapse and Chroma, SignalRGB, SteelSeries GG and Sonar, AlienFX | Stay | Opt-in efficiency mode for lighting-only processes | Kill Sonar or anything providing a virtual audio device |
| Live wallpaper | Wallpaper Engine, Lively | Vendor command line stop, play on exit | Polite close and reopen | Kill without reopen |
| Windowless browsers | Chrome background mode, Edge Startup Boost | Terminate when no window and no audio | none | Close visible browser windows silently |
| Overlays and capture | Discord and Steam overlays, RivaTuner, NVIDIA overlay, Game Bar | Stay at normal priority. Report recording cost. | none | Throttle |
| Other boosters | Razer Cortex, GearUP | Detect and warn | none | Fight over the same settings |

## Vendor services: keep or stop

| Vendor | Keep running | Can stop or throttle for a session | Basis |
| --- | --- | --- | --- |
| Dell, Alienware | DellTechHub, OCControl.Service, AWCC sub-agents for performance and fans | SupportAssistAgent, Dell SupportAssist Remediation, Dell Digital Delivery Services, DellClientManagementService. Efficiency mode for TechHub Analytics, DataManager, Diagnostics, Instrumentation. | Machine facts, Dell KBs 000306758 and 000263857. Stop list not verified with Dell. |
| ASUS | ASUSOptimization, ArmouryCrateControlInterface, AsHidService, unless G-Helper is in use | ASUSLinkNear, ASUSLinkRemote, ASUSSoftwareManager, ASUSLiveUpdateAgent, ASUSSystemAnalysis, ASUSSystemDiagnosis, AsusCertService | G-Helper FAQ plus my judgment |
| Lenovo | ImControllerService, Lenovo Hotkeys, Vantage service, unless Legion Toolkit is in use | Not verified | LLT README |
| HP Omen | All Omen services and processes | none | OmenMon fan countdown |
| Intel Killer | Driver, plus Killer Network Service unless the user opts in | Killer Analytics Service. Efficiency mode for Killer.exe. | Intel support article |
| Razer | Synapse, Chroma SDK services | Cortex is a booster, detect and warn | Behavior of Chroma integrations, not tested |
| Logitech, Corsair, SteelSeries | All, including Sonar | none | Macros and virtual audio |
| Nahimic, Realtek, Dolby, DTS, Waves | All | none. Suggest turning off audio enhancements instead. | audiodg load on this machine |

## Changes to Light Feather

1. `src/Core/Defaults.cs` line 57. `\steamapps\` matches Wallpaper Engine. Check a short name list before the path rules, with wallpaper32.exe and wallpaper64.exe mapped to a wallpaper handler that uses the command line.
2. `src/Core/Defaults.cs` line 64. Drop `\rivetnetworks` and `\killer` from `GamingPaths` and treat Killer.exe as a vendor agent that gets efficiency mode.
3. `src/Tweaks/ServiceTweak.cs`, `IsPartOfWindows`. Decide by the binary's `FileVersionInfo.CompanyName` instead of only the path. A non-Microsoft binary in System32 is third-party. On this machine that surfaces three Killer services, NahimicService and the Wallpaper Engine service. List them. Do not tick NahimicService by default.
4. `src/Core/Defaults.cs`, `Services`. SysMain is already off the default list in the working tree, per `memory-storage-io.md`. Skip ClickToRunSvc while any Office app runs, because Office Click-to-Run apps rely on it. That reliance is not verified in this session. Add a hard never-stop list that a tick on the Services tab cannot override. It should hold anti-cheat services such as vgc, EasyAntiCheat, EasyAntiCheat_EOS, BEService, FACEIT and EA's anti-cheat service, plus Audiosrv, AudioEndpointBuilder, GameInputSvc, the Xbox services, TrustedInstaller, WaaSMedicSvc and vendor control-plane services.
5. `src/Tweaks/AppCloser.cs`. Skip processes with an active audio render or capture session. Add the session-end message step for windowless agents. Read `GetApplicationRestartSettings` before closing and use that command line on reopen. Treat msedgewebview2.exe as part of its host.
6. `src/Tweaks/VisualTweak.cs` lines 95 and 141. `SystemParametersInfo` with `SPIF_SENDCHANGE` broadcasts synchronously and blocks on any hung top-level window. Use `SPIF_UPDATEINIFILE` alone and then broadcast `WM_SETTINGCHANGE` with `SendMessageTimeout` and `SMTO_ABORTIFHUNG`, as lines 172 and 173 already do for the other broadcasts. Check on a test machine that explorer still repaints the wallpaper. Otherwise run the SPI call on a worker thread with a timeout.
7. `src/Core/Guard.cs`. Sample per-process CPU each tick and log the top background users to the Activity tab. Re-apply efficiency mode every few ticks, because some apps reset their own priority. Return user-launched children of throttled processes to normal priority. Re-apply the Wi-Fi settings after a reconnect.
8. New `PowerRequest` step. `SetThreadExecutionState` with `ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED` on the UI thread during the boost, `ES_CONTINUOUS` alone on exit.
9. New `WifiTweak`. Keep the WLAN handle open while the boost runs.
10. `MemoryTweak.Trim` in `src/Tweaks/ShellTweak.cs`. Gate it on memory pressure and exclude dwm.exe and audiodg.exe, per `memory-storage-io.md`.
11. Diagnostics shown once, never fixed silently. Other boosters installed, Xbox services Disabled while a Game Pass title is the target, audiodg above a few percent of one core, recording software with background capture on.
12. Testing. Do all of this on a separate test PC or VM. On the dev machine use `--dry-run` only. A real boost there would close the tools the developer is working in.

## Smart Boost flow for background noise

1. Take two process snapshots 3 to 5 seconds apart. Compute CPU share, IO bytes and operations per second, and whether every thread is suspended.
2. Enumerate audio sessions on all active render and capture endpoints. Map each session's PID up to its app's root process.
3. Classify each process. The classes are the game tree, never-touch, audible or recording, voice, overlay, input and peripherals, vendor control plane, vendor telemetry, sync client, windowed browser, windowless browser, live wallpaper, tray agent or updater, windowed app, suspended shell component, and other.
4. Pick a treatment from the class table. Close windowless agents and updaters whether busy or not, because closing them is cheap and frees RAM. Throttle survivors only when they measured busy. A starting threshold is 1% of one logical CPU or 1 MB/s of IO over the sample. Treat 10% of one CPU as heavy. Tune these on test machines.
5. Write each change to active.json before making it, with PID, creation time, path, old priority class, old power throttling masks, old IO and memory priority.
6. During the game, the Guard samples every tick and treats newly busy processes the same way.
7. On exit, restore in this order.
   1. Process priorities, EcoQoS masks, IO and memory priority, for journal entries whose PID and creation time still match.
   2. Lift job caps and close the job handle.
   3. Close the WLAN handle.
   4. Restore the shell.
   5. Run Wallpaper Engine `-control play`, de-elevated.
   6. Power plan and visual settings, with non-blocking broadcasts.
   7. Registry values such as MaintenanceDisabled.
   8. Services.
   9. Reopen closed apps de-elevated, and start OneDrive with `/background`.
   10. Clear the display request last.

## C# reference for .NET Framework 4.8

All layouts are x64. Light Feather builds AnyCPU with Prefer32Bit false.

### Process snapshot without handles

```csharp
[DllImport("ntdll.dll")]
static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);
const int SystemProcessInformation = 5;
const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

sealed class ProcSample
{
    public int Pid, ParentPid, SessionId, Threads, SuspendedThreads;
    public long CreateTime, CpuTime100ns, IoOps, IoBytes;
    public string Name;
}

// SYSTEM_PROCESS_INFORMATION on x64 is 0x100 bytes, followed by NumberOfThreads
// SYSTEM_THREAD_INFORMATION entries of 0x50 bytes each.
static List<ProcSample> Snapshot()
{
    int size = 1 << 20;
    while (true)
    {
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            int needed;
            int status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out needed);
            if (status == STATUS_INFO_LENGTH_MISMATCH) { size = Math.Max(size, needed) + (64 << 10); continue; }
            var list = new List<ProcSample>();
            if (status < 0) return list;                  // NTSTATUS failure: log the hex value
            long offset = 0;
            while (true)
            {
                IntPtr p = new IntPtr(buf.ToInt64() + offset);
                var s = new ProcSample();
                int next = Marshal.ReadInt32(p, 0x00);   // NextEntryOffset
                s.Threads = Marshal.ReadInt32(p, 0x04);  // NumberOfThreads
                s.CreateTime = Marshal.ReadInt64(p, 0x20);
                s.CpuTime100ns = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30); // UserTime + KernelTime
                int nameBytes = (ushort)Marshal.ReadInt16(p, 0x38);                      // ImageName.Length
                IntPtr namePtr = Marshal.ReadIntPtr(p, 0x40);                             // ImageName.Buffer
                s.Name = namePtr == IntPtr.Zero ? "System Idle Process" : Marshal.PtrToStringUni(namePtr, nameBytes / 2);
                s.Pid = (int)Marshal.ReadIntPtr(p, 0x50).ToInt64();
                s.ParentPid = (int)Marshal.ReadIntPtr(p, 0x58).ToInt64();
                s.SessionId = Marshal.ReadInt32(p, 0x64);
                s.IoOps = Marshal.ReadInt64(p, 0xD0) + Marshal.ReadInt64(p, 0xD8) + Marshal.ReadInt64(p, 0xE0);
                s.IoBytes = Marshal.ReadInt64(p, 0xE8) + Marshal.ReadInt64(p, 0xF0) + Marshal.ReadInt64(p, 0xF8);
                for (int t = 0; t < s.Threads; t++)
                {
                    long th = p.ToInt64() + 0x100 + t * 0x50L;
                    int state = Marshal.ReadInt32(new IntPtr(th + 0x44));       // ThreadState, 5 = Waiting
                    int waitReason = Marshal.ReadInt32(new IntPtr(th + 0x48));  // WaitReason, 5 = Suspended
                    if (state == 5 && waitReason == 5) s.SuspendedThreads++;
                }
                list.Add(s);
                if (next == 0) break;
                offset += next;
            }
            return list;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
// Percent of one logical CPU = delta(CpuTime100ns) / delta(wall-clock 100 ns) * 100.
// Divide by Environment.ProcessorCount for percent of the machine.
// Match samples on (Pid, CreateTime) so a reused PID is never confused with the old process.
// Threads > 0 && SuspendedThreads == Threads means Windows has suspended it. Skip it.
```

### Efficiency mode

```csharp
[StructLayout(LayoutKind.Sequential)]
struct PROCESS_POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }

[DllImport("kernel32.dll", SetLastError = true)]
static extern bool SetProcessInformation(IntPtr hProcess, int infoClass,
    ref PROCESS_POWER_THROTTLING_STATE info, int size);
[DllImport("ntdll.dll")]
static extern int NtQueryInformationProcess(IntPtr hProcess, int infoClass,
    ref PROCESS_POWER_THROTTLING_STATE info, int size, out int returnLength);
[DllImport("kernel32.dll", SetLastError = true)] static extern uint GetPriorityClass(IntPtr hProcess);
[DllImport("kernel32.dll", SetLastError = true)] static extern bool SetPriorityClass(IntPtr hProcess, uint cls);

const int ProcessPowerThrottling = 4;          // PROCESS_INFORMATION_CLASS, for SetProcessInformation
const int ProcessPowerThrottlingState = 77;    // PROCESSINFOCLASS in phnt, for NtQueryInformationProcess
const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;
const uint IDLE_PRIORITY_CLASS = 0x40, BELOW_NORMAL_PRIORITY_CLASS = 0x4000, NORMAL_PRIORITY_CLASS = 0x20;
const uint PROCESS_SET_INFORMATION = 0x0200, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

// Journal oldClass and oldState before calling this.
static bool EnterEfficiency(IntPtr h, out uint oldClass, out PROCESS_POWER_THROTTLING_STATE oldState)
{
    oldState = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
    int len;
    NtQueryInformationProcess(h, ProcessPowerThrottlingState, ref oldState, 12, out len);
    oldClass = GetPriorityClass(h);
    if ((oldState.ControlMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0) return false; // self-managed
    var eco = new PROCESS_POWER_THROTTLING_STATE
    {
        Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
        StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
    };
    bool ok = SetProcessInformation(h, ProcessPowerThrottling, ref eco, Marshal.SizeOf(eco));
    return SetPriorityClass(h, IDLE_PRIORITY_CLASS) && ok;
}

static void ExitEfficiency(IntPtr h, uint oldClass)
{
    var auto = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
    SetProcessInformation(h, ProcessPowerThrottling, ref auto, Marshal.SizeOf(auto)); // masks 0: Windows decides
    if (oldClass != 0) SetPriorityClass(h, oldClass);
}
```

Open the process with `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION`. For session 0 processes enable SeDebugPrivilege first, as shown in the privilege section of `memory-storage-io.md`, and disable it again afterwards. IO and memory priority declarations are in that note too.

### Audio sessions

Classic COM interop works without any package. Check the GUIDs against mmdeviceapi.h and audiopolicy.h in the Windows SDK. The vtable order must match the headers exactly.

```csharp
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                               [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    // OpenPropertyStore, GetId, GetState follow and are not needed here
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control); // IAudioSessionManager
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);   // IAudioSessionManager
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    // Register/UnregisterSessionNotification, Register/UnregisterDuckNotification follow
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);           // 0 inactive, 1 active, 2 expired
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName(IntPtr name, IntPtr eventContext);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath(IntPtr path, IntPtr eventContext);
    [PreserveSig] int GetGroupingParam(out Guid groupingId);
    [PreserveSig] int SetGroupingParam(ref Guid groupingId, IntPtr eventContext);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
    [PreserveSig] int GetSessionIdentifier(out IntPtr id);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference(bool optOut);
}

// eRender = 0, eCapture = 1, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 0x17.
// For each active render and capture endpoint: Activate IAudioSessionManager2, enumerate sessions,
// and record GetProcessId for every session whose state is 1. Free the string pointers with Marshal.FreeCoTaskMem.
// An active capture session means a call or a recording, so the whole app tree stays untouched.
```

An active session is not always audible. Chromium and Discord keep streams open while silent. Treat active as "keep". `IAudioMeterInformation`, IID C02216F6-8C67-4B5B-9D00-D008E73E0064, gives the peak level if a finer test is ever needed. The session PID is often a helper, such as Chromium's audio service process, so walk up the parent chain to the app's root process.

### Polite close

```csharp
const uint WM_CLOSE = 0x0010, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
static readonly IntPtr ENDSESSION_CLOSEAPP = new IntPtr(0x1);
const uint SMTO_BLOCK = 0x0001, SMTO_ABORTIFHUNG = 0x0002;
const uint PROCESS_VM_READ = 0x0010;

[DllImport("user32.dll", SetLastError = true)]
static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
    uint flags, uint timeoutMs, out IntPtr result);
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern int GetApplicationRestartSettings(IntPtr hProcess, StringBuilder commandLine,
    ref uint size, out uint flags);   // HRESULT. The handle needs PROCESS_VM_READ.

// windows: every top-level window of the process, hidden ones included (EnumWindows + GetWindowThreadProcessId).
// Run on a worker thread. SMTO_BLOCK stops this thread from pumping messages while it waits.
static bool AskToClose(List<IntPtr> windows)
{
    var agreed = new List<IntPtr>();
    foreach (var w in windows)
    {
        IntPtr ok;
        bool answered = SendMessageTimeout(w, WM_QUERYENDSESSION, IntPtr.Zero, ENDSESSION_CLOSEAPP,
            SMTO_BLOCK | SMTO_ABORTIFHUNG, 3000, out ok) != IntPtr.Zero;
        if (!answered || ok == IntPtr.Zero)
        {
            foreach (var a in agreed)   // tell the ones that said yes that nothing is ending
            {
                IntPtr ignored;
                SendMessageTimeout(a, WM_ENDSESSION, IntPtr.Zero, ENDSESSION_CLOSEAPP,
                    SMTO_BLOCK | SMTO_ABORTIFHUNG, 1000, out ignored);
            }
            return false;   // unsaved work or hung: keep the app
        }
        agreed.Add(w);
    }
    foreach (var w in windows)
    {
        IntPtr ignored;
        SendMessageTimeout(w, WM_ENDSESSION, new IntPtr(1), ENDSESSION_CLOSEAPP,
            SMTO_BLOCK | SMTO_ABORTIFHUNG, 5000, out ignored);
    }
    return true;   // then wait on the process handle. If it lives on: WM_CLOSE when windowed, TerminateProcess when not.
}
```

`GetApplicationRestartSettings` returns S_OK with the command line the app registered. Store the exe path and that command line in active.json and pass both to `Deelevate` on exit. The buffer limit is `RESTART_MAX_CMD_LINE`, 1024 characters.

### Job object cap

```csharp
[StructLayout(LayoutKind.Sequential)]
struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION { public uint ControlFlags; public uint CpuRate; } // union: CpuRate | Weight | MinRate,MaxRate

[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool SetInformationJobObject(IntPtr job, int infoClass,
    ref JOBOBJECT_CPU_RATE_CONTROL_INFORMATION info, int size);

const int JobObjectCpuRateControlInformation = 15;
const uint JOB_OBJECT_CPU_RATE_CONTROL_ENABLE = 0x1, JOB_OBJECT_CPU_RATE_CONTROL_WEIGHT_BASED = 0x2,
           JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP = 0x4, JOB_OBJECT_CPU_RATE_CONTROL_NOTIFY = 0x8,
           JOB_OBJECT_CPU_RATE_CONTROL_MIN_MAX_RATE = 0x10;
const uint PROCESS_SET_QUOTA = 0x0100, PROCESS_TERMINATE = 0x0001;

// Cap at 5% of the whole machine: ControlFlags = ENABLE | HARD_CAP, CpuRate = 500.
// Lift: ControlFlags = 0, CpuRate = 0. The process stays a member until it exits.
// Same session only. Never on launchers, the game, anti-cheat, audio, voice, overlays.
```

### Wi-Fi scans

```csharp
[DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved,
    out uint negotiatedVersion, out IntPtr clientHandle);
[DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved,
    out IntPtr interfaceList);
[DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr clientHandle, ref Guid interfaceGuid,
    int opCode, uint dataSize, ref int data, IntPtr reserved);
[DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid,
    int opCode, IntPtr reserved, out uint dataSize, out IntPtr data, IntPtr opcodeValueType);
[DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
[DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

const int wlan_intf_opcode_background_scan_enabled = 2;
const int wlan_intf_opcode_media_streaming_mode = 3;
const int wlan_interface_state_connected = 1;

// WlanOpenHandle(2, ...). WLAN_INTERFACE_INFO_LIST: uint dwNumberOfItems, uint dwIndex, then items of
// 532 bytes each: Guid InterfaceGuid (16), WCHAR strInterfaceDescription[256] (512), int isState (4).
// For each connected interface: data = 0 for background_scan_enabled, data = 1 for media_streaming_mode,
// dataSize = 4. Keep the handle open during the boost. The Guard re-applies after a reconnect.
// WlanCloseHandle on exit withdraws both requests.
```

### Display-required request

```csharp
[DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

// Enter, on a thread that lives for the whole boost, such as the UI thread:
SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
// Exit, on the same thread:
SetThreadExecutionState(ES_CONTINUOUS);
```

`PowerCreateRequest`, `PowerSetRequest` and `PowerClearRequest` in kernel32 do the same with a reason string that shows up in `powercfg /requests`. Request types are DisplayRequired 0, SystemRequired 1, AwayModeRequired 2, ExecutionRequired 3. Both forms end when the thread or process ends, so a crash cannot leave the screen stuck on.

### Wallpaper Engine

```text
<install dir>\wallpaper64.exe -control stop    on enter, launched with Deelevate
<install dir>\wallpaper64.exe -control play    on exit, after the shell is back
```

Take the install directory from the running wallpaper64.exe or wallpaper32.exe with `QueryFullProcessImageName`. Do nothing when it is not running.

### Registry values

| Purpose | Key | Value | Type | Set | Restore |
| --- | --- | --- | --- | --- | --- |
| Pause Automatic Maintenance, opt-in | HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\Maintenance | MaintenanceDisabled | REG_DWORD | 1 | Delete if it was absent, which is the case on this machine, else the old value |
| Edge Startup Boost off, one-time choice | HKLM\SOFTWARE\Policies\Microsoft\Edge | StartupBoostEnabled | REG_DWORD | 0 | Delete |
| Edge background mode off, one-time choice | HKLM\SOFTWARE\Policies\Microsoft\Edge | BackgroundModeEnabled | REG_DWORD | 0 | Delete |
| Chrome background mode off, one-time choice | HKLM\SOFTWARE\Policies\Google\Chrome | BackgroundModeEnabled | REG_DWORD | 0 | Delete |
| Delivery Optimization background cap, only if updates stay on | HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization | DOMaxBackgroundDownloadBandwidth in KB/s, or DOPercentageMaxBackgroundBandwidth in percent | REG_DWORD | for example 1000 | Delete |

The browser policies make the browser say it is managed by an organization. Defender's `EnableLowCpuPriority` goes through WMI, as described in the antivirus section.

## Anti-cheat notes

- Reading processes with `NtQuerySystemInformation` opens no handles. Every task manager does it. Risk none.
- Never open the game, its children or anti-cheat processes with anything beyond `PROCESS_QUERY_LIMITED_INFORMATION`. Better, do not open them at all, because the snapshot already has what the noise meter needs.
- Enable SeDebugPrivilege only around the calls that need it and disable it afterwards.
- Never suspend, cap or throttle anti-cheat services and processes. That covers Vanguard's vgc, EasyAntiCheat, BattlEye's BEService, FACEIT, EA's anti-cheat and ACE. `Defaults.GamingNames` covers some of them. The services need the hard never-stop list.
- Never throttle overlay helpers, because their code runs inside the game.
- Job objects carry the highest risk. A capped launcher puts the game itself in the job, and some anti-cheats inspect their own process. Medium.

## Open questions and unverified points

- Whether a display-required request blocks Automatic Maintenance and idle tasks on Windows 10 and 11. Microsoft documents it for Windows 7 only.
- Whether XInput and GameInput controller input counts as user presence. Reports conflict.
- Whether MaintenanceDisabled stops a maintenance run already in progress.
- What happens to open Office documents when ClickToRunSvc stops.
- Which ASUS and Lenovo services are safe to stop for Armoury Crate and Vantage users. The G-Helper list assumes G-Helper.
- Whether Dell SupportAssist services restart cleanly after a stop. `CanStart` checks permission, not behavior.
- How Chromium and Electron apps answer `WM_ENDSESSION` with `ENDSESSION_CLOSEAPP`.
- Whether setting the CPU rate flags to 0 lifts a job cap cleanly, and whether the job name is gone after a crash.
- Whether Windows withdraws the WLAN requests when the client handle closes or the process crashes.
- Who may change background scan and media streaming mode by default. Both have their own ACL through the WLAN securable objects `wlan_secure_bc_scan_enabled` and `wlan_secure_media_streaming_mode_enabled`. Light Feather runs elevated, so this matters only with `--no-elevate`.
- Wallpaper Engine's helper process names, and whether `-control` from an elevated parent misbehaves. The de-elevated launch avoids the question.
- Whether the Xbox services listed are all required by Game Pass titles. Search budget exhausted.
- Whether Delivery Optimization applies bandwidth policies to a download already running.

## Sources

Measurements
- TechSpot, multitasking benchmark: https://www.techspot.com/article/2503-cpu-multitasking-benchmark/
- LTT Labs, Fix Windows or switch to Linux, debloat results: https://www.lttlabs.com/articles/2026/11/25/fix-windows-or-switch-to-linux
- LTT Labs, recording overhead: https://www.lttlabs.com/articles/2026/08/24/your-screen-recorder-wants-to-steal-your-frames
- GameStar, free game booster test: https://www.gamestar.de/artikel/game-booster-test,3383476.html
- gHacks, do game boosters work: https://www.ghacks.net/2015/05/23/do-game-boosters-improve-pc-gaming-performance/
- How-To Geek on Yahoo, RGB software and microstutter: https://tech.yahoo.com/gaming/articles/microstutter-games-rgb-software-might-160017246.html
- PC Gamer, Discord priority claims, metadata only: https://www.pcgamer.com/hardware/some-users-are-claiming-discords-default-process-priorities-are-causing-performance-problems-in-esports-games-so-ive-tested-it-myself-to-see-whats-going-on/
- Microsoft, Task Manager Efficiency mode: https://devblogs.microsoft.com/performance-diagnostics/reduce-process-interference-with-task-manager-efficiency-mode/

QoS, priorities and timers
- Quality of Service levels: https://learn.microsoft.com/en-us/windows/win32/procthread/quality-of-service
- SetProcessInformation: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
- PROCESSINFOCLASS in phnt: https://ntdoc.m417z.com/processinfoclass
- Execution speed throttling flag: https://ntdoc.m417z.com/power_throttling_process_execution_speed
- timeBeginPeriod remarks for 2004 and Windows 11: https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod
- Bruce Dawson, the timer resolution rule change: https://randomascii.wordpress.com/2020/10/04/windows-timer-resolution-the-great-rule-change/

Job objects
- JOBOBJECT_CPU_RATE_CONTROL_INFORMATION: https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_cpu_rate_control_information
- AssignProcessToJobObject, access rights and same-session rule: https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject
- Nested jobs: https://learn.microsoft.com/en-us/windows/win32/procthread/nested-jobs

Closing, suspending and hung windows
- Restart Manager guidelines for applications: https://learn.microsoft.com/en-us/windows/win32/rstmgr/guidelines-for-applications
- RmShutdown, forced timeouts: https://learn.microsoft.com/en-us/windows/win32/api/restartmanager/nf-restartmanager-rmshutdown
- Raymond Chen, broadcasts hang on unresponsive windows: https://devblogs.microsoft.com/oldnewthing/20050310-00/?p=36233
- Raymond Chen, unresponsive programs jam DDE initiation: https://devblogs.microsoft.com/oldnewthing/20070226-00/?p=27863
- IsHungAppWindow, 5 second rule and ghost windows: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-ishungappwindow
- SendMessageTimeout: https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendmessagetimeoutw

Task Scheduler, maintenance, idle and power requests
- Task idle conditions: https://learn.microsoft.com/en-us/windows/win32/taskschd/task-idle-conditions
- Automatic maintenance in Task Scheduler: https://learn.microsoft.com/en-us/windows/win32/taskschd/task-maintenence
- Automatic Maintenance compatibility cookbook: https://learn.microsoft.com/en-us/windows/win32/w8cookbook/automatic-maintenance
- Winaero, MaintenanceDisabled: https://winaero.com/how-to-disable-automatic-maintenance-in-windows-10
- Windows Central, managing Automatic Maintenance: https://www.windowscentral.com/how-manage-automatic-maintenance-windows-10
- SetThreadExecutionState: https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-setthreadexecutionstate
- PowerSetRequest: https://msdn.microsoft.com/en-us/library/dd405534
- PowerToys Awake, background threads holding power requests: https://learn.microsoft.com/en-us/windows/powertoys/awake
- Controller input and display sleep, conflicting reports: https://learn.microsoft.com/en-us/answers/questions/4304790/hid-compliant-game-controller-still-preventing-mon , https://bugs.kde.org/show_bug.cgi?id=420359 , https://forums.unrealengine.com/t/solved-epic-games-launcher-blocks-display-sleep-cause-is-a-hid-game-controller-with-a-pegged-axis/2778196

Windows Update, Delivery Optimization, BITS, Game Mode
- Game Mode support page, 404 during research: https://support.microsoft.com/en-us/windows/use-game-mode-while-gaming-on-windows-ce6a8981-ea8c-4f1f-b8d2-6a4eaa3e4462
- Third-party copies of the Game Mode text: https://www.dell.com/community/Windows-11/Windows-11-10-Game-Mode/m-p/8156360 , https://www.pcgamer.com/latest-windows-10-update-stops-future-updates-interrupting-your-game
- Delivery Optimization reference: https://learn.microsoft.com/en-us/windows/deployment/do/waas-delivery-optimization-reference
- BITS network bandwidth: https://learn.microsoft.com/en-au/windows/win32/bits/network-bandwidth
- WaaSMedicSvc behavior: https://thewindowsclub.com/windows-update-medic-service , https://learn.microsoft.com/answers/questions/121659/how-to-enable-windows-update-medic-service-and-win.html

Telemetry and diagnostics
- CompatTelRunner reports: https://learn.microsoft.com/en-us/answers/questions/4279995/microsoft-compatibility-telemetry-using-high-cpu , https://blogs.msdn.microsoft.com/fpintos/2016/11/24/compattelrunner-exe-running-disk-hot-and-consuming-too-many-resources-in-windows-10
- SRUM and DPS: https://learn.microsoft.com/en-us/answers/questions/2659064/srudb-dat-using-100-disk , https://learn.microsoft.com/en-us/archive/msdn-technet-forums/cf6ceadd-4bb4-4668-b8fb-8ccf7d067e31 , https://artifacts-kb.readthedocs.io/en/latest/sources/windows/SystemResourceUsageMonitor.html

Defender
- Set-MpPreference, scan CPU and idle parameters: https://learn.microsoft.com/en-us/powershell/module/defender/set-mppreference

Vendors
- Dell KB 000306758, AWCC 6 high CPU: https://www.dell.com/support/kbdoc/en-us/000306758/high-cpu-usage-in-alienware-command-center-6
- Dell KB 000263857, SupportAssist 4.6.2 high CPU, 404 when fetched: https://www.dell.com/support/kbdoc/en-ba/000263857/high-cpu-usage-is-observed-post-upgrading-to-supportassist-for-home-pcs-v4-6-2
- Dell community reports: https://www.dell.com/community/en/conversations/alienware-desktops/aurora-r15-stuttering-issue/647fa1a1f4ccf8a8de6e8dc9 , https://www.dell.com/community/en/conversations/supportassist-for-pcs/dell-support-assist-increasing-high-computation-usage-and-causing-severe-instability-in-windows-11/65ee6f916f77eb5fca245379
- Intel, Killer Control Center high CPU: http://www.intel.com/content/www/us/en/support/articles/000058995/ethernet-products/intel-killer-ethernet-products.html
- G-Helper FAQ, ASUS services: https://github.com/seerge/g-helper/wiki/FAQ
- OmenMon configuration, fan countdown: https://omenmon.github.io/config
- Lenovo Legion Toolkit README, fork used: https://github.com/XKaguya/LenovoLegionToolkit

Wallpaper
- Wallpaper Engine command line: https://help.wallpaperengine.io/en/functionality/cli.html
- Wallpaper Engine game performance: https://help.wallpaperengine.io/en/performance/game.html
- Steam forum, developer statement on stop and anecdotal reports: https://steamcommunity.com/app/431960/discussions/2/2995417278829985892
- Lively command line: https://github.com/rocksdanister/lively/wiki/Command-Line-Controls

Browsers and Electron
- Edge for gamers, efficiency mode while gaming: https://blogs.windows.com/windowsexperience/2022/06/23/welcome-to-the-best-browser-for-gamers/
- Edge resource controls, RAM limit while gaming: https://blogs.windows.com/msedgedev/2024/05/02/control-edge-memory-usage-with-resource-controls/
- Edge PC gaming page: https://www.microsoft.com/en-us/edge/features/pc-gaming-performance
- StartupBoostEnabled policy: https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/startupboostenabled
- BackgroundModeEnabled policy, linked from the page above: https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/backgroundmodeenabled
- Chrome timer throttling: https://developer.chrome.com/blog/timer-throttling-in-chrome-88
- Electron backgroundThrottling: https://www.electronjs.org/docs/latest/api/browser-window , https://electronjs.org/docs/latest/api/structures/browser-window-options

Sync clients
- OneDrive pause and resume, battery saver and metered networks: https://support.microsoft.com/en-US/onedrive/how-to-pause-and-resume-onedrive-sync
- TenForums, OneDrive automatic pause: https://www.tenforums.com/tutorials/127218-enable-disable-automatic-pause-onedrive-sync-battery-saver-mode.html
- OneDrive /shutdown, secondary sources: https://www.wps.com/office-quick-solution/document-file-issues/how-to-quickly-pause-or-stop-onedrive-synchronization-in-windows-11/ , https://learn.microsoft.com/en-us/answers/questions/1460302/suspend-one-drive-while-program-runs

Wi-Fi
- SetSocketMediaStreamingMode, scan gaps: https://learn.microsoft.com/en-us/windows/win32/api/socketapi/nf-socketapi-setsocketmediastreamingmode
- WLAN_INTF_OPCODE: https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/ne-wlanapi-wlan_intf_opcode
- WlanSetInterface: https://learn.microsoft.com/windows/win32/api/wlanapi/nf-wlanapi-wlansetinterface
- Native 802.11 media streaming: https://learn.microsoft.com/en-us/previous-versions/windows/hardware/wireless/native-802-11-media-streaming
