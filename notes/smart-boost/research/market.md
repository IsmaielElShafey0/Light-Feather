# Market survey: existing boosters, and what is real versus placebo

Research for the Smart Boost update, written 2026-12-05. It covers booster apps, the boost features built into Windows and the GPU drivers, OEM control centers, a frame-generation tool and the debloat projects. For each product it records what the product changes, what independent tests measured and what users complain about. Then it ranks the techniques that have measured gains, lists the popular tweaks that do nothing or do harm, and describes what a game-aware booster could do that none of these products do.

Memory, the standby list, paging, storage and Defender are covered in `memory-storage-io.md` in this folder. This note links to it instead of repeating it.

The web-search budget shared by this workflow ran out before I finished. The few figures I could not re-check are marked "not re-verified". Everything else has a source in the list at the end.

## Bottom line

1. Booster apps don't make a healthy PC faster. In 2015 gHacks ran Game Fire, IObit Game Assistant, Razer Cortex, Toolwiz Game Boost and Wise Game Booster through 3DMark and two game benchmarks. Every result landed inside run-to-run noise, and some were lower than stock. In 2022 GameStar repeated the test on an i7-11800H laptop, the same CPU as the dev machine, after pulling one of its two RAM sticks to starve it. Razer Cortex gained about 4 fps, 5 to 7%. Smart Game Booster gained about 5% in two games and caused permanent stutter in the other two. Wise Game Booster gained nothing and crashed the Wi-Fi driver seconds after it "optimized".
2. Debloating lowers idle RAM. It does not change frame rates. LTT Labs ran WinUtil on a Ryzen 7 1800X and a Ryzen 7 9800X3D in November 2026. The 1800X posted identical averages and 1% lows in all four games, and the 9800X3D moved by 2 fps at most, in both directions. Afterwards Smart App Control blocked their benchmark tools, PATH entries were gone and Adobe Creative Cloud could not sign in until they restored a drive image.
3. The large, repeatable wins are configuration problems, mostly on laptops, and a booster can detect them. Sending frames through the iGPU instead of a direct dGPU path cost 14 to 19% on average in ComputerBase's tests and halved the frame rate in one game. A dual-CCD Ryzen X3D that runs the game on the CCD without the extra cache loses up to the high teens in affected titles, by my earlier reading of HWBusters, Tom's Hardware and TechPowerUp. Recording while playing costs about 1 fps with Game Bar, about 3% with ShadowPlay, 5 to 19% with OBS and 11 to 20% with Streamlabs. The NVIDIA app's game-filter overlay cost up to 15% until NVIDIA added a switch for it. VBS costs about 4 to 5% on average and up to 10% at high frame rates.
4. Background load is smaller than booster marketing claims, but it is not zero. Hardware Unboxed measured a 1080p YouTube stream plus a Discord call at about 4% CPU on a Ryzen 5 5600. In a CPU-bound game that still cost 10% of the 1% low on the 6-core and 5% on the 8-core. Windows Game Mode exists for this case. In 2017 tests it doubled minimum frame rates while background tasks ran and did nothing on an idle PC.
5. Most "gaming registry tweaks" do nothing on current Windows, and a few do harm. SystemResponsiveness=0 is clamped back to 20. Win32PrioritySeparation=0x26 decodes to the client default. The MMCSS "Games" fields that tweak packs raise are documented as unused or overridden. NetworkThrottlingIndex and TcpAckFrequency never touch UDP game traffic. Forcing HPET turns every QueryPerformanceCounter call into a system call that costs about 1 µs. The dev machine still carries most of these leftovers, including an MMCSS affinity mask that would pin any thread joining the Games task to four logical CPUs.
6. No product measures its own effect. They report "RAM freed" or a health score. A booster that records frame times per game, keeps only the actions that helped on that machine and throttles background processes instead of killing them would be new.

## Evidence grades

- A. Independent, controlled tests with repeated runs: ComputerBase, LTT Labs, Tom's Hardware, TechPowerUp, Hardware Unboxed/TechSpot, GameStar, PC Gamer.
- B. One independent test, or vendor documentation of a mechanism that others confirm.
- C. Vendor claims, forum measurements, or reasoning from the mechanism alone.
- D. No evidence found, or evidence against.

## Facts from the dev machine (read-only checks)

| Check | Finding | Why it matters |
| --- | --- | --- |
| CPU and GPU | Intel Core i7-11800H, NVIDIA GeForce RTX 3060 Laptop GPU | Same CPU as GameStar's booster test laptop |
| Display adapters Windows can see | Only the RTX 3060. No Intel iGPU adapter is present | The panel runs directly on the dGPU, so the MUX gain is already banked on this machine |
| Display | 1920x1080 at 165 Hz, the panel maximum | Nothing to fix |
| RAM | 2 x 8 GB DDR4-3200, configured at 3200 | Dual channel at rated speed. Nothing to fix |
| Power | Modern Standby laptop. Active plan is a custom "High Performance" copy. On battery the slider overlay is Best performance, on AC none | Microsoft documents only Balanced plus slider overlays for Modern Standby |
| VBS | Running with Credential Guard. HVCI off | Tom's Hardware measured about 5% on an 11th-gen Intel desktop chip with VBS on. Enterprise policy, so inform only |
| HAGS | On, HwSchMode=2 | Needed for DLSS frame generation. Otherwise neutral |
| Game Mode | AutoGameModeEnabled=1 | Keep |
| Game DVR | GameDVR_Enabled=0, HistoricalCaptureEnabled=0, AppCaptureEnabled=1 | Background recording is already off |
| Leftover tweak values | Win32PrioritySeparation=0x26, SystemResponsiveness=0, NetworkThrottlingIndex=0xFFFFFFFF, MMCSS Games task Affinity=15, Priority=6, Scheduling Category=High, SFIO Priority=High, DisablePagingExecutive=1 | All placebo. Affinity=15 is worse than placebo, see the placebo section |
| Spectre overrides | FeatureSettingsOverride not set | Good |
| GlobalTimerResolutionRequests | Not set | Good |
| Resident "performance" software | Dell and AWCC processes about 958 MB working set, NVIDIA overlay 5 processes about 197 MB, Razer Cortex and Synapse services, Wallpaper Engine, Lively and Machina installed, MSI Afterburner 4.6.6 beta 5 with RTSS 7.3.7 beta 6, NVIDIA App 11.0.9.585, AWCC 6.14 | Several of the tools sold as boosters are background load themselves |
| Anti-cheat | EasyAntiCheat EOS and Riot Vanguard (vgc) installed, stopped at the time of the check | A boost must never touch them |
| Windows game list | 91 entries under HKCU\System\GameConfigStore\Children | Windows already knows which executables are games |
| Per-app GPU preference | HKCU\Software\Microsoft\DirectX\UserGpuPreferences holds GpuPreference=2 for several games, and one game has SwapEffectUpgradeEnable=0 | The format is live and in use. An explicit opt-out must be respected |
| Boot timer settings | bcdedit would not enumerate the boot entry from this unelevated session | useplatformclock state not verified |

The repo also has a synthetic bench, `bench/FrameBench`, with early logs in `notes/smart-boost/bench/`. Its first runs agree with the literature on direction. Killing the noise processes recovered the most 1% low, raising the fake game's priority recovered most of the rest, and putting the noise at Idle priority made things worse. Results swing a lot between repetitions, with clean-run 1% lows ranging from 99 to 154 fps in the first lab. Treat it as a way to rank actions, not as a source of real-game numbers.

## Light Feather's current boost against the evidence

| Current step | What the evidence says | Suggested change |
| --- | --- | --- |
| Duplicate Ultimate Performance, set the Best performance overlay | Desktop gain about zero. Modern Standby laptops are documented as Balanced-only. Pinning CPU clocks and disabling parking on a laptop spends shared power and heat that NVIDIA Dynamic Boost would otherwise give the GPU | On laptops and Modern Standby, stay on Balanced and set only the Best performance overlay. Keep Ultimate as a desktop option, and measure it |
| Game Mode on, Game DVR off, AppCapture off | Game Mode protects minimums under background load, and AMD's X3D driver depends on it. Recording costs 1 to 5% only while it runs | Keep. Note in the UI that AppCaptureEnabled=0 also disables manual Win+Alt+R recording |
| Visual effects off | DWM animations don't run while a fullscreen game has focus. No measured gain found | Optional. Low value, low risk |
| Hide wallpaper | A static wallpaper costs nothing. Wallpaper Engine and Lively pause by default when a fullscreen app runs | Act only if an animated wallpaper process is using CPU or GPU during play |
| Close background apps | Real when the app is heavy: recorders, browser video, sync clients, updaters. About zero otherwise. GameStar saw about 5% on a starved 8 GB laptop | Rank candidates by measured CPU, GPU and disk use over a few seconds. Throttle light apps instead of closing them |
| Stop about 40 services | Debloat tests found no frame-rate change. Windows Update, BITS and Delivery Optimization matter only while they transfer or install | Stop transfer and update services only when they are busy. Drop SysMain, as `memory-storage-io.md` explains |
| Close explorer.exe (optional) | No measured gain found. It breaks the tray, notifications and some launchers | Move behind an expert setting or remove |
| Trim working sets with EmptyWorkingSet | Trimmed pages fault back in. It also hits dwm and audiodg. RAM-cleaner evidence says this hurts | Only under real memory pressure, never dwm, audiodg or the game's helpers. See `memory-storage-io.md` |

## Products

### Windows Game Mode and Game Bar

**What it changes.** Game Mode shipped in the Windows 10 Creators Update in 2017. Microsoft says it stops Windows Update from installing drivers and showing restart notifications during play, and that it helps achieve a more stable frame rate depending on the game and system. The original design reserved CPU cores for the game with exclusive CPU sets. Its developer API in expandedresources.h (HasExpandedResources, GetExpandedResourceExclusiveCpuCount, ReleaseExclusiveCpuSets) is deprecated. Game Bar decides what counts as a game and keeps that list under HKCU\System\GameConfigStore\Children. AMD's 3D V-Cache driver depends on that detection.

**What tests found.** PC Gamer, 2017: with background tasks running, the Gears of War minimum fell from almost 50 fps to 12.5 fps with Game Mode off. BioShock and Tomb Raider minimums doubled with it on, and the background tasks ran slower. PCWorld, 2017: some minimums roughly doubled under background load, and the effect was negligible on an idle PC. TechRadar called it "a clear benefit you'll barely notice". iGeeksBlog, Windows 11 25H2 on an i7-13700H and RTX 4060 laptop: Cyberpunk 2077 ran 82.4 fps average and 61.7 fps 1% low with Game Mode off, and 82.9 and 62.1 with it on. Grade B, because most of the controlled testing is from 2017.

**Complaints.** Forum advice to turn it off persists, mostly based on 2017 and 2018 stutter reports. Multitasking slows down by design.

**Lesson.** Keep it on. It is the only OS mechanism built for the background-load case, and AMD's X3D scheduling depends on it.

### Razer Cortex

**What it changes.** A game library and launcher with a "Game Booster". Boosting closes processes and stops services from a list, switches to a Cortex power plan, and can clean RAM. It also has a junk cleaner, an FPS counter and ads in the UI, which GameStar noted.

**What tests found.** gHacks, 2015: inside noise. 3DMark Fire Strike scored 3072 against 3074 stock, and Star Swarm averaged 24.69 fps against 22.65. GameStar, 2022: about +4 fps, 5 to 7%, on the starved laptop. It caused no driver problems and GameStar rated it the best of the three.

**Complaints.** One Razer Insider thread is about the default settings of its power-plan boost, and another reports a boost that tanked frame rates. Cortex itself keeps services resident, as it does on the dev machine.

**Lesson.** Its small gain comes from closing apps on a starved machine. It is the reference for a readable list of changes before boosting.

### Wise Game Booster

**What it changes.** Games are added by hand. It frees RAM, closes processes and stops services it considers unneeded. It labels each item as a "warning" or "problem", which GameStar criticized as false urgency.

**What tests found.** gHacks, 2015: inside noise. GameStar, 2022: no gain at all.

**Complaints.** In GameStar's test the Wi-Fi driver crashed seconds after optimizing, which forced a reboot and undid every change.

**Lesson.** Mass changes with no rollback break drivers. Scare wording is a trust problem.

### IObit Game Assistant and Advanced SystemCare Turbo Boost

**What it changes.** Advanced SystemCare's Turbo Boost has Work, Game and Economy modes. Each mode stops a configurable set of background apps and services. Game Assistant does the same per game.

**What tests found.** gHacks, 2015: inside noise. Game Assistant had the lowest Star Swarm score of the five, 20.39 fps against 22.65 stock.

**Complaints.** Malwarebytes detects IObit products as potentially unwanted programs.

**Lesson.** The "issues found" pattern costs more trust than it earns.

### Other boosters: Smart Game Booster, Game Fire, Toolwiz Game Boost

**What they change.** The same recipe: kill processes, disable services, tweak the registry, switch the power plan. Game Fire adds a game-folder defragmenter and "real-time optimization". Smart Game Booster has one boost button and a CPU temperature alarm that cannot be muted.

**What tests found.** gHacks, 2015: Game Fire and Toolwiz inside noise. GameStar, 2022: Smart Game Booster gained about 5% in Cyberpunk 2077 and Forza Horizon 5, and left Red Dead Redemption 2 and Metro Exodus with permanent stutter. Its temperature alarm fired although GameStar's tools showed normal temperatures. PCGH titled an earlier booster roundup "Game-Booster: Nutzlose Software", useless software.

**Lesson.** One-button boosts with hidden steps break things nobody can trace.

### Process Lasso (Bitsum)

**What it changes.** ProBalance temporarily lowers the priority of background processes that hog the CPU while the system is busy, then restores them. It does not touch the foreground app. Performance Mode switches to the Bitsum Highest Performance plan, which keeps cores unparked and at high clocks. IdleSaver switches to a power-saving plan when the PC is idle. Persistent rules set priority, affinity and CPU sets per process. "Enforce by registry" writes the priority into Image File Execution Options so it applies at launch. Other features include SmartTrim working-set trimming, an instance balancer and a CPU limiter.

**What tests found.** I found no independent game benchmark. Bitsum publishes its own ProBalance demonstrations. Forum reports on X3D CPU-set rules disagree with each other. Grade C.

**Complaints.** Games with protected anti-cheat refuse priority and affinity changes. Bitsum has a help page on it, and a forum thread about a game's rules is marked "GAME PROTECTED, UNRESOLVABLE". Users reported CPU-set problems with a 7950X3D on Windows 11 24H2. SmartTrim carries the RAM-cleaner problem.

**Lesson.** This is the closest existing product to a smart booster, because it constrains background processes instead of killing them. It still doesn't know which process is the game or whether anything helped.

### Intelligent Standby List Cleaner (ISLC)

**What it changes.** It purges the standby list when the list passes a size threshold and free memory drops below another. It can also request a custom timer resolution.

**What tests found.** It addressed real stutter from a standby-memory problem in the Windows 10 1803 era, which gHacks covered in 2018. On current builds it is a placebo that throws away cache. `memory-storage-io.md` has the details.

**Complaints.** It has to run at startup, and since Windows 10 2004 its timer setting only applies to its own process.

### MSI Afterburner and RivaTuner Statistics Server (RTSS)

**What it changes.** Afterburner controls GPU clocks, voltage curve and fans. RTSS draws its overlay by hooking into the game's graphics calls, and it has a frame limiter with async, front-edge and back-edge sync, a Reflex-based mode, and scanline sync.

**What tests found.** Blur Busters' G-SYNC 101 found in-game limiters give lower latency than external ones. In LDAT tests posted on the Blur Busters forum, an RTSS async cap at 237 fps added about 2 ms, half a frame, over the in-game cap in Overwatch, and the Reflex limiter matched the in-game cap. Overclocking and undervolting gains depend on the card and are outside a booster's scope.

**Complaints.** EA forum users reported that EA's anti-cheat killed the RTSS overlay in Battlefield V. Since 2025 Defender flags the WinRing0 driver shipped with Afterburner and many fan tools as VulnerableDriver:WinNT/Winring0, because of CVE-2020-14979.

**Lesson.** A frame cap is a latency tool, and an external cap costs about half a frame compared with an in-engine one. Hooking and kernel drivers both carry anti-cheat and security risk.

### NVIDIA app and GeForce Experience

**What it changes.** Per-game "optimal settings" from NVIDIA's servers, an overlay with Instant Replay, a performance overlay and "Game Filters and Photo Mode", driver settings such as Low Latency Mode and power management, Reflex toggles in supported games, DLSS overrides, and Battery Boost on laptops, which caps the frame rate on battery at a target that defaults to 30 fps. That default is from NVIDIA's documentation and not re-verified for this note.

**What tests found.** Tom's Hardware, December 2024: games ran up to 15% slower with the NVIDIA app installed. The cause was the game-filter overlay, and NVIDIA's fix was a toggle that turns it off. TechSpot reported the same. LTT Labs measured ShadowPlay recording at 97% of baseline average and 1% low. TechPowerUp's LDAT tests show Reflex cutting system latency sharply in GPU-bound scenes.

**Complaints.** The overlay cost. Auto-applied "optimal settings" were a common GeForce Experience complaint.

**Lesson.** Check whether the filter overlay is enabled and say what it costs. Don't fight the driver; read its state.

### AMD Adrenalin: HYPR-RX and the 3D V-Cache optimizer

**What it changes.** HYPR-RX is one toggle that enables Radeon Anti-Lag, Radeon Boost, which drops resolution during fast motion, Radeon Super Resolution or FSR, and on newer drivers AFMF frame generation. On dual-CCD X3D processors such as the 7950X3D, 7900X3D and 9950X3D, AMD's 3D V-Cache Performance Optimizer driver and PPM provisioning park the CCD without the extra cache when Game Bar reports a game and Game Mode is on, so the game lands on the cache CCD.

**What tests found.** The HYPR-RX performance numbers are AMD's own. Most of the gain comes from rendering fewer pixels, which trades image quality. Tom's Hardware reported a latency comparison in which NVIDIA Reflex beat Radeon Boost. For X3D, HWBusters, Tom's Hardware and TechPowerUp's "Core Parking Fail" page show the cost when detection fails. In my earlier reading correct CCD placement was worth about 7 to 17% in affected titles. That range is not re-verified.

**Complaints.** Anti-Lag+ detoured functions in game engine DLLs. Valve banned Counter-Strike 2 players for it in October 2023 and AMD withdrew the feature. Anti-Lag 2 now ships inside games through an SDK. X3D placement fails for games that Game Bar doesn't recognize, and CPU-set tools such as Process Lasso can conflict with it.

**Lesson.** Code changes inside a game get accounts banned, even from a signed GPU driver. On X3D CPUs a booster must never disable Game Mode, Game Bar's presence writer or core parking.

### Intel Application Optimization (APO) and Thread Director

**What it changes.** APO applies per-game thread placement policies through Intel Dynamic Tuning Technology. It covers a short list of games on 14th-gen and some later and earlier hybrid CPUs, per Intel's support list. Thread Director sends hardware hints to the Windows 11 scheduler on hybrid CPUs.

**What tests found.** Tom's Hardware reported up to 31% higher fps on an i9-14900K in a supported title. HotHardware's own tests found large gains in the supported games and nothing elsewhere. TechPowerUp's Alder Lake tests found a small average gap between Windows 10 and Windows 11, with some titles worse on Windows 10.

**Complaints.** The game list is tiny, and APO needs the DTT driver and BIOS support.

**Lesson.** On hybrid CPUs that APO doesn't cover, a booster can move background work to E-cores itself.

### OEM control centers: Alienware Command Center and Armoury Crate

**What it changes.** Thermal and power profiles that move CPU and GPU power limits and fan curves, named Quiet, Balanced, Performance, Overdrive or Turbo. GPU mode or MUX switching: Armoury Crate offers Eco, Standard and Ultimate, and some Alienware models have a MUX or Advanced Optimus. Overclocking, lighting and game libraries.

**What tests found.** For the display path, ComputerBase measured average losses of 14% and 19% when two AMD laptops sent frames through the iGPU, and 50% in Rainbow Six Siege. An Alienware x14 with an RTX 3060 lost only about 2%. Jarrod's Tech found a Lenovo Legion 7 16.7% faster on average across nine games with Optimus off. LaptopMag argues the MUX is overhyped at higher resolutions, which matches the data, since the gap shrinks when the GPU is the limit. For power modes I could not re-verify a controlled number before the search budget ran out. Tom's Guide has a hands-on piece on battery performance.

**Complaints.** Dell has a support article on high CPU usage in AWCC 6. On the dev machine the Dell and AWCC processes hold about 958 MB. Armoury Crate's AsIO3.sys driver had a privilege-escalation bug, CVE-2025-3464, found by Cisco Talos. EA's anti-cheat denylists older ASUS Aura and Armoury Crate drivers such as msio64.sys.

**Lesson.** The power profile and display path matter more than any software tweak, and the OEM app owns both. A booster should read the state and tell the user, not fight the OEM app.

### Lossless Scaling

**What it changes.** A paid Steam app that captures a game window and applies its own upscalers and frame generation (LSFG), at fixed or adaptive multipliers.

**What tests found.** Version 3 was announced with 24% lower latency than the previous version, a developer claim reported by Tom's Hardware. Tom's Hardware also reported that running LSFG on a second GPU removes its cost on the main GPU. Generated frames add latency and do not raise the game's real frame rate. On a single GPU it lowers the base frame rate.

**Complaints.** Artifacts, extra latency, and the game must run windowed or borderless.

**Lesson.** A different category. It sells smoothness, not speed.

### Debloat projects: WinUtil, Atlas OS, ReviOS, Tiny11

**What they change.** WinUtil is Chris Titus's PowerShell GUI with presets that disable telemetry, set services to manual, remove ads, Edge and OneDrive, and switch power settings, most with an undo. Atlas OS is a playbook, run through AME Wizard and now Atlas Manager, that rewrites services, scheduled tasks, registry, power plans and boot settings, installs modified packages into WinSxS, and offers to turn off Defender and Core Isolation. ReviOS uses the same playbook approach. Tiny11 Builder strips an official ISO with DISM, so it needs a reinstall.

**What tests found.** LTT Labs, WinUtil, five runs per state: idle RAM fell 15% on the 9800X3D and 24% on the 1800X for lived-in installs. The fresh 9800X3D install used 9% more. Productivity results stayed within 1% except AV1 encoding on the 1800X, 67 to 70 fps. Games showed identical averages and 1% lows on the 1800X and at most 2 fps of movement on the 9800X3D. PCGH reported a Nano 11 comparison by Ancient Gameplays on a 7800X3D and RX 9070 at 1080p: average gaming performance unchanged within measurement error, with a snappier-feeling UI. Pureinfotech concluded Tiny11 doesn't necessarily make Windows faster. I found no independent benchmarks for ReviOS.

**Complaints.** WinUtil broke Smart App Control, PATH and Adobe sign-in in LTT's test. Atlas modifies WinSxS, which LTT Labs expects to cause trouble at the next big Windows update. With Tiny11, feature updates can bring removed apps back and a cumulative update can fail if it needs something the script removed.

**Lesson.** Removing idle software doesn't change what runs while a game holds the CPU. The scheduler already keeps idle services out of the way.

## Techniques with measured gains, ranked

Ranked by expected value for a typical Light Feather user, which means size of gain times how often the problem exists.

| # | Technique | Typical gain | When it applies | Grade | Sources |
| --- | --- | --- | --- | --- | --- |
| 1 | Make the game render and display on the dGPU: MUX or Advanced Optimus, per-app GPU preference set to high performance | 0 to 19% average, 2x in one title | Hybrid laptops, high frame rates, 1080p | A | ComputerBase, Jarrod's Tech |
| 2 | Stop active recording, streaming and heavy overlays | Game Bar about 1 fps, ShadowPlay 3%, Steam recording 3 to 5%, ReLive 4 to 7%, OBS 5 to 19%, Streamlabs 11 to 20%. NVIDIA filter overlay up to 15% | Only while recording or with the overlay enabled | A | LTT Labs, Tom's Hardware |
| 3 | Laptop on AC, OEM performance mode, no battery frame cap | Large but varies. Battery Boost caps at 30 fps by default | Laptops | B, numbers not re-verified | NVIDIA docs, Tom's Guide |
| 4 | Game on the cache CCD of a dual-CCD X3D | About 7 to 17% in affected titles | 7950X3D, 7900X3D, 9950X3D class | A/B, range not re-verified | HWBusters, Tom's Hardware, TechPowerUp |
| 5 | Game Mode on | Minimums up to 2x under heavy background load, about zero on an idle PC | Any PC with background load | B | PC Gamer, PCWorld, TechRadar, iGeeksBlog |
| 6 | Close or throttle CPU-heavy background apps | 1% low +5 to 10% with browser video and a Discord call in a CPU-bound game. About 5% on a starved 8 GB laptop | CPU-bound games, 6-core and smaller CPUs, low RAM | A | Hardware Unboxed/TechSpot, GameStar |
| 7 | VBS and HVCI off | About 4 to 5% average in 2021. In 2023 with an RTX 4090, up to about 10% in some tests and up to 15% better 1% lows, about 5% overall, 2% at 4K | High frame rates. A security trade, so inform only | A | Tom's Hardware 2021 and 2023, Digital Trends |
| 8 | Reflex, Anti-Lag 2, or an in-game cap below refresh with VRR | Large latency cuts when GPU-bound. No frame-rate gain | GPU-bound play | A | TechPowerUp LDAT, Blur Busters |
| 9 | Intel APO | Up to 31% in listed titles | Listed CPUs and games only | B, narrow | Tom's Hardware, HotHardware, Intel |
| 10 | Throttle background processes with priority, EcoQoS and CPU sets instead of killing them | Microsoft charted 14 to 76% better foreground responsiveness from Efficiency mode. No game frame-rate study | CPU contention | C | Microsoft devblog, Windows Latest |
| 11 | Raise the game's priority at launch through IFEO PerfOptions | Not measured on real games. The repo's synthetic bench recovers most of the lost 1% low | CPU contention | C | Bitsum docs, FrameBench |
| 12 | Flip-model upgrade for DX10 and DX11 games in windowed or borderless mode | Lower latency, VRR and Auto HDR in borderless. No public numbers | DX10 and DX11 borderless games | B | Microsoft support |
| 13 | Background recording off (Game DVR) | About 1 fps while it records | Any. Light Feather already does it | A | LTT Labs |

## Popular tweaks that are placebo or harmful

| Tweak | Evidence | Verdict |
| --- | --- | --- |
| Force HPET with `bcdedit /set useplatformclock true` | Microsoft's QPC documentation: a TSC read costs tens to a few hundred cycles with no kernel transition, while HPET or the PM timer needs a system call and costs about 0.8 to 1.0 µs per call. AnandTech's 2018 investigation found forced HPET hurt gaming performance, most of all on Intel | Harmful. Detect it and offer `bcdedit /deletevalue useplatformclock` |
| Disable HPET in Device Manager, `disabledynamictick`, `useplatformtick` | No controlled measurement shows a gain. Turning off the dynamic tick raises idle power | Placebo with a battery cost |
| SystemResponsiveness=0 | The MMCSS documentation says values below 10 are clamped to 20 | Placebo. Present on the dev machine |
| NetworkThrottlingIndex=0xFFFFFFFF | Russinovich: MMCSS limits non-multimedia receive processing to 10 packets per millisecond only while multimedia playback is active. Game traffic is far below that rate | Placebo for games. Present on the dev machine |
| TcpAckFrequency=1 and TCPNoDelay=1 | Both are TCP only. Most action games use UDP. TCP games set TCP_NODELAY on their own sockets, which Blizzard's forum confirms for WoW. The only documented TCPNoDelay registry value belongs to MSMQ. TcpAckFrequency=1 sends more ACKs | Placebo |
| Win32PrioritySeparation=0x26 or other values | 0x26 decodes to short quanta, variable quanta and a 3:1 foreground boost, which is what client Windows does with its default value of 2. No controlled test supports other values | Placebo. Present on the dev machine |
| MMCSS Games task: Priority=6, Scheduling Category=High, SFIO Priority=High, GPU Priority=8, Affinity | The MMCSS documentation says GPU Priority and SFIO Priority are not used, and Priority is treated as 2 when the category is High. It only affects threads that register for the "Games" task, which few games do. A nonzero Affinity is a bitmask that restricts those threads | Placebo at best. Affinity=15 on the dev machine would pin registered threads to logical CPUs 0 to 3 of 16. Restore 0 |
| Spectre and Meltdown mitigations off with FeatureSettingsOverride=3 and FeatureSettingsOverrideMask=3 | Tom's Hardware's 10-CPU test and TechSpot found little or no gaming impact. The losses were in storage and syscall-heavy work. Turning them off reopens browser side channels | Negligible gain, real risk |
| Ultimate Performance or Bitsum Highest Performance on a laptop | Microsoft documents only Balanced plus slider overlays for Modern Standby. Bitsum describes Ultimate as the same idea as its own plan. On laptops, pinned CPU clocks and disabled parking burn power and heat shared with the GPU through Dynamic Boost | Placebo on desktops. Can cost GPU clocks on laptops |
| RAM cleaners and EmptyWorkingSet on everything: Mem Reduct, Wise Memory Optimizer, booster "RAM boost" | Russinovich called memory optimizers fraudware in "The Memory-Optimization Hoax". Raymond Chen and How-To Geek explain that trimmed pages fault back in. "RAM freed" is a cosmetic number | Placebo or harmful. Light Feather's Free memory step falls in this group |
| Standby-list purging with ISLC on current builds | See `memory-storage-io.md` | Placebo, and it discards cache |
| Global 0.5 ms timer resolution tools | Since Windows 10 2004 timeBeginPeriod is per process. Windows 11 no longer honors it for occluded or minimized windows. Games request their own | Placebo unless GlobalTimerResolutionRequests=1, and then only extra power use |
| Mass service disabling and debloating for frame rate | LTT Labs found no game change. Ancient Gameplays via PCGH found results within error. Both found breakage | Placebo for fps, harmful to features |
| Disabling SysMain | See `memory-storage-io.md` | Placebo to slightly harmful. Remove from Light Feather's list |
| Killing explorer.exe | No measured gain found. Breaks the tray, notifications and some launchers | Placebo with a usability cost |
| Disabling core parking globally | AMD's X3D driver parks the non-cache CCD to steer games. Disabling parking breaks that, as HWBusters and TechPowerUp show. On laptops it raises idle power | Harmful on dual-CCD X3D, placebo elsewhere |
| Disabling Defender for games | See `memory-storage-io.md`. Atlas offers this during setup | Harmful. Never |

## Anti-cheat and safety lessons

- Never inject code into a game or hook it. AMD's Anti-Lag+ came from a signed GPU driver and still got Counter-Strike 2 players VAC banned, because it detoured functions in engine DLLs. The Valve Developer Community wiki says VAC looks for foreign processes hooked into game binaries.
- Overlays that hook are tolerated case by case. EA's anti-cheat killed the RTSS overlay in Battlefield V. Streamlabs triggered F1 24's anti-cheat during LTT Labs' recorder tests. EA's help page for error 136 tells players to close overlays, hardware monitors and peripheral software.
- No kernel drivers. Defender now flags WinRing0 as a vulnerable driver. Armoury Crate's AsIO3.sys had CVE-2025-3464. EA's anti-cheat denylists drivers by file name.
- Expect "access denied" on game handles. Kernel anti-cheats strip access rights from handles other processes open to the game. Process Lasso can't change priority or affinity on protected games. The fix is to set the game's priority at launch through IFEO, and to act on every other process instead.
- Leave anti-cheat services, launchers and their helpers alone. Light Feather's protection list already covers vgc, EasyAntiCheat, BEService, FACEIT and the main launchers.
- Read-only telemetry is safe. Reading GPU clocks through NVML, PDH counters and ETW present events doesn't touch the game process.

## What a game-aware booster could do that none of these do

1. Measure every boost and keep only what helps. Record frame times for the running game through ETW, the same events PresentMon uses: Microsoft-Windows-DXGI {CA11C036-0102-4A2D-A6AD-F03CFED5D3C9} Present events and Microsoft-Windows-DxgKrnl {802EC45A-1E99-4B83-9920-87C98277BA9D}, filtered by process ID. Light Feather already runs elevated, which a real-time ETW session needs. From .NET Framework 4.8 use the Microsoft.Diagnostics.Tracing.TraceEvent NuGet package, or ship PresentMon's console app, which is MIT licensed. Compute average fps, 1% low, 0.1% low and p99 frame time over 30 to 60 s windows. Alternate boosted and unboosted windows the way FrameBench rotates scenarios, so heat and scene changes spread across both. Store a per-game profile, for example `%ProgramData%\LightFeather\games\<exe>.json`, and drop any action that didn't move the 1% low. That is the "iterate until best" loop, and no product on the market does it.
2. Find the game without touching it. Read HKCU\System\GameConfigStore\Children\*\MatchedExeFullPath for the list Windows keeps. Add launcher manifests: Steam libraryfolders.vdf and appmanifest_*.acf, Epic's `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` JSON, GOG under HKLM\SOFTWARE\WOW6432Node\GOG.com\Games. React to foreground changes with SetWinEventHook(EVENT_SYSTEM_FOREGROUND) instead of polling. SHQueryUserNotificationState returns QUNS_RUNNING_D3D_FULL_SCREEN (3) for exclusive fullscreen and QUNS_BUSY (2) for borderless fullscreen. A process that sends DXGI present events while it holds the foreground is a game for the purposes of the boost.
3. Throttle instead of kill. For each non-game process that isn't protected, lower priority with SetPriorityClass(BELOW_NORMAL_PRIORITY_CLASS), enable EcoQoS with SetProcessInformation(ProcessPowerThrottling) and ControlMask = StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED, lower memory priority with SetProcessInformation(ProcessMemoryPriority, MEMORY_PRIORITY_LOW), and lower I/O priority with NtSetInformationProcess(ProcessIoPriority = 33, value 1). Microsoft's guidance says EcoQoS is for background work that doesn't affect the foreground experience, which is exactly this case. Journal the old values with GetPriorityClass and GetProcessInformation and restore them on exit or when the process takes the foreground. Skip dwm, audiodg, csrss, anything with an active audio session (check with IAudioSessionManager2), voice chat, input tools, anti-cheat and launchers. Kill only processes measured as heavy, with consent. FrameBench's first lab found Idle priority made things worse, so each step needs measuring rather than assuming.
4. Place background work by CPU topology. GetSystemCpuSetInformation returns per-logical-processor records with EfficiencyClass, where a higher value means a faster core, and LastLevelCacheIndex. GetLogicalProcessorInformationEx(RelationCache) gives L3 sizes per group mask, which identifies the cache CCD on an X3D chip. Send background processes to E-cores on hybrid CPUs, or to the non-cache CCD on X3D, with SetProcessDefaultCpuSets. CPU sets are a soft preference that coexists with power management, unlike hard affinity masks. Leave the game alone, keep Game Mode on and keep core parking enabled so AMD's driver still works.
5. Tune the game without opening a handle to it. Write HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<exe name>\PerfOptions with CpuPriorityClass (DWORD: 1 Idle, 2 Normal, 3 High, 5 Below Normal, 6 Above Normal) and IoPriority (DWORD, 2 Normal is the maximum this mechanism allows). Windows applies it when the process starts, so anti-cheat handle stripping doesn't matter. Start with Above Normal, measure, and remove the key when the boost ends. It matches by file name only, so check for same-named executables. For hybrid laptops, write HKCU\Software\Microsoft\DirectX\UserGpuPreferences, value name = full exe path, REG_SZ "GpuPreference=2;". Add "SwapEffectUpgradeEnable=1;" to opt DX10 and DX11 games into flip model in borderless windows. Respect an existing explicit opt-out such as SwapEffectUpgradeEnable=0.
6. Handle laptop power the way laptops work. Check GetSystemPowerStatus().ACLineStatus and warn on battery. Detect Modern Standby with CallNtPowerInformation(SystemPowerCapabilities), the AoAc byte. On those systems stay on Balanced and set the Best performance overlay with PowerSetActiveOverlayScheme, which Light Feather already calls. Leave the OEM thermal mode to the OEM app but report it. Throttling background CPU with EcoQoS lowers CPU package power, and on laptops with NVIDIA Dynamic Boost that power can go to the GPU. NVML in System32\nvml.dll exposes nvmlDeviceGetClockInfo, nvmlDeviceGetPowerUsage and nvmlDeviceGetCurrentClocksEventReasons, so the booster can show whether the GPU is power or thermal limited.
7. Find the bottleneck before acting. Read per-process GPU use from the PDH counter `\GPU Engine(*)\Utilization Percentage`, whose instance names carry `pid_<n>` and `engtype_3D`, alongside per-core CPU load. If the GPU sits near 100%, CPU-side tweaks won't add frames, and the useful advice is a frame cap, Reflex or lower settings. If a CPU core is saturated, throttle the background. The same counters show which background processes use the GPU, such as a browser playing video or an animated wallpaper.
8. Audit and undo bad tweaks. Nobody cleans up after tweak packs. Offer one-click "restore Windows default" for SystemResponsiveness, NetworkThrottlingIndex, Win32PrioritySeparation, the MMCSS Games task values, DisablePagingExecutive, FeatureSettingsOverride, GlobalTimerResolutionRequests and useplatformclock. Report VBS and HVCI state from WMI root\Microsoft\Windows\DeviceGuard, class Win32_DeviceGuard, fields VirtualizationBasedSecurityStatus and SecurityServicesRunning. Report a refresh rate below the panel maximum by comparing EnumDisplaySettings(ENUM_CURRENT_SETTINGS) with the modes the display supports. Report single-channel or under-clocked RAM from Win32_PhysicalMemory, using the module count and Speed against ConfiguredClockSpeed. Report Instant Replay or the NVIDIA filter overlay when they are on, Game Mode when it is off, and core parking disabled on an X3D.
9. Stay anti-cheat safe by design. No injection, no hooks, no kernel driver, no handle to the game beyond PROCESS_QUERY_LIMITED_INFORMATION, no suspending or stopping anti-cheat services or launchers. Say so in the UI.
10. Explain with numbers. Show "1% low 98 to 112 fps in this game" from the player's own runs, not "1.2 GB freed".

## C# reference for .NET Framework 4.8

```csharp
using System;
using System.Runtime.InteropServices;

static class SmartNative
{
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint PROCESS_SET_LIMITED_INFORMATION = 0x2000;
    public const uint PROCESS_SET_INFORMATION = 0x0200;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    public const uint IDLE_PRIORITY_CLASS = 0x40, BELOW_NORMAL_PRIORITY_CLASS = 0x4000,
        NORMAL_PRIORITY_CLASS = 0x20, ABOVE_NORMAL_PRIORITY_CLASS = 0x8000, HIGH_PRIORITY_CLASS = 0x80;
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetPriorityClass(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    // PROCESS_INFORMATION_CLASS
    public const int ProcessMemoryPriority = 0, ProcessPowerThrottling = 4;

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }
    public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    // 1 very low, 2 low, 3 medium, 4 below normal, 5 normal
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORY_PRIORITY_INFORMATION { public uint MemoryPriority; }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessInformation(IntPtr process, int infoClass,
        ref PROCESS_POWER_THROTTLING_STATE info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessInformation(IntPtr process, int infoClass,
        ref PROCESS_POWER_THROTTLING_STATE info, int size);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")]
    public static extern bool SetProcessMemoryPriority(IntPtr process, int infoClass,
        ref MEMORY_PRIORITY_INFORMATION info, int size);

    // Undocumented. ProcessIoPriority = 33. 0 very low, 1 low, 2 normal.
    public const int ProcessIoPriority = 33;
    [DllImport("ntdll.dll")]
    public static extern int NtSetInformationProcess(IntPtr process, int infoClass, ref int value, int size);
    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref int value, int size, out int returned);

    // CPU sets. SYSTEM_CPU_SET_INFORMATION records are 32 bytes: Size@0, Type@4, Id@8, Group@12,
    // LogicalProcessorIndex@14, CoreIndex@15, LastLevelCacheIndex@16, NumaNodeIndex@17,
    // EfficiencyClass@18, AllFlags@19, SchedulingClass@20, AllocationTag@24. Walk by Size.
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemCpuSetInformation(IntPtr buffer, uint length, out uint returnedLength,
        IntPtr process, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessDefaultCpuSets(IntPtr process, uint[] cpuSetIds, uint count); // (null, 0) clears
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessDefaultCpuSets(IntPtr process, uint[] cpuSetIds, uint count, out uint required);

    public enum QUERY_USER_NOTIFICATION_STATE
    {
        NotPresent = 1, Busy = 2, RunningD3DFullScreen = 3, PresentationMode = 4,
        AcceptsNotifications = 5, QuietTime = 6, App = 7
    }
    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state);

    // Keep the delegate in a static field. The hook needs a message loop on the calling thread.
    public delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time);
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0x0000;
    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc,
        uint pid, uint tid, uint flags);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    // SystemPowerCapabilities = 4. SYSTEM_POWER_CAPABILITIES.AoAc is the BOOLEAN at byte offset 20.
    [DllImport("powrprof.dll")]
    public static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength,
        IntPtr output, uint outputLength);
}
```

Registry values used above:

| Purpose | Key | Value | Type and data |
| --- | --- | --- | --- |
| Game priority at launch | HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<exe>\PerfOptions | CpuPriorityClass | DWORD 6 Above Normal or 3 High |
| Game I/O priority at launch | same key | IoPriority | DWORD 2 at most |
| GPU choice and flip model | HKCU\Software\Microsoft\DirectX\UserGpuPreferences | full exe path | REG_SZ "GpuPreference=2;SwapEffectUpgradeEnable=1;" |
| Windows game list | HKCU\System\GameConfigStore\Children\<GUID> | MatchedExeFullPath | REG_SZ |
| Game Mode | HKCU\Software\Microsoft\GameBar | AutoGameModeEnabled | DWORD 1 |
| Placebo leftovers to restore | HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile | SystemResponsiveness, NetworkThrottlingIndex | DWORD 20 and 10 are the defaults |
| Placebo leftover to restore | HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl | Win32PrioritySeparation | DWORD 2 is the client default |
| Placebo leftovers to restore | ...\Multimedia\SystemProfile\Tasks\Games | Affinity, Priority, Scheduling Category, SFIO Priority | DWORD 0, DWORD 2, REG_SZ Medium, REG_SZ Normal are the defaults |

The IFEO value meanings come from community documentation and Bitsum's "enforce by registry" feature, not from Microsoft. Grade C. Check them against a test process before shipping.

## Not verified

- The size of the battery and OEM power-mode penalty on laptops. The web-search budget ran out before I found a controlled test.
- The 7 to 17% X3D range comes from my earlier reading of HWBusters, Tom's Hardware and TechPowerUp. I didn't re-open those pages for this note.
- The 14 to 76% Efficiency mode figure is Windows Latest's reading of a Microsoft chart, not a game measurement.
- PowerSetActiveOverlayScheme and NtSetInformationProcess(ProcessIoPriority) are undocumented, though widely used.
- No independent benchmarks exist for ReviOS or for Process Lasso in games.

## Sources

Windows Game Mode and Game Bar
- https://learn.microsoft.com/en-us/training/modules/optimize-windows-gaming/4-performance-gaming-features
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/gamemode/game-mode-portal
- https://www.pcgamer.com/windows-10-game-mode-tested-good-for-minimum-fps-bad-for-multitasking/
- https://www.pcworld.com/article/406291/tested-windows-10s-game-mode-makes-unplayable-games-playable-sometimes.html
- https://www.techradar.com/news/windows-10-game-mode-gut-check-a-clear-benefit-youll-barely-notice
- https://www.igeeksblog.com/turning-off-windows-game-mode-improved-gaming-performance/

Booster tests and products
- https://www.ghacks.net/2015/05/23/do-game-boosters-improve-pc-gaming-performance/
- https://www.gamestar.de/artikel/game-booster-test,3383476.html
- https://www.gamestar.de/artikel/razer_game_booster_im_praxis_test,3008650.html
- https://www.pcgameshardware.de/Tools-Software-156186/Tests/Game-Booster-Nutzlose-Software-681891/
- https://insider.razer.com/razer-cortex-39/razer-cortex-power-plan-boost-default-settings-50206
- https://insider.razer.com/razer-cortex-39/razer-cortex-boost-tanks-frame-rate-52359
- https://www.malwarebytes.com/blog/detections/pup-iobit
- https://www.iobit.com/product-manuals/asc-help
- https://www.techspot.com/article/2503-cpu-multitasking-benchmark/

Process Lasso
- https://bitsum.com/apps/process-lasso/docs/algorithms/probalance/
- https://bitsum.com/apps/process-lasso/docs/help/anti-cheat/
- https://bitsum.com/apps/process-lasso/docs/rules/priorities/
- https://bitsum.com/bhp/
- https://community.bitsum.com/forum/index.php?msg=68846
- https://community.bitsum.com/forum/index.php?topic=4925.0
- https://bitsum.com/company-news/microsoft-announces-ultimate-performance-mode-to-prevent-micro-latencies-sound-familiar/

ISLC
- https://www.wagnardsoft.com/ISLC
- https://www.ghacks.net/2018/10/29/remove-stutter-in-windows-10-games-with-intelligent-standby-list-cleaner/

MSI Afterburner, RTSS, frame limiters, WinRing0
- https://blurbusters.com/gsync/gsync101-input-lag-tests-and-settings/11/
- https://forums.blurbusters.com/viewtopic.php?p=72633
- https://forums.ea.com/discussions/battlefield-v-en/re-anti-cheat-killed-overlay-msi-afterburner-and-rivatuner-statistics-server/6806332
- https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0
- https://www.neowin.net/news/windows-1110-is-flagging-winring0-on-your-pc-monitoring-fan-control-apps-heres-why/

NVIDIA
- https://www.techpowerup.com/review/nvidia-reflex-review-test-ldat-v2/3.html
- https://www.tomshardware.com/news/reflex-destroys-radeon-boost-low-latency
- https://www.tomshardware.com/pc-components/gpus/we-tested-nvidia-app-performance-problems-games-run-up-to-15-percent-slower-with-the-app
- https://www.tomshardware.com/pc-components/gpu-drivers/nvidia-has-a-fix-for-up-to-15-percent-gaming-performance-loss-caused-by-the-nvidia-app-disabling-feature-restores-performance
- https://www.techspot.com/news/105999-nvidia-app-hurting-performance-here-what-you-need.html
- https://www.tomshardware.com/news/nvidia-geforce-experience-settings-software,15491.html
- https://www.pcworld.com/article/393737/up-close-with-nvidias-dynamic-boost-feature-for-gaming-laptops.html

AMD
- https://www.amd.com/en/products/software/adrenalin/hypr-rx.html
- https://www.pcgamer.com/valve-warns-counter-strike-2-players-use-amds-anti-lag-feature-get-banned/
- https://www.tomshardware.com/news/counter-strike-2-check-amd-drivers-anti-lag-plus-prevent-bans
- https://hwbusters.com/cpu/amd-ryzen-9-7950x3d-core-parking-problem-solution/
- https://www.tomshardware.com/reviews/amd-ryzen-7-7800x3d-cpu-review/3
- https://www.techpowerup.com/review/ryzen-7800x3d-performance-preview/24.html
- https://www.techpowerup.com/review/amd-ryzen-7-7800x3d/28.html
- https://community.amd.com/t5/pc-processors/amd-3d-v-cache-performance-optimizer-amp-amd-ppm-provisioning/m-p/598238

Intel
- https://www.tomshardware.com/news/application-optimizer-31-percent-higher-fps-on-i9-14900k
- https://hothardware.com/reviews/intel-application-optimization-banishes-cpu-bottlenecks
- https://www.intel.com/content/www/us/en/support/articles/000091284/processors.html
- https://www.techpowerup.com/review/alder-lake-windows-10-performance/

OEM control centers, MUX, laptop power
- https://www.computerbase.de/artikel/notebooks/mux-switch-gaming-notebook-test.79844/
- https://jarrods.tech/what-is-a-mux-switch-for-gaming-laptops/
- https://www.laptopmag.com/features/the-mux-switch-is-overhyped-heres-why
- https://www.tomsguide.com/computing/gaming-laptops/i-test-gaming-laptops-and-this-is-how-i-get-better-performance-without-plugging-them-in
- https://www.dell.com/support/kbdoc/en-us/000306758/high-cpu-usage-in-alienware-command-center-6
- https://talosintelligence.com/vulnerability_reports/TALOS-2025-2150
- https://nvd.nist.gov/vuln/detail/CVE-2025-3464
- https://learn.microsoft.com/en-us/windows/win32/power/power-policy-settings
- https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/customize-power-slider

Lossless Scaling
- https://store.steampowered.com/app/993090/Lossless_Scaling/
- https://www.tomshardware.com/video-games/pc-gaming/lossless-scaling-3-update-touts-greatly-improved-latency-and-performance-universal-frame-gen-tool-boasts-24-percent-reduced-latency
- https://www.tomshardware.com/video-games/pc-gaming/offloading-lossless-scaling-frame-gen-to-secondary-gpu-eliminates-overhead

Debloat projects
- https://www.lttlabs.com/articles/2026/11/25/fix-windows-or-switch-to-linux
- https://www.pcgameshardware.de/Windows-Software-277633/News/Standard-gegen-Nano-Debloat-Gaming-Performance-1472429/
- https://winutil.christitus.com/dev/tweaks/
- https://github.com/ChrisTitusTech/winutil
- https://github.com/Atlas-OS/Atlas
- https://github.com/ntdevlabs/tiny11builder
- https://pureinfotech.com/tiny11-windows-11-performance-faster/

Recording overhead
- https://www.lttlabs.com/articles/2026/08/24/your-screen-recorder-wants-to-steal-your-frames

Timers and HPET
- https://www.anandtech.com/show/12678
- https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps
- https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod
- https://forums.blurbusters.com/viewtopic.php?p=110514

MMCSS, scheduler quanta, network tweaks
- https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service
- https://learn.microsoft.com/en-us/archive/blogs/markrussinovich/vista-multimedia-playback-and-network-throughput
- https://learn.microsoft.com/en-us/archive/blogs/embedded/master-your-quantum
- https://technet.microsoft.com/library/Cc976120
- https://learn.microsoft.com/en-us/troubleshoot/windows-server/networking/registry-entry-control-tcp-acknowledgment-behavior
- https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-tcp-socket-options
- https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socket.nodelay
- https://us.forums.blizzard.com/en/wow/t/is-disabling-nagles-algorithm-a-bad-idea/1962548

Spectre and Meltdown
- https://www.tomshardware.com/reviews/gaming-performance-meltdown-spectre-intel-amd,5457.html
- https://www.techspot.com/article/1554-meltdown-flaw-cpu-performance-windows/
- https://support.microsoft.com/help/4073119
- https://support.microsoft.com/en-us/topic/a255f612-2949-4373-a566-ff6f3f474613

VBS and HVCI
- https://www.tomshardware.com/news/windows-11-gaming-benchmarks-performance-vbs-hvci-security
- https://www.tomshardware.com/news/windows-vbs-harms-performance-rtx-4090
- https://www.digitaltrends.com/computing/are-windows-11-security-features-killing-gaming-performance/

RAM cleaners
- https://www.tweakhound.com/BadTweaks_pdfback/The%20Memory-Optimization%20Hoax%20_%20IT%20Pro.pdf
- https://www.howtogeek.com/171424/why-memory-optimizers-and-ram-boosters-are-worse-than-useless/
- https://devblogs.microsoft.com/oldnewthing/20211111-00/?p=105897
- https://github.com/henrypp/memreduct

EcoQoS, Efficiency mode, process information
- https://devblogs.microsoft.com/performance-diagnostics/reduce-process-interference-with-task-manager-efficiency-mode/
- https://devblogs.microsoft.com/sustainable-software/introducing-ecoqos/
- https://windowslatest.com/2022/02/22/interesting-details-of-windows-11s-performance-feature-efficiency-mode-revealed
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
- https://github.com/MicrosoftDocs/win32/blob/docs/desktop-src/ProcThread/quality-of-service.md

GPU preference, windowed games, IFEO
- https://support.microsoft.com/en-us/topic/3f006843-2c7e-4ed0-9a5e-f9389e535952
- https://www.elevenforum.com/t/change-graphics-performance-preference-for-apps-in-windows-11.5675/
- https://gist.github.com/HelderMagalhaes/899766e74da8cd3923fd47c41c07b320

Anti-cheat
- https://developer.valvesoftware.com/wiki/Valve_Anti-Cheat
- https://help.ea.com/en/articles/platforms/pc-ea-anticheat/

Frame-time measurement
- https://github.com/GameTechDev/PresentMon
