# Smart Boost research: anti-cheat compatibility and system safety

Date: 2026-12-05. Branch: `smart-boost`.

Scope. Which anti-cheats tolerate which booster actions, what Smart Boost must never touch, how to avoid harming Windows and the user's assistive, input, security and work tools, and how to make every change undoable after a crash, a sign-out or a power cut.

Method. I read the web sources listed at the end during this session and ran read-only checks on the dev machine: registry reads, service queries, `sc qfailure`, `icacls`, and the Windows SDK headers installed on the machine. I changed nothing on the machine and ran no boost.

Limits. The web search budget ran out before I could confirm component names for Denuvo Anti-Cheat and Activision Ricochet. Those, and a few other names I know from memory, are marked unverified. Anti-cheat internals change with every build, so every reverse-engineering result below describes one version at one point in time.

Evidence grades:

- strong: vendor or Microsoft documentation, or a fact I verified on this machine.
- moderate: one credible technical analysis, or consistent user reports with a vendor reply.
- weak: one anecdotal report, a search snippet I could not open, or my own inference.
- placebo: no measurable effect.
- harmful: evidence that it breaks games, Windows or the user's setup.

## The rules in short

Do:

1. Treat every game as protected by a kernel anti-cheat. Apply the same rules to every game. Detection only ever adds items to the keep list.
2. Build a keep list the user cannot override. It holds anti-cheat services, drivers and processes, their folders, the game's whole install folder, and its launcher.
3. Touch the game in two ways only. Before launch, use settings that Windows itself applies when the game starts, such as IFEO `PerfOptions`. While it runs, hold one handle with `PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE` to read its path and wait for it to exit.
4. Ask Windows before ending, trimming or tuning any process. Call `IsProcessCritical` and `GetProcessInformation(ProcessProtectionLevelInfo)`.
5. Stop services through the Service Control Manager only. Skip any service whose recovery action reboots the PC.
6. Write each change to a journal on disk before making it. Restore on game exit, from a watchdog, at sign-out or shutdown, and at the next logon.

Don't:

1. Don't close, kill, suspend, re-prioritize, re-pin, throttle, trim or stop anything that belongs to an anti-cheat.
2. Don't enumerate the game's modules or threads, read its memory, inject into it or hook its windows.
3. Don't close overlay or capture tools after the game has started.
4. Don't suspend processes. Don't use realtime CPU priority or critical I/O priority.
5. Don't change boot settings, VBS or Memory Integrity, Secure Boot, the TPM or Defender, and don't load kernel drivers.
6. Don't close screen readers, magnifiers, on-screen keyboards, IMEs, VPNs, password managers, remote-access tools or backup tools.
7. Don't stop update, installer or print services while they are working.
8. Don't act on a journal file that a standard user could have written.

## 1. How a kernel anti-cheat sees a booster

BattlEye, EAC, Vanguard and FACEIT each ship a kernel driver, a service and a module inside the game. The driver registers callbacks for process, thread and image-load events, and uses `ObRegisterCallbacks` to see every handle another process opens to the game. A pre-operation callback can narrow the rights the caller receives. Vanguard's driver loads at boot. BattlEye and EAC load theirs when the game starts. [s4dbrd]

What the sources say each part watches:

- Handle opens to the game. BattlEye's driver logs processes that open the game without authorization [tylerkenyon]. The EAC-EOS build that BishopTopG analyzed audits handle opens and keeps policy context, but in that build it returned the access mask unchanged [BishopTopG].
- Every process creation and exit, every thread creation and exit, and every image mapped into any process, system-wide [s4dbrd].
- Registry operations. The analyzed EAC-EOS build has one registry callback, at altitude 327530, that covers Run and RunOnce, services and Winsock catalogs [BishopTopG].
- File mapping. The EAC-EOS minifilter can fail an executable mapping with `STATUS_ACCESS_DENIED` [BishopTopG].
- Windows, overlays, processes and modules, scanned from inside the game. BattlEye's BE.dll runs these scans from modules the server pushes [tylerkenyon].
- Drivers. Vanguard compares loaded drivers with a blocklist and refuses to start the game if one matches [s4dbrd]. BattlEye compares each loaded image's PE timestamp with a hard-coded denylist. In the HAL authors' tests no new driver, even a signed one, could load while BattlEye was active [HAL paper].

### Process access rights, and what the anti-cheats leave

Values from `winnt.h` in the SDK installed on this machine (10.0.26100.0).

| Right | Value | BattlEye mask, HAL paper build | Needed for |
|---|---|---|---|
| PROCESS_TERMINATE | 0x0001 | kept | TerminateProcess |
| PROCESS_CREATE_THREAD | 0x0002 | removed | CreateRemoteThread |
| PROCESS_VM_OPERATION | 0x0008 | removed | VirtualProtectEx, WriteProcessMemory |
| PROCESS_VM_READ | 0x0010 | removed | ReadProcessMemory, module lists |
| PROCESS_VM_WRITE | 0x0020 | removed | WriteProcessMemory |
| PROCESS_DUP_HANDLE | 0x0040 | kept here, removed per tylerkenyon | DuplicateHandle |
| PROCESS_SET_QUOTA | 0x0100 | kept | EmptyWorkingSet, SetProcessWorkingSetSize |
| PROCESS_SET_INFORMATION | 0x0200 | kept | SetPriorityClass, SetProcessAffinityMask |
| PROCESS_QUERY_INFORMATION | 0x0400 | removed | older query calls, most NtQueryInformationProcess classes |
| PROCESS_SUSPEND_RESUME | 0x0800 | kept | NtSuspendProcess |
| PROCESS_QUERY_LIMITED_INFORMATION | 0x1000 | kept | QueryFullProcessImageName, GetProcessTimes, IsProcessCritical, GetProcessInformation |
| PROCESS_SET_LIMITED_INFORMATION | 0x2000 | kept | SetProcessInformation, for EcoQoS and memory priority |
| SYNCHRONIZE | 0x00100000 | kept | WaitForSingleObject |

The HAL paper's decompiled callback runs `DesiredAccess &= 0xFFFFFBC5` for user-mode handle requests when an internal condition holds. The paper does not explain the condition. The cleared bits are 0x43A: QUERY_INFORMATION, VM_WRITE, VM_READ, VM_OPERATION and CREATE_THREAD. The tylerkenyon analysis, probably of a different build, lists VM_READ, VM_WRITE, VM_OPERATION, CREATE_THREAD and DUP_HANDLE, plus THREAD_GET_CONTEXT and THREAD_SET_CONTEXT on game threads.

So BattlEye leaves SET_INFORMATION in the handle, and a booster could change the game's priority. It would also show up in BattlEye's log of handle openers. EAC games have answered Task Manager priority changes with an access-denied error for years [CPUCores Steam thread, 2018 to 2025], and Bitsum's FAQ says EAC blocks direct access to game processes [Bitsum FAQ]. Riot and FACEIT publish nothing about their callbacks. My reading: the only rights worth holding on a game are QUERY_LIMITED and SYNCHRONIZE, and anything Smart Boost wants to change about the game belongs in settings that Windows applies when the process starts.

For comparison, Microsoft lists the rights an ordinary process can never get to a protected process: PROCESS_ALL_ACCESS, CREATE_PROCESS, CREATE_THREAD, DUP_HANDLE, QUERY_INFORMATION, SET_INFORMATION, SET_QUOTA, VM_OPERATION, VM_READ, VM_WRITE, and the standard rights DELETE, READ_CONTROL, WRITE_DAC and WRITE_OWNER. QUERY_LIMITED still works. [MS access rights]

## 2. Per anti-cheat findings

| Anti-cheat | Components | Handle policy | Flagged or blocked | Grade |
|---|---|---|---|---|
| Riot Vanguard | `vgk.sys` kernel driver, boot start; `vgc` service, demand start; `vgtray.exe`. All under `C:\Program Files\Riot Vanguard\` on this PC | Not published | Must be running. Interaction Riot has not approved blocks play. Blocks vulnerable drivers. VAN 1067 kicks reported with a Process Lasso affinity rule | strong for vendor rules, moderate for VAN 1067 |
| Easy Anti-Cheat and EAC-EOS | `EasyAntiCheat_EOS` service at `C:\Program Files (x86)\EasyAntiCheat_EOS\`, legacy `EasyAntiCheat` service, `EasyAntiCheat_EOS.sys` minifilter driver, an `EasyAntiCheat` folder and bootstrapper in each game | Varies by build. One 2026 build audits without stripping. Priority changes often denied | EAC may counter priority changes or cause lag and crashes. Registry callback on Run/RunOnce, services, Winsock. Tools that touch game files block login | moderate |
| BattlEye | `BEService.exe` service, `BEDaisy.sys` driver dropped at launch and deleted at exit, `BEClient.dll` in the game | `& 0xFFFFFBC5` on user-mode handles; logs openers | Window, overlay, process and module scans. Driver denylist by PE timestamp | moderate |
| FACEIT | FACEIT client and service, `faceit.exe` and `faceitservice.exe` in Light Feather's list, plus a kernel driver whose name I did not verify | Not published | Ban for modifying or debugging the AC, macros, VM use. Warns on unknown software. Needs TPM 2.0, Secure Boot, IOMMU, Memory Integrity for some players | strong |
| EA Javelin | `EAAntiCheat.GameService.exe`, `EAAntiCheat.GameServiceLauncher.exe`, `C:\Program Files\EA\AC` | Not published | Shuts the game down when debuggers or conflicting software run. Errors 136 and 1053. Denylisted drivers and software. VPNs can interfere | strong |
| Valve Anti-Cheat | Runs in user mode inside Steam, no driver | n/a | Trusted Mode blocks unsigned interaction. AMD Anti-Lag+ detours led to bans | strong |
| Anti-Cheat Expert | `C:\Program Files\AntiCheatExpert\`; `SGuard64.exe`, `SGuardSvc64.exe` and its drivers from memory, unverified | Unknown | Nothing public found | weak |
| nProtect GameGuard | `GameMon.des`, `GameMon64.des`, `npggNT.des` in the game's `GameGuard` folder | Hides the game process | Terminates programs the vendor defines as cheats. Reported to block Process Explorer | moderate |
| XIGNCODE3 | `xhunter1.sys` driver; `x3.xem` files from memory | Unknown | Searches found nothing | weak |
| HoYoverse | `mhyprot2.sys` or `mhyprot3.sys`, from memory | Unknown | Nothing public found | weak |
| PunkBuster | `PnkBstrA` and `PnkBstrB` services, from memory | Unknown | Legacy | weak |
| Denuvo Anti-Cheat | Not verified, search budget ran out | Unknown | Unknown | none |
| Activision Ricochet | Kernel driver, name not verified | Unknown | OBS hook works with it | weak |
| Roblox Hyperion | In-process | Unknown | Blocked RTSS and MSI Afterburner, which stopped Roblox from launching | moderate |

### Riot Vanguard

The League of Legends Vanguard FAQ says Vanguard has to be running to play, that it starts at boot, and that turning it off means a restart before you can play again. The line that matters most for a booster says that uninstalling, exiting or interacting with Vanguard in a way Riot has not sanctioned stops you from playing. Vanguard tells the user through a Windows notification when it has blocked a vulnerable driver. [Riot FAQ]

The VAN incompatible-software article, dated 27 January 2026, names no programs. It tells the player to uninstall the software that owns the flagged `.sys` file, or delete the file, and to turn off VPNs and proxies for connection errors. [Riot VAN article]

A Bitsum forum thread from March to May 2026 describes VAN 1067 kicks mid-match on a Ryzen 9950X3D. The player had one Process Lasso rule, VALORANT's affinity set to CCD0, with ProBalance on by default. Earlier the same player had also set the Vanguard service's affinity. After two weeks without Process Lasso there were no VAN 1067 kicks. The player also saw TPM event errors 14 and 17, which muddies the picture. Bitsum's reply was to remove any rules Vanguard is sensitive to. [Bitsum forum 73326] One thread is thin evidence, but it fits Riot's own wording, so I treat affinity changes on Vanguard games as off limits.

OBS 31.0 switched to a new signing certificate for its game-capture hook, and both FACEIT and Vanguard rejected it until OBS 31.1. [OBS KB]

On this machine `vgk` is registered with Start=1, system start, and `vgc` with Start=3, demand start.

Never: stop `vgc`, unload `vgk`, close `vgtray.exe`, open Vanguard processes, or change the priority, affinity or CPU sets of VALORANT or League.

### Easy Anti-Cheat

Star Citizen's official EAC article says that when players raise game priority, EAC may counter the change or cause lag and crashes, and tells players to set `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\StarCitizen.exe\PerfOptions\CpuPriorityClass` to 3 instead. It also says any program that changes or interferes with the game files stops the login, however harmless it looks. [RSI]

The CPUCores developer wrote in 2018 that its high-priority launch option fails on every EAC game, and players report an access-denied error in Task Manager. A 2025 comment claims EAC patched the registry workaround. Nothing in the thread confirms that claim. [CPUCores thread]

BishopTopG's analysis of one `EasyAntiCheat_EOS.sys` build, signed 2026-08-27, found that the process and thread object callbacks returned the incoming access mask unchanged, so they observe handle opens instead of stripping rights. The same build has a registry callback for Run/RunOnce, services and Winsock, and a minifilter that can deny executable mappings. The author does not generalize beyond that build. [BishopTopG]

The title of a Microsoft Q&A thread about EasyAntiCheat_EOSSys and Bypass IO also shows the driver is a file system minifilter. I read only the title.

Never: stop the EAC service, close the bootstrapper, touch the game folder's files, or write Run/RunOnce keys or service settings while an EAC game runs.

### BattlEye

The HAL paper lists three parts. `BEService.exe` talks to the BattlEye server. `BEDaisy.sys` is written to disk when the game launches and deleted when the game process ends. `BEClient.dll` runs inside the game and works with the driver. The driver registers process, thread and image callbacks plus `ObRegisterCallbacks` for process and thread handles, for both creation and duplication. Its image-load callback compares the `TimeDateStamp` of each loaded image with a denylist of vulnerable drivers. [HAL paper]

The tylerkenyon analysis adds that BEDaisy logs unauthorized openers, that BE.dll runs signature, window and overlay checks, and that `BEService.exe` refuses to launch under test signing or a kernel debugger. It also notes BEDaisy uses `ZwSuspendThread` to freeze threads while it walks their stacks. [tylerkenyon]

A Razer Insider user claimed that BattlEye treats Razer Cortex's polling of services as malicious. Nobody from Razer or BattlEye answered in what I could see. [Razer Insider, search snippet] This is weak evidence, but cheap to respect: don't re-enumerate services in a loop while a game runs.

Never: stop `BEService`, load a driver during play, or open the game beyond QUERY_LIMITED.

### FACEIT

FACEIT's cheat-policy article bans cheats, macros such as no-recoil or bunny-hop scripts, exploits, attempts to debug or modify the FACEIT anti-cheat, running the anti-cheat in a virtual machine or cloud gaming service, and ban evasion. It lists as safe: VibranceGUI, game font changes, `.cfg` changes such as autobuy binds, Simple radar, Timer Resolution and Intelligent standby list cleaner. For other software, the article says the anti-cheat will probably warn that the program cannot run alongside it. [FACEIT cheats]

The requirements article makes TPM 2.0 and Secure Boot mandatory from 25 November 2025, says IOMMU is already required for many players, and asks some players to turn on Memory Integrity. FACEIT combines IOMMU with VBS against DMA cheats. [FACEIT requirements]

A FanControl discussion title asks whether FACEIT is the only anti-cheat that blocks the PawnIO driver. I read only the title.

Never: touch FACEIT processes, or touch VBS, Memory Integrity, Secure Boot or the TPM.

### EA Javelin

From EA's help page [EA help]:

- It installs to `C:\Program Files\EA\AC`, runs `EAAntiCheat.GameService.exe` and `EAAntiCheat.GameServiceLauncher.exe`, and needs Windows 10 20H1, build 19041, or newer.
- Javelin shuts down the game and its own services when it sees cheat tools, debuggers or other conflicting software.
- Error 136 means background software or a system setting blocked Javelin while it started. EA's fix is to close overlays, hardware monitoring tools and peripheral software, then try a clean boot.
- Error 1053 means the Javelin Windows service did not respond or start in time.
- Software and drivers on its denylist get named in the error. Examples it lists: `ltmdm64.sys` (Agere modem), `asrdrv101.sys` (ASRock RGB), `msio64.sys` (ASUS Aura), `alsysio64.sys` (Core Temp), `cpuz141_x64.sys` (CPU-Z), `dbutil_2_3.sys` (Dell), `winring0x64.sys` (EVGA Precision XOC). Updating the software usually fixes it.
- DiscSoft products may not run alongside the game. It names Daemon Tools, reWASD, Catch!, Astroburn and iSCSI.
- Some VPN and proxy software makes Javelin run incorrectly.
- Expired or unsigned drivers loading at launch: turn on Secure Boot.

Players reported Battlefield 2042 season 6 blocking RTSS and MSI Afterburner. Those are forum posts, not EA statements. [EA forums]

For Smart Boost, error 1053 means don't stop services or hog the disk while an EA game starts its anti-cheat service. Error 136 means Light Feather itself must never look like conflicting software. It should not hold handles to the game or inject anything.

### Valve Anti-Cheat

On 13 October 2023 Valve warned CS2 players that AMD's Anti-Lag+, which works by detouring engine DLL functions, would get them VAC banned. Valve said it would reverse those bans after AMD shipped an update. AMD pulled the driver. A later CS2 update checks for those AMD drivers at startup. [PC Gamer; Tom's Hardware] This is the clearest public case of legitimate, signed software getting players banned for hooking a game.

CS:GO's Trusted Mode became the default in July 2020 and blocks third-party software from interacting with the game unless it is signed. [PC Gamer 2020] OBS's knowledge base adds that CS2 allows injection only when launched with `-allow_third_party_software`. [OBS KB]

### nProtect GameGuard, XIGNCODE3 and the rest

Wikipedia describes GameGuard as using rootkit techniques. It hides the game process, monitors memory, terminates programs that the game vendor and INCA define as cheats, and blocks some DirectX and Windows API calls. [Wikipedia] Users report it blocks Process Explorer. [Comodo forum, snippet] Light Feather never needs to fight it; it closes tools itself.

For XIGNCODE3 my searches returned nothing usable. A public BYOVD repository has a tool named Xhunter1-Killer, which at least confirms the `xhunter1` driver name.

OBS's table shows its hook working with Anti-Cheat Expert, miHoYo's anti-cheat, Blizzard's anti-cheat, Ricochet, Equ8 and nProtect GameGuard across versions. That says these anti-cheats allowlist signed hooks; it says nothing about boosters.

### Where the never-touch list comes from

Hard-coded names go stale. Build the list at boost time from:

1. `HKLM\SYSTEM\CurrentControlSet\Services\*`, reading `ImagePath` (REG_EXPAND_SZ), `Start` (REG_DWORD) and `Type` (REG_DWORD). Match service names and image paths against: `vgk`, `vgc`, `\Riot Vanguard\`, `EasyAntiCheat`, `EasyAntiCheat_EOS`, `BEService`, `BEDaisy`, `\BattlEye\`, `FACEIT`, `\EA\AC\`, `EAAntiCheat`, `\AntiCheatExpert\`, `GameGuard`, `npgg`, `XIGNCODE`, `xhunter`, `mhyprot`, `PnkBstr`. Add `denuvo` and Ricochet's driver once verified.
2. The game's install root. Walk up from the game exe to its library folder: `steamapps\common\<game>`, the Epic manifest's `InstallLocation`, `Riot Games\<game>`, and so on. Keep everything under it. Today's path fragments miss games in custom folders such as `E:\MyGames\`, so a GameGuard or XIGNCODE helper there could be closed.
3. The launcher that started the game, and its install folder.
4. Fixed folders: `C:\Program Files\Riot Vanguard\`, `C:\Program Files (x86)\EasyAntiCheat_EOS\`, `C:\Program Files (x86)\EasyAntiCheat\`, `C:\Program Files (x86)\Common Files\BattlEye\`, `C:\Program Files\EA\AC\`, `C:\Program Files\AntiCheatExpert\`.

Everything on this list is excluded from closing, from the guard, from the service-stop list even when the user ticks it, from trimming, and from priority, affinity, CPU-set and EcoQoS changes.

## 3. Third-party tools: are they safe, and why

### Process Lasso

Bitsum says Process Lasso only adjusts processes from the outside and never touches their memory. Asked whether it gets players banned, the FAQ says there has never been a single case. That is a vendor claim, but I found no ban report either. [Bitsum FAQ]

Bitsum's anti-cheat page says protected games stop other software, Process Lasso included, from opening their processes. It offers three workarounds, in order. First, put the affinity rule on the launcher, since children inherit it. Second, Enforce By Registry for priorities, which Windows applies at process creation, so it works on processes nobody can open later. Third, System Reserved CPU Sets, which the page calls drastic and system-wide, and which stay in the registry until removed. [Bitsum anti-cheat page]

Bitsum also says critical I/O priority cannot be applied to any process because Windows reserves it for paging, and that anti-cheat can block I/O priority changes too. [Bitsum forum 40232] Its FAQ does not recommend hard throttling, which suspends threads, and says ProBalance excludes security software. [Bitsum FAQ]

Verdict: safe from bans as far as public evidence goes. It can break Vanguard sessions through affinity rules. Light Feather should copy the creation-time priority method and leave the affinity rules alone.

### Razer Cortex

Razer's FAQ says Game Booster does not change hardware settings. According to Razer's forum, auto-boost does not work for EAC games and you should boost manually before launching. [Razer forum, snippet] One player's Fortnite crashed with a security violation about 20 seconds after launch, and the crashes stopped when they uninstalled Cortex and came back when they reinstalled it. Razer support replied, but the scrape showed no fix. [Razer Insider 55642] Another thread claims BattlEye flagged Cortex's service polling, and a third claims a VALORANT hardware ban; I could read only the titles and snippets. Cortex's launcher service runs on this machine.

Verdict: no confirmed ban, several unexplained anti-cheat conflicts. The likely triggers are its in-game FPS overlay and its polling and killing of processes while a game runs. Light Feather should not repeat either pattern during play. If Cortex's booster is active, Light Feather should not also close apps or switch power plans; two tools fighting over the same state is a bug factory.

### MSI Afterburner and RTSS

RTSS draws its on-screen display by loading `RTSSHooks64.dll` into the game. Anti-cheats generally allow it, but there are exceptions. Players reported Battlefield 2042 season 6 blocking it [EA forums]. Roblox's Hyperion blocked RTSS and Afterburner, so Roblox would not launch [Roblox devforum]. TechSpot's download page warns that some online games' anti-cheat may restrict the OSD and block connection while RTSS runs. In my sources these are blocks, not bans.

Closing Afterburner and RTSS mid-game crashed Monster Hunter World three times in a row. The reply explains that closing RTSS unloads its DLL from the game, the game later expects the module, and it crashes. Their advice was to never close overlay apps while the game is open. [TechPowerUp]

Verdict: safe in most games. Keep it running. Never close it while the game runs.

### Discord overlay

I found no source that confirms a ban or a block for Discord's overlay specifically. A Blizzard forum user asked whether a Discord-like DLL overlay would trigger anti-cheat and got no answer in the snippet. An EA forum user wrote that EA AC games block third-party programs. Discord's overlay is a signed hook like RTSS and OBS, and those are allowlisted by certificate.

Verdict: generally safe, weak evidence. Treat it like RTSS: never close Discord while a game runs, because the overlay DLL lives inside the game.

### OBS Studio

OBS's game capture injects a signed hook. Anti-cheats exempt it by certificate. When OBS 31.0 shipped a new certificate, FACEIT and Vanguard stopped trusting the hook until OBS 31.1, and EAC needs game developers to adopt an updated EAC module. Valve allows the injection only under `-allow_third_party_software`. Window and display capture do not inject. [OBS KB]

Verdict: safe when up to date. Never close OBS while it records or streams; that loses the user's work.

## 4. What Smart Boost may do to a protected game

| Action | Mechanism | Handle to the game | Anti-cheat risk | Verdict |
|---|---|---|---|---|
| CPU priority | IFEO `PerfOptions\CpuPriorityClass` written before launch | none | low | allowed with journal, benchmark first |
| CPU priority | `SetPriorityClass` on the running game | SET_INFORMATION | medium, logged or denied | avoid |
| Realtime priority | IFEO value 4 or `REALTIME_PRIORITY_CLASS` | either | medium | avoid, harmful |
| Affinity or CPU sets | `SetProcessAffinityMask`, `SetProcessDefaultCpuSets`, launcher inheritance | SET_INFORMATION or none | high on Vanguard | avoid on kernel-AC games |
| EcoQoS or memory priority on the game | `SetProcessInformation` | SET_LIMITED_INFORMATION | medium | avoid |
| Working-set trim of the game | `EmptyWorkingSet` | SET_QUOTA | medium | avoid |
| Power plan | `PowerSetActiveScheme` | none | none | allowed |
| Windows Game Mode | HKCU `Software\Microsoft\GameBar\AutoGameModeEnabled` | none | none | allowed |
| GPU preference | HKCU `Software\Microsoft\DirectX\UserGpuPreferences`, value named by exe path | none | none | allowed, the GPU report decides value |
| Timer resolution | per-process request on Windows 11 | none | none, FACEIT lists Timer Resolution as safe | the CPU report decides |
| Close background apps before launch | `WM_CLOSE`, then end windowless helpers | none | none | allowed, with keep classes |
| Close apps during play | same | none | low, but overlays crash games | only for apps outside every keep class |
| Watch for game exit | `OpenProcess(0x1000 + 0x100000)` and wait | QUERY_LIMITED, SYNCHRONIZE | low | allowed |
| Read the game's path | `QueryFullProcessImageNameW` | QUERY_LIMITED | low | allowed |
| List the game's modules or threads | Toolhelp module or thread snapshots, `EnumProcessModulesEx` | VM_READ | high | never |

IFEO details. The key is `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<exe name>\PerfOptions`, value `CpuPriorityClass` REG_DWORD: 1 Idle, 2 Normal, 3 High, 5 BelowNormal, 6 AboveNormal. Open it with `RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)` so a 32-bit build cannot land in the WOW6432Node view. The key is global per exe name. A game called `client.exe` or `game.exe` would drag every same-named exe on the PC along with it, so skip IFEO for generic names. Windows supports per-path scoping through `UseFilter` and numbered subkeys holding `FilterFullPath`; `notepad.exe` uses it on this machine. I could not confirm that `PerfOptions` is honored under a filter subkey, so test that in a VM before relying on it. Never write `Debugger`, `GlobalFlag`, `VerifierDlls` or `MitigationOptions`. Those are injection and persistence tricks that security tools alert on; Elastic ships a detection rule for IFEO injection, which I saw only as a search result title.

What priority buys. Microsoft says to use HIGH_PRIORITY_CLASS with care and to almost never use REALTIME_PRIORITY_CLASS, because realtime threads interrupt the system threads that handle mouse and keyboard input and background disk flushing. [MS scheduling priorities] High priority only matters when something else competes for the CPU. After Smart Boost closes background apps, I expect the gain to be small and game-dependent. That puts it in the could column, decided by the benchmark loop, not on by default.

## 5. Not harming Windows

### Critical processes

Microsoft's bug check page says that a critical process ending forces a bug check, and lists csrss.exe, wininit.exe, logonui.exe, smss.exe, services.exe, conhost.exe and winlogon.exe as built-in critical processes. [MS bug check 0xEF] Other processes can mark themselves critical. Don't rely on a name list; ask Windows:

- `IsProcessCritical(HANDLE, PBOOL)` in kernel32, Windows 8.1 or later, needs only PROCESS_QUERY_LIMITED_INFORMATION. [MS IsProcessCritical]
- `GetProcessInformation(h, ProcessProtectionLevelInfo, &info, 4)`, Windows 8 or later. `ProcessProtectionLevelInfo` is 7 in the `PROCESS_INFORMATION_CLASS` enum in `processthreadsapi.h`. The struct holds one DWORD. Any value other than `PROTECTION_LEVEL_NONE` (0xFFFFFFFE) means a protected process. The SDK on this machine defines WINTCB_LIGHT 0, WINDOWS 1, WINDOWS_LIGHT 2, ANTIMALWARE_LIGHT 3, LSA_LIGHT 4, WINTCB 5, CODEGEN_LIGHT 6, AUTHENTICODE 7, PPL_APP 8, SAME 0xFFFFFFFF, NONE 0xFFFFFFFE. [MS PROCESS_PROTECTION_LEVEL_INFORMATION; local WinBase.h]

### Services that reboot the PC when their process dies

`sc qfailure` on this machine, read-only:

| Service | Failure action |
|---|---|
| RpcSs | REBOOT after 60 s |
| DcomLaunch | REBOOT after 60 s |
| BrokerInfrastructure | REBOOT after 120 s, three times |
| Winmgmt | RESTART after 120 s, then 300 s |
| Audiosrv | RESTART after 60, 120, 180 s |
| WinDefend | RESTART after 1, 10, 60 s |

Killing the svchost that hosts RpcSs restarts the computer a minute later. Light Feather already leaves everything under `C:\Windows` alone, which covers svchost. Third-party services can also be set to reboot, so read `SERVICE_CONFIG_FAILURE_ACTIONS` before stopping any service and skip it when any action is `SC_ACTION_REBOOT` (2). Stop services with `SERVICE_CONTROL_STOP` through the SCM only. A clean stop does not fire failure actions, while `TerminateProcess` on the service's process does. Microsoft also warns that `TerminateProcess` ends a process unconditionally and can leave DLL global state damaged. [MS TerminateProcess]

### Processes to leave alone even though nothing stops you

- `dwm.exe`. Killing it resets composition. Games can lose their device and crash. Never trim it either.
- `audiodg.exe`. Ending or trimming it glitches or kills audio until Audiosrv restarts it.
- `csrss.exe`, `lsass.exe`, `wininit.exe`, `winlogon.exe`, `services.exe`, `smss.exe`: critical or protected.
- `fontdrvhost.exe`, `sihost.exe`, `ctfmon.exe`, `TextInputHost.exe`, `StartMenuExperienceHost.exe`, `ShellExperienceHost.exe`: shell and input. They live under `C:\Windows`, so today's rule already keeps them.
- Any process running elevated in the user's session. Installers, firmware and BIOS updaters, disk tools and driver setups run elevated. Read `GetTokenInformation(TokenElevation)` and skip elevated ones. Today they are closed like any other app.

### The memory trim

`MemoryTweak.Trim` (`src/Tweaks/ShellTweak.cs:172-175`) skips only processes whose verdict is "kept". Processes with the Protected verdict, meaning Windows, session-0 services and other users, are not "kept", so it opens them with `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA` and empties their working sets. That includes `dwm.exe`, `audiodg.exe`, and anti-cheat services such as `vgc.exe`, `EasyAntiCheat_EOS.exe` and `BEService.exe` while they run. Opening an anti-cheat service with SET_QUOTA is the kind of interaction Riot calls unsanctioned. The memory report (`memory-storage-io.md`) already argues the trim does not help performance. From the safety side it should go, or shrink to Light Feather's own process.

## 6. Things a boost must not break

Today `ProcessScanner.Classify` gives every user-session process outside `C:\Windows`, Defender and the keep lists the verdict Close (`src/Core/ProcessScanner.cs:123-128`). `AppCloser.Run` sends `WM_CLOSE` to apps with visible windows and calls `TerminateProcess` on everything else without asking (`src/Tweaks/AppCloser.cs:43-66`). Tray apps have no visible top-level window, so they are terminated outright. That default is the root of most risks in this section. I would flip it for Smart Boost. Close only apps the user ticked, or apps that measurably use CPU, GPU, memory or disk and sit outside every keep class below. Ask windowed apps with `WM_CLOSE`. Terminate a windowless process only when it is on a curated closable list.

### Accessibility

- Ask Windows whether a screen reader is active: `SystemParametersInfoW(SPI_GETSCREENREADER = 0x0046, 0, out bool, 0)`.
- Ask whether high contrast is on: `SystemParametersInfoW(SPI_GETHIGHCONTRAST = 0x0042, size, ref HIGHCONTRAST, 0)` with `HIGHCONTRAST { uint cbSize; uint dwFlags; IntPtr lpszDefaultScheme; }`, then check `dwFlags & HCF_HIGHCONTRASTON (0x1)`.
- Read the registered assistive technologies. `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Accessibility\ATs\<key>` holds `ATExe` (REG_SZ), which Windows reads to tell whether the AT is running, and `StartExe` (REG_SZ, full path). `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Accessibility\Configuration` is a comma-separated REG_SZ of the ATs set to run for this user. [MS AT registration] This machine has Narrator, Magnify, osk, VoiceAccess, LiveCaptions, EoaExperiences and sapisvr registered.
- Add third-party names that may not register: `nvda.exe`, `nvda_slave.exe`, JAWS `jfw.exe`, ZoomText, Dragon `natspeak.exe` and `dragonbar.exe`. These names are from memory; confirm them before shipping.

Rules. Never close an AT process. When a screen reader runs, skip the explorer restart and the visual tweaks; the user navigates through the shell. When high contrast is on, skip wallpaper and visual-effect changes. NVDA has no visible top-level window most of the time, so the current code would terminate it mid-session. A blind user would lose speech until gaming mode ends.

### Text input and IMEs

- Keep `ctfmon.exe` and `TextInputHost.exe`. Both are under `C:\Windows` and already safe.
- Keep `TabTip.exe`, the touch keyboard and handwriting panel. It lives at `C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe`, outside `C:\Windows`, and it runs on this machine. The current code would treat it as a windowless background app and terminate it.
- Keep third-party IME servers. List the TSF text services under `HKLM\SOFTWARE\Microsoft\CTF\TIP\{CLSID}`, read `HKCR\CLSID\{CLSID}\InprocServer32` (default value, REG_SZ) for each, and keep any process whose exe sits in one of those DLL folders. That catches Google Japanese Input, Sogou and similar. This machine has 21 TIPs registered.

### Windows Hello and credentials

These are Windows services Light Feather does not stop today: `WbioSrvc`, `NgcSvc`, `NgcCtnrSvc`, `VaultSvc`, `KeyIso`, `SamSs`, `SCardSvr`. Put them on the hard deny-list anyway, so a future change that stops more services cannot reach them. Never close the camera's frame server or vendor face and fingerprint helpers.

### VPN clients

Closing a VPN's tray app can drop the tunnel, or trip a kill switch that cuts all traffic, mid-match. Riot treats turning off a VPN as the player's own step, and EA warns VPNs can upset Javelin, so a VPN should change only by the user's hand, never as a side effect of a boost. [Riot VAN article; EA help] Detect tunnels with `System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()`, looking at `NetworkInterfaceType.Tunnel` or `Ppp` and descriptions containing "TAP-Windows", "WireGuard" or "Wintun". Keep processes in the same folder as a running service's `ImagePath`, which covers the GUI of service-based VPNs. Windscribe's service runs at automatic start on this machine, and its tray app would be terminated today. Never stop `RasMan`, `IKEEXT`, `PolicyAgent`, `BFE`, `mpssvc`, `Dnscache`, `nsi` or `Dhcp`.

### Password managers

KeePass minimized to the tray has no visible window. Terminating it loses unsaved database changes. 1Password, Bitwarden, KeePassXC and the browser-based ones lose autofill until reopened. Keep them by name and folder.

### Backup and sync software

Windows' own backup services, `VSS`, `swprv`, `wbengine`, `SDRSVC` and `fhsvc`, run from `C:\Windows`, so the current add-on service list already excludes them. Third-party backup services such as Macrium, Veeam, Acronis and Backblaze can show up as "Add-on" services the user may tick. Deny them by name and description keywords such as backup, sync, snapshot, image and vss. Before closing any process, sample `GetProcessIoCounters` twice, a second apart, and skip the process if it wrote more than about 2 MB per second; that is a backup, an export or a copy. Sync clients like OneDrive, Dropbox and Google Drive resume after being closed, but close them politely, not with `TerminateProcess`.

### BitLocker

Microsoft lists, among other causes, these BitLocker recovery triggers: changes to the boot manager, turning off or clearing the TPM, a TPM self-test failure, firmware upgrades, and changes to the PCRs used by the TPM validation profile. [MS BitLocker recovery] Smart Boost has no business near any of those. No `bcdedit`, no firmware or TPM settings, and `BDESVC` goes on the deny-list.

### Windows Update and installers

- `IUpdateInstaller.IsBusy`, created from ProgID `Microsoft.Update.Installer`, reports whether an install or uninstall is running. [MS IsBusy]
- The `Global\_MSIExecute` mutex exists while Windows Installer runs an execute sequence. Microsoft also gives a second test: the Windows Installer service is busy when the `dwControlsAccepted` member that `QueryServiceStatusEx` returns for `msiserver` equals `SERVICE_ACCEPT_SHUTDOWN` (0x4). [MS _MSIExecute]
- The `TrustedInstaller` service running, or `TiWorker.exe` present, means component servicing is active.

When any of these is true, don't stop `wuauserv`, `UsoSvc`, `BITS`, `DoSvc` or `msiserver`, don't close elevated processes, and stop the guard from re-stopping update services. Tell the user why the boost did less. Pending-reboot flags, such as `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending`, `...\WindowsUpdate\Auto Update\RebootRequired` and `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\PendingFileRenameOperations`, are worth a warning but don't need to block the boost. None were set on this machine.

`ClickToRunSvc` is on the curated stop list. My belief, unverified, is that open Office apps depend on it, so skip it while any Office app runs.

### Printing

Before stopping `Spooler`, check for jobs. The simplest .NET 4.8 way is WMI: `new ManagementObjectSearcher("SELECT JobId FROM Win32_PrintJob")` from System.Management, which ships with the framework. The alternative is `EnumPrinters` and `EnumJobs` from winspool.drv. Skip the stop when any job exists. Spooler is disabled on this machine, which shows users do change these by hand; never change a service's start type.

### Remote desktop and game streaming

`GetSystemMetrics(SM_REMOTESESSION = 0x1000)` returns nonzero inside a Remote Desktop session. In that case skip the explorer restart, the wallpaper and effect changes, and the power plan switch. Register for `WM_WTSSESSION_CHANGE` (0x02B1) with `WTSRegisterSessionNotification` to notice remote connects mid-boost. Never close AnyDesk, TeamViewer, Parsec, Sunshine, RustDesk or Chrome Remote Desktop host processes, and never stop `TermService`, `UmRdpService` or `SessionEnv`.

## 7. A crash-safe restore journal

### What can go wrong

| Event | What stays changed | What happens today | What is needed |
|---|---|---|---|
| Light Feather killed from Task Manager | services, power plan, HKCU values, IFEO, maybe no explorer | `active.json` stays; nothing restores until the user opens Light Feather again; with the shell closed the user has no taskbar | a watchdog restores within seconds and restarts explorer |
| Crash inside a step | part of the step | records are saved after each step; services stopped in a crashed services step are not recorded, because `snap.StoppedServices` is assigned after all stops finish (`ServiceTweak.cs:137`) | an intent record before each single change |
| Game crashes or the player quits | everything | stays boosted until the user exits | restore on game exit, after a grace period |
| Sign-out | services, power plan, IFEO are system-wide; HKCU stays in the user hive | stays boosted; closed apps are not reopened because the session stamp changed | restore at session end, and again at next logon |
| Shutdown with Fast Startup | Microsoft says fast startup logs off user sessions but keeps the system session and saves the kernel image to `hiberfil.sys`. Services live in the system session, so I infer stopped services stay stopped after power-on. Not tested | stays boosted | logon restore |
| Restart | automatic services come back; manual ones start on demand; power plan, HKCU and IFEO stay | stays boosted | logon restore |
| Power loss or blue screen | as restart, plus a half-written journal | `Store.Save` writes a temp file then `File.Replace`, which is atomic for the rename but not flushed to disk | write-through appends and a reader that ignores a torn last line |
| Restore itself interrupted | part of the restore | the journal is deleted only at the end; restarting services is idempotent | mark each item undone as it completes |
| Journal planted or edited by a standard user | whatever it names | the elevated app trusts it | ACL, owner check, validation |

This machine has `HiberbootEnabled=1`, so a normal Shut down here is a fast-startup shutdown. [MS fast startup]

### Format

Use JSON Lines, one record per line, append-only, in `%ProgramData%\LightFeather\journal\active.jsonl`:

```
{"seq":1,"op":"begin","boostId":"...","user":"S-1-5-21-...","session":3,"bootUtc":"...","enteredUtc":"...","game":"C:\\...\\game.exe","watchdogPid":1234}
{"seq":2,"op":"intent","kind":"service","target":"WSearch","before":{"state":"running"}}
{"seq":3,"op":"done","ref":2}
{"seq":4,"op":"intent","kind":"ifeo","target":"game.exe","before":{"keyExisted":false,"value":null}}
{"seq":5,"op":"done","ref":4}
{"seq":6,"op":"undone","ref":4}
{"seq":7,"op":"end"}
```

Each line also carries a CRC32 of its text. The reader stops at the first line that fails to parse or match its CRC, which handles a torn write.

### Write protocol

1. Append the `intent` record with the before-state, then flush to the disk, then make the change, then append `done`.
2. Open the file with `new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough)` and call `fs.Flush(true)` after each line. `Flush(true)` calls `FlushFileBuffers`. No P/Invoke needed.
3. For a full rewrite, such as compaction, write a temp file, `Flush(true)`, then `MoveFileExW(tmp, dst, MOVEFILE_REPLACE_EXISTING 0x1 | MOVEFILE_WRITE_THROUGH 0x8)`. Both flags are verified in the local `WinBase.h`. `File.Replace` has no write-through.
4. Keep the restore idempotent. Never record "after" values to restore; always restore the earliest before-state per target.

### Restore algorithm

1. Take the named mutex `Global\LightFeatherRestore` so two restores never run at once.
2. Check the journal's owner and ACL, described below. If it fails the check, restore only items that are safe no matter who wrote them, and log the rest.
3. Group intents by target and keep the earliest before-state.
4. Undo in reverse order of `seq`:
   - service: if before was running and it is now stopped, `StartService`, wait up to 15 s. Start in reverse stop order so dependencies come up first. Never change start types.
   - power: re-activate the old scheme GUID if it still exists, else Balanced `381b4222-f694-41f0-9685-ff5bb260df2e`. Restore the overlay.
   - ifeo: if the value existed, write the old value; otherwise delete it, and delete `PerfOptions` and the exe key when Light Feather created them and they are empty.
   - hkcu: only in the same user's session. Compare the SID in the `begin` record.
   - shell: if explorer is not running in the session, start it de-elevated.
   - apps: reopen only in the same session, de-elevated, as today.
5. Append `undone` after each item. An item that fails stays pending, and the journal stays for the next trigger.
6. Delete the journal only when every intent is undone or recorded as impossible.

### Triggers

1. Game exit. Hold a `PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE` handle to the game and wait on it. When it ends, wait about 15 s in case the launcher restarts it after a patch or the anti-cheat bootstrapper hands over to the real exe. Then restore.
2. Watchdog. At boost start, launch `LightFeather.exe --watch <pid> <creationTime>`. It inherits elevation from the elevated parent, opens the main process with SYNCHRONIZE and waits. If the main process ends while the journal is open, it restores, restarting explorer first. A headless `--enter` that exits on purpose must tell the watchdog through the journal; otherwise the watchdog would undo the boost at once.
3. Session end. Handle `WM_QUERYENDSESSION` (0x0011) and `WM_ENDSESSION` (0x0016) in the main form. `lParam` carries `ENDSESSION_LOGOFF` (0x80000000), `ENDSESSION_CRITICAL` (0x40000000) or `ENDSESSION_CLOSEAPP` (0x1). Call `ShutdownBlockReasonCreate(hWnd, "Restoring your settings")`, restore HKCU values, the wallpaper, effects and the power plan, then `ShutdownBlockReasonDestroy`. Keep it to a few seconds. Services can wait for the logon trigger.
4. Next logon. A Task Scheduler task with a logon trigger for the user and RunLevel HighestAvailable runs `LightFeather.exe --restore-if-needed`, which does nothing when no journal exists. Create it with `schtasks.exe /Create /TN "Light Feather\Restore" /XML <file> /F` and remove it on uninstall. It is persistent configuration, so create it when the user turns on gaming mode for the first time and say so in the UI. Don't use HKLM RunOnce instead. Microsoft documents that it runs only when a member of Administrators logs on, and that apps must not keep recreating RunOnce entries. [MS Run and RunOnce] The analyzed EAC build also watches Run and RunOnce, so writing there around game time invites attention.

`RegisterApplicationRestart` is no substitute for the watchdog. The system restarts an app only after it has run 60 seconds, and after a crash or hang it asks the user first. [MS RegisterApplicationRestart] It also does nothing for a Task Manager kill.

### Protecting the journal

`icacls` on this machine shows `C:\ProgramData` granting `BUILTIN\Users:(CI)(WD,AD,WEA,WA)` and `CREATOR OWNER` full control, and `%ProgramData%\LightFeather` inheriting full control for the signed-in user. So a process at the user's normal, non-elevated level can create or rewrite `active.json`. The elevated app then acts on it. `ServiceTweak.Start` (`src/Tweaks/ServiceTweak.cs:162-187`) starts every service name the file lists with no checks, so a planted journal can make the admin process start services such as `RemoteRegistry` or `WinRM`. The registry restore writes only HKCU DWORDs and reopened apps start de-elevated, so those paths do not cross the privilege boundary.

Fix:

1. On the first elevated start, give the folder an admin-owned, protected DACL. In .NET: `DirectorySecurity.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))`, `SetAccessRuleProtection(true, false)`, then FullControl for SYSTEM and Administrators and ReadAndExecute for Users, all with `ContainerInherit | ObjectInherit`, then `Directory.SetAccessControl`. The SDDL equivalent is `O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)`.
2. Before trusting a journal, read its owner with `File.GetAccessControl(path).GetOwner(typeof(SecurityIdentifier))`. Accept only Administrators or SYSTEM.
3. Validate entries anyway. Start a service only when it exists, the journal recorded it as running before, and it is on the curated list or was a user-ticked add-on at boost time. Never start a service that is disabled now.
4. Non-elevated mode should never write a journal that the elevated mode will act on.

### P/Invoke and .NET 4.8 pieces

```csharp
const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000;
const int  ProcessProtectionLevelInfo = 7;          // PROCESS_INFORMATION_CLASS, processthreadsapi.h
const uint PROTECTION_LEVEL_NONE = 0xFFFFFFFE;
const uint SPI_GETSCREENREADER = 0x0046, SPI_GETHIGHCONTRAST = 0x0042, HCF_HIGHCONTRASTON = 0x1;
const int  SM_REMOTESESSION = 0x1000;
const int  WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016, WM_WTSSESSION_CHANGE = 0x02B1;
const uint MOVEFILE_REPLACE_EXISTING = 0x1, MOVEFILE_WRITE_THROUGH = 0x8;
const uint SERVICE_QUERY_CONFIG = 0x0001, SERVICE_QUERY_STATUS = 0x0004, SERVICE_STOP = 0x0020;
const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;      // SC_ACTION_REBOOT = 2
const uint SERVICE_ACCEPT_SHUTDOWN = 0x4;

[DllImport("kernel32.dll", SetLastError = true)]
static extern bool IsProcessCritical(IntPtr hProcess, out bool critical);            // Windows 8.1+

[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetProcessInformation(IntPtr hProcess, int infoClass,
    out uint protectionLevel, uint size);                                            // size 4, Windows 8+

[DllImport("user32.dll", SetLastError = true)]
static extern bool SystemParametersInfoW(uint action, uint param, out bool value, uint winIni);

[StructLayout(LayoutKind.Sequential)]
struct HIGHCONTRAST { public uint cbSize; public uint dwFlags; public IntPtr lpszDefaultScheme; }

[DllImport("user32.dll", SetLastError = true)]
static extern bool SystemParametersInfoW(uint action, uint param, ref HIGHCONTRAST value, uint winIni);

[DllImport("user32.dll")]
static extern int GetSystemMetrics(int index);

[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string reason);

[DllImport("user32.dll", SetLastError = true)]
static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern bool MoveFileExW(string existing, string replacement, uint flags);

[StructLayout(LayoutKind.Sequential)]
struct IO_COUNTERS {
    public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
    public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
}
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS counters);

[StructLayout(LayoutKind.Sequential)]
struct SC_ACTION { public int Type; public uint Delay; }
[StructLayout(LayoutKind.Sequential)]
struct SERVICE_FAILURE_ACTIONS {
    public uint dwResetPeriod; public IntPtr lpRebootMsg; public IntPtr lpCommand;
    public uint cActions; public IntPtr lpsaActions;                                 // SC_ACTION[cActions]
}
[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern bool QueryServiceConfig2W(IntPtr service, uint infoLevel, IntPtr buffer,
    uint bufferSize, out uint bytesNeeded);
```

Notes on these:

- `bool` in these signatures marshals as a 4-byte Win32 BOOL by default, which is what `IsProcessCritical` and `SPI_GETSCREENREADER` expect.
- `SERVICE_FAILURE_ACTIONS` with `LayoutKind.Sequential` and `IntPtr` fields gets the right padding on both x86 and x64. Call `QueryServiceConfig2W` once with a null buffer to learn the size, then again with `Marshal.AllocHGlobal`.
- Windows Update busy check without a type library: `var t = Type.GetTypeFromProgID("Microsoft.Update.Installer"); var o = Activator.CreateInstance(t); bool busy = (bool)t.InvokeMember("IsBusy", BindingFlags.GetProperty, null, o, null); Marshal.FinalReleaseComObject(o);`
- MSI busy check: `Mutex m; bool exists = Mutex.TryOpenExisting(@"Global\_MSIExecute", MutexRights.Synchronize, out m);`. An `UnauthorizedAccessException` also means it exists, so treat it as busy.
- Elevation of another process: `OpenProcessToken(h, TOKEN_QUERY 0x8, out tok)` and `GetTokenInformation(tok, TokenElevation = 20, out int elevated, 4, out _)`.

## 8. Gaps in the current code

Each item is something to change for Smart Boost. Line numbers are from the `smart-boost` branch on 2026-12-05.

1. Journal crash window. `ServiceTweak.Stop` assigns `snap.StoppedServices` only after every stop finishes (`src/Tweaks/ServiceTweak.cs:133-138`), and `GamingMode.Enter` saves after each step. A crash during the services step leaves stopped services unrecorded. With Fast Startup on, they stay stopped until a real restart.
2. No automatic restore. Restore happens only when the user opens Light Feather and exits gaming mode. There is no watchdog, session-end handler or logon task. If the shell was closed and Light Feather dies, the user has no taskbar.
3. Journal trust. The folder ACL lets the signed-in user's unelevated processes write `active.json`, and `ServiceTweak.Start` starts any service it names (`src/Tweaks/ServiceTweak.cs:162-187`).
4. Default verdict Close. `ProcessScanner.Classify` makes Close the fallback (`src/Core/ProcessScanner.cs:128`), and `AppCloser.Run` terminates windowless targets without asking (`src/Tweaks/AppCloser.cs:48-66`). That covers NVDA, TabTip, third-party IMEs, VPN and password-manager tray apps, backup agents and remote-access tools.
5. No critical, protected or elevation check. `IsProtected` (`src/Core/ProcessScanner.cs:166-174`) relies on session, path and names. Add `IsProcessCritical`, the protection level and token elevation.
6. Anti-cheat services can be ticked. `ServiceTweak.List` offers any running service outside `C:\Windows` as an add-on (`src/Tweaks/ServiceTweak.cs:43-57`). That includes `vgc`, `EasyAntiCheat_EOS`, `BEService`, FACEIT, EA AC, VPN and backup services.
7. Anti-cheat keep list is user-overridable and path-fragile. `GamingNames` and `GamingPaths` in `src/Core/Defaults.cs:25-71` mark anti-cheat as "kept by default", and a user rule can still close it. The fragments miss games in custom folders, so a GameGuard or XIGNCODE helper there would be closed, or killed by the guard after its 8 s grace (`src/Core/Guard.cs:240-244`).
8. Memory trim reaches protected and anti-cheat processes (`src/Tweaks/ShellTweak.cs:172-175`).
9. The guard re-runs the service stop every 10 ticks, which re-enumerates all services every 20 seconds while the game runs, and it does not check whether Windows Update is installing.
10. Accessibility. The explorer restart and visual changes run even when a screen reader or high contrast is on.
11. Standard accounts. On a standard account, elevation through an admin's credentials runs Light Feather as the admin, so the HKCU tweaks land in the admin's hive, not the player's. Worth a check in the design.

What the current code already gets right, and Smart Boost should keep:

- It leaves session 0, other users, `C:\Windows`, Defender and processes with an unreadable path alone.
- `ProcessScanner.Kill` re-checks the creation time, so a reused PID is never killed.
- `AppCloser` asks windowed apps first and leaves apps that still show a window, which is usually a save prompt.
- `ServiceTweak.CanStart` refuses to stop services it could not start again, and it never changes start types.
- Reopened apps start with a borrowed, unelevated user token.
- When `TerminateProcess` fails with access denied, the guard does not retry every two seconds.

## 9. Read-only facts from this machine

- Windows 11 Enterprise, build 26300. SDK 10.0.26100.0 is installed. I used its headers to check every constant in this report.
- `vgk`: kernel driver, Start=1, running. `vgc`: Start=3, stopped at the time of the check. `EasyAntiCheat_EOS`: Start=3, stopped. No BattlEye, FACEIT, EA AC, ACE, GameGuard or XIGNCODE services were registered.
- `CortexLauncherService` (Razer Cortex) running. `WindscribeService` (VPN) at automatic start, running.
- Reboot-on-failure services: RpcSs, DcomLaunch, BrokerInfrastructure.
- `HiberbootEnabled=1` (Fast Startup on), `HibernateEnabled=1`.
- No IFEO `PerfOptions` keys exist. IFEO for `notepad.exe` uses `UseFilter` with `FilterFullPath` subkeys.
- Seven AT registrations. 21 TSF text services. `ctfmon`, `TabTip` and `TextInputHost` running; `TabTip.exe` is installed under `Common Files\microsoft shared\ink`.
- `Spooler` disabled and stopped. Xbox Live services disabled.
- `%ProgramData%\LightFeather` holds `config.json` and `log.txt`, with no active journal. The signed-in user has inherited full control over the folder.
- No pending-reboot flags.

## 10. What to test, and where

Never run a real boost on the dev machine; it would close the Claude app and the user's apps. Use `--dry-run`, unit tests with fake process tables, or a VM or spare PC.

Tests worth writing, in a VM with snapshots:

1. Kill Light Feather from Task Manager mid-boost, including while the shell is closed. Expect the watchdog to restore within seconds.
2. Sign out, shut down with Fast Startup, power on, sign in. Check whether stopped services are still stopped before the logon task runs. This settles the inference in section 7.
3. Pull the power during the services step. Check the journal parses and the restore finishes.
4. Plant a journal as a standard user. Expect the elevated app to refuse it.
5. Run NVDA, a third-party IME, KeePass in the tray, a WireGuard tunnel, a print job and an MSI install during a boost. Expect all of them to survive, and the busy checks to hold off the right steps.
6. Set IFEO `PerfOptions` under a `UseFilter` subkey and check whether Windows applies it.
7. With an anti-cheat game installed on a test account, run a boost and check for kicks or errors. Only on a throwaway account; a ban test on a real account is not worth it.

## 11. Sources

Read during this session:

- [s4dbrd] How kernel anti-cheats work. https://s4dbrd.github.io/posts/how-kernel-anti-cheats-work/ . Callback types, VM rights stripping, Vanguard boot driver and driver blocklist.
- [HAL paper] Battling The Eye: Exploring the Anti-Cheat Techniques of BattlEye. https://hal.science/hal-05482209/document , also https://dl.acm.org/doi/10.1145/3733817.3762701 . BattlEye components, `& 0xFFFFFBC5` mask, driver denylist by PE timestamp.
- [tylerkenyon] https://github.com/tylerkenyon/battleye-reversal-analysis and https://github.com/tylerkenyon/battleye-reversal-analysis/blob/main/docs/02_Ring0_Callbacks_DMA_and_Comparison.md . Stripped rights, opener logging, BE.dll scans, thread suspension during stack walks.
- [BishopTopG] https://github.com/BishopTopG/all-about-eac . One EAC-EOS build: audit-only object callbacks, registry callback, minifilter.
- [Riot FAQ] https://support.riotgames.com/en-us/league-of-legends/performance/riot-vanguard-faq-league-of-legends . Must be running, unsanctioned interaction, restart to re-enable, driver block notifications.
- [Riot VAN article] https://support.riotgames.com/en-us/valorant/performance/van-incompatible-software , redirected from https://support-valorant.riotgames.com/hc/en-us/articles/48441713812755-VAN-Incompatible-Software . Dated 27 January 2026.
- [Bitsum forum 73326] https://community.bitsum.com/forum/index.php?msg=73326 . VAN 1067 with Process Lasso rules, 2026.
- [Bitsum forum 40232] https://community.bitsum.com/forum/index.php?msg=40232 . Critical I/O priority reserved for paging; anti-cheat blocks I/O priority changes.
- [Bitsum anti-cheat page] https://bitsum.com/apps/process-lasso/docs/help/anti-cheat/ . Launcher inheritance, Enforce By Registry, System Reserved CPU Sets.
- [Bitsum FAQ] https://bitsum.com/pl-faq/ . EAC blocks direct access, no ban cases, outside adjustments only, hard throttling not recommended.
- [RSI] https://support.robertsspaceindustries.com/hc/en-us/articles/4412276152343-Easy-Anti-Cheat-Troubleshooting . EAC and CPU priority, IFEO workaround.
- [Testsquadron] https://testsquadron.com/threads/eac-blocking-process-priority-set-to-high-permanent-workaround.19280/ . The same IFEO workaround from players, 2021.
- [CPUCores thread] https://steamcommunity.com/app/384300/discussions/0/3315110799619684351/ . Priority changes fail on EAC games, 2018 to 2025.
- [FACEIT cheats] https://support.faceit.com/hc/en-us/articles/360015788779-What-is-deemed-to-be-a-cheat . Ban list and safe list.
- [FACEIT requirements] https://support.faceit.com/hc/en-us/articles/22851956652956-Known-issues-with-Anti-Cheat-Requirements . TPM 2.0, Secure Boot, IOMMU, Memory Integrity.
- [EA help] https://help.ea.com/en/articles/platforms/pc-ea-anticheat/ , reached from https://help.ea.com/en-ca/help/pc/ea-anticheat . Errors 136 and 1053, denylist, DiscSoft, VPNs, Secure Boot.
- [OBS KB] https://obsproject.com/kb/capture-hook-certificate-update . Hook certificate table per anti-cheat, updated 2025-06-03.
- [TechPowerUp] https://www.techpowerup.com/forums/threads/game-crashing-with-rtsshook64-dll-has-unloaded-in-event-viewer-driver-issue-game-issue-or-rivatuner-issue.310456/post-5046405 . Closing RTSS mid-game crashes the game.
- [Razer Insider 55642] https://insider.razer.com/razer-support-45/razer-cortex-keeps-setting-of-fortnite-s-security-violation-and-crashes-the-game-55642 . Fortnite security violation with Cortex installed.
- [EA forums] https://forums.ea.com/discussions/battlefield-v-en/re-anti-cheat-killed-overlay-msi-afterburner-and-rivatuner-statistics-server/6806332 . Players on anti-cheat blocking Afterburner and RTSS.
- [Wikipedia] https://en.wikipedia.org/wiki/NProtect_GameGuard . GameGuard behavior.
- [MS access rights] https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights
- [MS PROCESS_PROTECTION_LEVEL_INFORMATION] https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ns-processthreadsapi-process_protection_level_information
- [MS PROCESS_INFORMATION_CLASS] https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ne-processthreadsapi-process_information_class
- [MS GetProcessInformation] https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocessinformation
- [MS IsProcessCritical] https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-isprocesscritical
- [MS bug check 0xEF] https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/bug-check-0xef--critical-process-died
- [MS fast startup] https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/distinguishing-fast-startup-from-wake-from-hibernation
- [MS RegisterApplicationRestart] https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-registerapplicationrestart
- [MS Run and RunOnce] https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys
- [MS AT registration] https://learn.microsoft.com/en-us/windows/win32/winauto/ease-of-access---assistive-technology-registration
- [MS IsBusy] https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nf-wuapi-iupdateinstaller-get_isbusy
- [MS _MSIExecute] https://learn.microsoft.com/en-us/windows/win32/msi/-msiexecute-mutex
- [MS BitLocker recovery] https://learn.microsoft.com/en-us/windows/security/operating-system-security/data-protection/bitlocker/recovery-overview
- [MS TerminateProcess] https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess
- [MS scheduling priorities] https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities

Seen only as search results, titles or snippets. Weak evidence; cited where noted:

- Valve and AMD Anti-Lag+: https://www.pcgamer.com/uk/valve-warns-counter-strike-2-players-use-amds-anti-lag-feature-get-banned/ , https://www.tomshardware.com/news/counter-strike-2-check-amd-drivers-anti-lag-plus-prevent-bans , https://hothardware.com/news/amd-antilag-cs2-bans
- CS:GO Trusted Mode: https://www.pcgamer.com/csgos-trusted-mode-anticheat-system-is-live-but-its-causing-problems , https://www.gamingonlinux.com/2020/07/trusted-mode-is-now-live-for-everyone-in-counter-strike-global-offensive/page=1
- Razer Cortex: https://insider.razer.com/razer-support-45/razer-cortex-not-working-well-with-certain-games-34233 , https://insider.razer.com/general-discussion-6/anti-cheat-flagging-software-as-unauthorized-modification-or-software-41919 , https://insider.razer.com/razer-support-45/valorant-hardware-id-ban-due-to-razer-cortex-24612 , https://mysupport.razer.com/app/answers/detail/a_id/6104 (returned no content)
- RTSS and anti-cheat: https://devforum.roblox.com/t/rtss-msi-afterburner-blocked-by-hyperion/3274953 , https://forums.ea.com/discussions/battlefield-2042-technical-issues-en/re-new-anticheat-broke-all-3rd-party-app-support/6968925 , https://www.techspot.com/downloads/6183-rivatuner-statistics-server.html
- Overlays and EAC: https://forums.unrealengine.com/t/whitelisting-a-third-party-accessibility-overlay-with-eac-where-do-i-even-start/2710123 , https://us.forums.blizzard.com/en/overwatch/t/integrity-question-will-this-overlay-get-players-banned/670648 , https://forums.ea.com/discussions/apex-legends-technical-issues-en/ea-javelin-anticheat-incompatible-software/13783537
- GameGuard: https://forums.comodo.com/t/cfp-and-mmos/221228 , https://windowsreport.com/windows-10-gameguard-error/
- XIGNCODE3 driver name: https://github.com/BlackSnufkin/BYOVD/tree/main/Xhunter1-Killer
- EAC-EOS minifilter: https://learn.microsoft.com/en-us/answers/questions/3934968/file-system-filter-easyanticheat-eossys-does-not-s
- FACEIT and PawnIO: https://github.com/Rem0o/FanControl.Releases/discussions/3537
- WinRing0 flagged by Defender: https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0
- Vanguard and HWiNFO: https://www.hwinfo.com/forum/threads/incompatibility-with-riot-vanguard-anti-cheat.6356
- IFEO detection rule: https://www.elastic.co/guide/en/security/8.4/image-file-execution-options-injection.html
- Bitsum on Process Lasso and anti-cheat: https://community.bitsum.com/forum/index.php?msg=41992 , https://forums.ea.com/discussions/battlefield-6-general-discussion-en/will-process-lasso-really-get-me-banned/12870441

Not verified, search budget exhausted: Denuvo Anti-Cheat service, driver and process names; Activision Ricochet driver name; ACE, mhyprot, XIGNCODE3 and PunkBuster process names beyond those cited; third-party screen reader exe names; whether IFEO `PerfOptions` works under `UseFilter`; whether boot-trigger scheduled tasks run after a Fast Startup power-on.
