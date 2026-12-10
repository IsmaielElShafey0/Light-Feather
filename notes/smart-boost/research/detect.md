# Game detection and "what does this game need" for Smart Boost

Research key: `detect`.

Scope: how Light Feather (C#, .NET Framework 4.8, P/Invoke only, elevated, 64-bit because `Prefer32Bit` is false) can (a) notice cheaply and reliably that a game started, and (b) work out which other processes, services and drivers that game needs, so Smart Boost can close or limit everything else and put it all back afterwards.

Evidence labels used below:

- **[MS]** Microsoft documentation or Windows SDK headers.
- **[Local]** observed or measured read-only on the dev machine (Windows 11 build 26300, i7-11800H, RTX 3060 Laptop, 284 to 297 processes, about 4,400 threads). No state was changed.
- **[Vendor]** the software maker's own support pages.
- **[Community]** forums, wikis, GitHub projects. Useful, lower confidence.
- **[Unverified]** from my own knowledge, not confirmed in this session. The shared web-search budget ran out near the end of the session, so a few launcher and anti-cheat names carry this label. Check them on a machine that has the software before hard-coding them.

## Bottom line

1. **Decide "is this a game" mostly from static, cheap evidence**, and use runtime signals as tie-breakers:
   - the exe is inside an install library (Steam, Epic, GOG, EA, Ubisoft, Battle.net, Riot, Rockstar, Xbox) or matches a library path pattern;
   - Steam itself says the game is running (`HKCU\Software\Valve\Steam\RunningAppID`);
   - Windows' own game list knows the exe (`HKCU\System\GameConfigStore\Children`, `%LOCALAPPDATA%\Microsoft\GameDVR\GameMRU\LocalMruGameList.json`, `KnownGameList.bin`);
   - the exe folder has an engine fingerprint (`UnityPlayer.dll` plus `<name>_Data\`, `*-Win64-Shipping.exe`, DLSS/XeSS/FSR DLLs);
   - an anti-cheat bootstrapper points at the exe (`EasyAntiCheat\Settings.json` `"executable"`).
2. **Runtime graphics signals are weak on their own.** On this idle machine 19 processes had `d3d11.dll` and 20 had `dxgi.dll` loaded, and none of them was a game (Explorer, Start, Search, text input host, Edge WebView2, Electron apps, the NVIDIA overlay, Alienware FX, Killer). NVIDIA's capture hook `nvspcap64.dll` sat inside 4 of them. Full-screen foreground and GPU 3D load also fire for browsers, video players, wallpaper engines and slide shows.
3. **Windows already keeps a per-user game list with per-game dependencies.** `GameConfigStore\Children` holds, for each recognised game, the matched exe path, last launch time, Xbox title ID, and for some games a `ProcessDependencies` list (Overwatch, Diablo III, Heroes of the Storm: `battle.net.exe`, `battle.net helper.exe`, `audiodg.exe`, `dwm.exe`). That is the same idea as `GameModeConfiguration.RelatedProcessNames` in Microsoft's game list API, which ordinary apps cannot call. Read this data. Do not write it.
4. **Watch processes with `EnumProcesses` diffing at 1 Hz**, not a Toolhelp snapshot every 2 s: 0.09 ms against 5.8 ms per call measured here. Add a `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` hook and `RegNotifyChangeKeyValue` on Steam's key for instant triggers. Start an ETW session (Microsoft-Windows-Kernel-Process) only while a boost is active, because Microsoft asks apps not to keep cross-process trace sessions running on customer machines. Do not use WMI `__InstanceCreationEvent ... WITHIN 1`, which is documented as resource-intensive polling.
5. **"What the game needs"** is the union of:
   - the game's process tree and install folder;
   - the launcher chain above it;
   - a per-platform table of processes and services;
   - a per-anti-cheat table;
   - the owners of overlay DLLs inside the game (or of overlay apps that are running, when the game hides its modules);
   - apps in active use (audio playing, microphone or camera open, VPN tunnel up);
   - drivers and peripheral software (existing `Defaults.cs` lists);
   - Windows' own `ProcessDependencies` for that game.
6. **Treat anti-cheat as untouchable.** Never stop, kill, suspend or re-prioritise anti-cheat services, processes or drivers. Never open `PROCESS_VM_READ` handles to a game protected by kernel anti-cheat; its module list is hidden anyway. `PROCESS_QUERY_LIMITED_INFORMATION` is enough for path, start time, parent PID and command line, verified here.
7. **The microphone and camera "in use" registry flag goes stale.** Two old Discord versions on this machine still show `LastUsedTimeStop = 0` from September 2025 and January 2026 while Discord is not running. Only trust an entry when a process with that exact path is running and started before `LastUsedTimeStart`.

## Facts from the dev machine (read-only checks)

| Item | Observed |
|---|---|
| Process count, enumeration cost | 286 processes. Median per call over 60 runs: `EnumProcesses` 0.09 ms, `NtQuerySystemInformation(SystemProcessInformation)` 3.6 ms (536 KB buffer), `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` 5.8 ms. |
| Limited-access queries | `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` then `NtQueryInformationProcess` with `ProcessBasicInformation` (parent PID) and with class 60 `ProcessCommandLineInformation` both returned STATUS_SUCCESS for Explorer and an Electron app. |
| Windows game list (registry) | `HKCU\System\GameConfigStore`: 91 `Children` (79 Type 1, 12 Type 2), 87 `Parents`. Root values: `GameDVR_Enabled`=0, `GameDVR_FSEBehaviorMode`=0, `GameDVR_FSEBehavior`=2, `GameDVR_HonorUserFSEBehaviorMode`=0, `GameDVR_DXGIHonorFSEWindowsCompatible`=0, `GameDVR_EFSEFeatureFlags`=0, `Win32_AutoGameModeDefaultProfile` (40 bytes), `Win32_GameModeRelatedProcesses` (624 bytes, all zero except the first byte). |
| Windows game list (files) | `%LOCALAPPDATA%\Microsoft\GameDVR\KnownGameList.bin` (1,848,932 bytes, written 2026-09-21) and `GameMRU\LocalMruGameList.json` (12 recent titles). Nothing under `C:\Windows\broadcastdvr`. |
| Game Bar | `HKCU\Software\Microsoft\GameBar`: `AutoGameModeEnabled`=1, `AllowAutoGameMode`=1. `C:\Windows\System32\GameBarPresenceWriter.exe` is registered as an out-of-process WinRT server (`ActivationType`=1). |
| Steam | `HKCU\Software\Valve\Steam`: `SteamPath`, `SteamExe`, `RunningAppID`=0 (no game running), `Apps\<appid>\Running`=0. `libraryfolders.vdf` lists only the C: library (apps 228980, 431960, 4262460). `D:\SteamLibrary` is not in it: it has only a `libraryfolder.vdf` marker and 3 manifests (Goose Goose Duck, 3D Aim Trainer, Wallpaper Alive). Folders with no manifest: Crab Game and The Finals (both empty now), War Thunder (`launcher.exe`, `gaijin_downloader.exe`), BOMBANANA! Demo, Steam Controller Configs. `appcache\appinfo.vdf` magic 0x07564429 (format v29). |
| Epic | No `Manifests` folder (no Epic game installed). `LauncherInstalled.dat` has an empty list. Services `EpicOnlineServices` and `EpicGamesUpdater`: manual, stopped. |
| Riot | `%ProgramData%\Riot Games\RiotClientInstalls.json` maps the VALORANT folder to `RiotClientServices.exe`. `Metadata\valorant.live\valorant.live.product_settings.yaml` has `product_install_full_path`, `product_install_root` and `dependencies: vanguard: true`. |
| Anti-cheat | Driver `vgk` running, start type System. Service `vgc` manual, stopped. Service `EasyAntiCheat_EOS` manual, stopped. Goose Goose Duck ships `EasyAntiCheat\Settings.json` with `"executable": "Goose Goose Duck.exe"` and `"wait_for_game_process_exit": "true"`, plus `GGDLauncher.exe`. |
| Xbox | No `.GamingRoot` or `XboxGames` on C: or D:. 197 packages, none with `MicrosoftGame.config`. `XblAuthManager`, `XblGameSave`, `XboxGipSvc`, `XboxNetApiSvc` are set to Disabled on this machine. |
| Non-game Steam apps | Wallpaper Engine (431960) and Wallpaper Alive (2003310) are installed through Steam. The "Wallpaper Engine Service" runs `C:\WINDOWS\system32\wallpaperservice64.exe` (a third-party exe in System32) with `-p ...\wallpaper_engine\wallpaper64.exe`. Wallpaper Engine's root has a generic `launcher.exe`, like War Thunder. |
| Engine fingerprints | Goose Goose Duck and ROB RUN: `UnityPlayer.dll`, `GameAssembly.dll`, `<name>_Data`, `il2cpp_data`, `steam_api64.dll`, `EOSSDK-Win64-Shipping.dll`. 3D Aim Trainer: a 160 MB Electron launcher `3dat.exe` with the Unity game in `resources\bin\3D Aim Trainer.exe`. VALORANT: `VALORANT-Win64-Shipping.exe`, `D3D12Core.dll`. Wallpaper Engine: `steam_api64.dll`, `vulkan-1.dll`, `libcef.dll`. Wallpaper Alive: `vulkan-1.dll`. |
| Graphics DLLs at idle | `d3d11.dll` in 19 processes, `dxgi.dll` in 20, `d3d9.dll` in 4, `nvspcap64.dll` in 4, none of them games. No process had `d3d12.dll`, `vulkan-1.dll` or `opengl32.dll` loaded. |
| GPU counters | 317 `GPU Engine` instances (70 of them `engtype_3D`). Native PDH collect plus format of all instances: 0.7 ms median. Dedicated VRAM at idle: dwm 720 MB, Claude 213 MB, Explorer 67 MB, NVIDIA Overlay 58 + 50 MB. |
| Notification state | `SHQueryUserNotificationState` = 5 (`QUNS_ACCEPTS_NOTIFICATIONS`) with the desktop window (`Progman`, owned by Explorer) in the foreground. |
| Microphone and camera | ConsentStore `microphone`: 13 packaged + 142 NonPackaged entries. `webcam`: 12 + 36. Latest real microphone use 2026-12-01 (Discord, then VALORANT, i.e. in-game voice). Two stale Discord entries with `LastUsedTimeStop` = 0. 136 of 149 microphone entries have `PersistedInDatabase`=1, yet the timestamps are still updated in the registry on this build. |
| Audio sessions | 4 render and 3 capture endpoints. At idle only system-sound sessions and one inactive app session. `GetProcessId` on a system-sound session returns 0x0889000D (`AUDCLNT_S_NO_SINGLE_PROCESS`). |
| ETW providers | `Microsoft-Windows-Kernel-Process` {22FB2CD6-0E7B-422B-A0C7-2FAD1FD0E716}, keywords PROCESS 0x10, THREAD 0x20, IMAGE 0x40. Event 1 ProcessStart is at version 4 on this build (Windows 11 added a mitigations field). Event 15 is ProcessRundown. `Microsoft-Windows-DXGI` {CA11C036-0102-4A2D-A6AD-F03CFED5D3C9}, `Microsoft-Windows-D3D9` {783ACA0A-790E-4D7F-8451-AA850511C6B9}, `Microsoft-Windows-DxgKrnl` {802EC45A-1E99-4B83-9920-87C98277BA9D}, `Microsoft-Windows-Win32k` {8C416C79-D49B-4F01-A467-E56D3AA8234C}. |

## 1. How Windows itself decides that something is a game

Microsoft does not document the detection rules. The Game Mode training page only says "Windows automatically enables and disables Game Mode for most games" [MS]. Users can tick **Remember this is a game** in Game Bar (Win+G); community guides say the checkbox is missing when Windows already recognises the app [Community]. The read-only inspection below shows the moving parts.

### 1.1 `HKCU\System\GameConfigStore\Children\<GUID>` [Local]

| Value | Type | Count of 91 | Meaning (observed) |
|---|---|---|---|
| `Type` | DWORD | 91 | 1 = Win32 exe (79), 2 = packaged app (12). |
| `Revision` | DWORD | 91 | 2691 on every Type 1 entry, 2 on every Type 2 entry. Looks like the known-list revision. |
| `Flags` | DWORD | 91 | 0x11 (21 entries): exes that actually ran here and matched. 0x33 (45): mostly entries for games never installed here (h1z1, fifa17, bf1, overwatch, gta5, tslgame, witcher3); also Roblox, which did run. 0x231 (13): entries that carry an `ExeParentDirectory` constraint (Assetto Corsa, GRID, FFX). 0x15 (12): all Type 2 entries. Bit meanings are undocumented; treat them as opaque. |
| `Parent` | BINARY | 91 | A DPAPI blob (header `01 00 00 00 d0 8c 9d df 01 15 d1 11 8c 7a 00 c0 4f c2 97 eb`, the DPAPI provider GUID). `CryptUnprotectData` / `ProtectedData.Unprotect(..., CurrentUser)` decrypts it to the lower-case exe name (`h1z1.exe`, `warframe.x64.exe`, `valorant-win64-shipping.exe`) for Type 1, or the AUMID for Type 2 (`clipchamp.clipchamp_yxz26nhyzhsrt!app`). |
| `GameDVR_GameGUID` | SZ | 79 | The entry's GUID inside `KnownGameList.bin`. |
| `TitleId` | SZ | 73 | Xbox title ID in decimal (VALORANT 1856764962). |
| `MatchedExeFullPath` | SZ | 22 | Full path of the exe that matched, written when the game actually ran. |
| `LastAccessed` | QWORD | 22 | FILETIME of the last launch. |
| `ExeParentDirectory` | SZ | 19 | Folder-name constraint copied from the known list ("Battlefield", "Grand Theft Auto V", "RESIDENT EVIL 7", "muck", "Binaries"). |
| `ProcessDependencies` | MULTI_SZ | 9 | `name|flag` items: `audiodg.exe|1`, `battle.net.exe|8`, `battle.net helper.exe|8`, `dwm.exe|8`. These are Windows' per-game "related processes". |
| `UtmItemId` | SZ | 4 | Either the GUID of another entry, or `W~<path>`. |
| `WorkingDirectory` | SZ | 3 | Last folder segment of the exe path. |

`Parents\<40 hex chars>` keys each hold one MULTI_SZ `Children` value listing child GUIDs.

All 12 Type 2 entries are non-games: WinToys, LinkedIn, Clipchamp, MyDell, App Installer, Get Help, Power BI, Power Automate, Phone Link, Cross Device settings, NVIDIA Control Panel, Killer Control Center. They look like packaged apps that Windows evaluated and recorded as not games (inference).

What this tells Light Feather:

- **Matching is by exe name, optionally constrained by parent folder name.** It produces both false positives and false negatives:
  - False positive: `C:\Program Files (x86)\ndm\ndm.exe` (a download manager) matched a game entry ("ndm", TitleId 2113933946) and appears in the MRU list.
  - False positive: a second, unrelated exe called `Valorant.exe` in a Downloads folder got the VALORANT TitleId.
  - False negative: `ROB RUN.exe` (installed through Steam, played, used the microphone) is not in the known list.
  - Not yet matched: The Finals' `discovery.exe` is in the known list but has no `Children` entry, because it has not run since.
- **Entries with `MatchedExeFullPath` + `LastAccessed` are the useful ones**: Windows saw that exact exe running and called it a game. Read `MatchedExeFullPath` as plain text; DPAPI is only needed for the exe names of entries that never ran here, which are of little use.
- **`ProcessDependencies` is free "needs" data.** It is the registry form of `GameModeConfiguration.RelatedProcessNames`, which Microsoft describes as gaming-related processes and utilities that are not affected by Game Mode [MS]. Few games carry it (Blizzard titles, PUBG, Farming Simulator, FFXIV here), so it is a supplement, not a source.

Hypothesis, not verified: the 0x33 entries for games never installed on this PC (h1z1, fifa17, bf1, the Blizzard titles with dependencies) are defaults seeded into new user profiles. `HKU\.DEFAULT` has none; checking `C:\Users\Default\NTUSER.DAT` would need a hive load, which was not done.

### 1.2 `KnownGameList.bin` [Local, Community]

- Location: `%LOCALAPPDATA%\Microsoft\GameDVR\KnownGameList.bin`. A Windows forum thread also mentions a copy under the Windows BCastDVR folder [Community]; there is none on this build.
- Undocumented binary list of UTF-16 records. Each record holds an entry GUID, a decimal TitleId, one or more lower-case exe names, optional folder hints ("common", "Win64", the game's folder) and sometimes a display name ("NBA 2K26", "Gunfire Reborn"). About 10,800 `.exe` occurrences.
- **Exact lookup that works:** each exe name is preceded by one UTF-16 code unit equal to its length in bytes. Searching the decoded file for `(char)(2 * name.Length) + name.ToLowerInvariant()` gave correct answers for every name tested here:
  - present: `discovery.exe` (The Finals), `aces.exe` (War Thunder), `3dat.exe` and `3d aim trainer.exe`, `goose goose duck.exe`, `crab game.exe`, `valorant.exe`, `valorant-win64-shipping.exe`, `cs2.exe`, `r5apex.exe`, `fortniteclient-win64-shipping.exe`, `gta5.exe`, `eldenring.exe`, `retroarch.exe`, `inside.exe`, `re7.exe`, `osu!.exe`, `cheeserolling.exe`, `robloxplayerbeta.exe`, `start_protected_game.exe` (listed for NBA 2K26);
  - absent: `rob run.exe`, `launcher.exe`, `wallpaper64.exe`, `wallpaper32.exe`, `losslessscaling.exe`, `vrserver.exe`, `obs64.exe`, `discord.exe`, `steam.exe`, `chrome.exe`;
  - present but generic, so they need corroboration: `game.exe`, `client.exe`, `main.exe`, `nw.exe`, `java.exe`, `javaw.exe`. Windows probably applies the folder hints for these; a name-only lookup cannot.
- A Blizzard forum post says Windows creates the registry entry the first time a listed game is opened [Community]. A MSMG Toolkit forum user says deleting the file stops Windows detecting games; another says it did not stop the presence writer [Community]. The format can change in any update, so parse defensively and treat a missing or unreadable file as "no signal".

### 1.3 `GameMRU\LocalMruGameList.json` [Local]

Plain JSON maintained by Windows: `{"titles":[{"LastLaunched":"2026-12-04T23:32:46Z","Title":"","Aumid":"","ExePath":"D:\\...\\re7.exe"}, ...]}`. It held the 12 most recently launched recognised games, including `ndm.exe`. Read it with `DataContractJsonSerializer` (System.Runtime.Serialization is already referenced).

### 1.4 Game Bar presence writer [Local, Community]

`C:\Windows\System32\GameBarPresenceWriter.exe` is registered as the out-of-process server for `Windows.Gaming.GameBar.PresenceServer.Internal.PresenceWriter` (`HKLM\SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId\...`, `ActivationType`=1). Users report it launching together with games [Community]. A new `GameBarPresenceWriter.exe` process shortly after a candidate starts is therefore a hint that Windows recognised a game. It is a hint only: it can be disabled, and the timing is not documented.

### 1.5 The official API cannot be used

`Windows.Gaming.Preview.GamesEnumeration.GameList.FindAllAsync()` returns `GameListEntry` objects with a `Category` (`Candidate` 0, `ConfirmedBySystem` 1, `ConfirmedByUser` 2), `LaunchableState`, `TitleId` and `GameModeConfiguration` (`RelatedProcessNames`, `IsEnabled`, CPU and GPU reservations) [MS]. The namespace requires the restricted `gameList` capability, and the docs say calls fail at runtime unless the developer account is specially provisioned by Microsoft [MS]. Light Feather has to read the registry and files instead.

### 1.6 Why Windows' list still matters

Windows applies Game Mode to games it recognises. AMD's dual-CCD X3D scheduling help is reported to depend on Game Bar recognising the game [Unverified in this session]. Smart Boost should show "Windows does not recognise this game" when its own detector finds a game that Windows' list does not know, and offer to open Game Bar so the user ticks **Remember this is a game**. Writing `GameConfigStore` entries itself would be undocumented and is not recommended.

## 2. Signals, costs and weights

Costs are per call unless noted. "Static" signals are computed once per exe path and cached by path + file size + last-write time. "Runtime" signals need the process to be running.

| ID | Signal | How (exact) | Cost | False positives | False negatives | Weight |
|---|---|---|---|---|---|---|
| `steam_running` | Steam says a game is running | `HKCU\Software\Valve\Steam` DWORD `RunningAppID` (0 = none) and `Apps\<appid>\Running`; watch with `RegNotifyChangeKeyValue(REG_NOTIFY_CHANGE_LAST_SET)`. Map the app ID to `steamapps\common\<installdir>` through `appmanifest_<id>.acf`. | ~0 (event-driven) | Steam tools and apps (Wallpaper Engine, SteamVR) also set it. | Games started outside Steam. Reported unreliable when a game restarts through its own launcher [Community]. | +60 when the candidate's path is under that app's install dir. If no manifest exists, +40 when the candidate is a Steam descendant under any `steamapps\common` folder. |
| `library` | Install-library membership | Steam, Epic, GOG, EA, Ubisoft, Battle.net, Riot, Rockstar, Xbox, itch, Amazon readers (section 4). Path prefix compare, case-insensitive. | Read at startup and when files change; lookup ~0 | Non-game apps installed through stores (Wallpaper Engine, Wallpaper Alive, Lossless Scaling, SteamVR, redistributables). Needs a deny list. | Stale or missing manifests (this machine: D: library missing from `libraryfolders.vdf`, 5 game folders without manifests). DRM-free copies in arbitrary folders. | +45 with a manifest whose app is a game; 0 and mark "companion" for known non-game app IDs. |
| `path_pattern` | Generic library path | Lower-case path contains `\steamapps\common\`, `\epic games\`, `\gog games\`, `\gog galaxy\games\`, `\xboxgames\`, `\riot games\`, `\ubisoft game launcher\games\`, `\ea games\`, `\origin games\`, `\rockstar games\`. | ~0 | Launchers' own folders (exclude `\steam\steam.exe`, `\steamapps\common\steamworks shared\`, `\epic games\launcher\`, `\riot client\`). | Custom install folders. | +30 (only when `library` did not fire). |
| `win_gamelist` | Windows' game list | `GameConfigStore\Children` `MatchedExeFullPath` equal to the candidate path; `LocalMruGameList.json` `ExePath`; `KnownGameList.bin` length-prefixed exe name. | Registry ~1 ms for 91 keys; KGL load 1.8 MB once (~5 ms), lookup ~1 ms | Name collisions (`ndm.exe` here); generic names (`game.exe`, `client.exe`, `main.exe`, `nw.exe`, `java.exe`, `javaw.exe`). | New and indie games (`ROB RUN.exe`). | +40 exact path match; +25 known-list name; +5 if the name is generic. |
| `launcher_parent` | Started by a launcher | Ancestor chain (parent PID from `NtQueryInformationProcess(ProcessBasicInformation)`, validated by creation time) contains `steam.exe`, `EpicGamesLauncher.exe`, `RiotClientServices.exe`, `Battle.net.exe`, `EADesktop.exe`, `upc.exe`, `GalaxyClient.exe`, Rockstar `Launcher.exe` (by path), `XboxPcApp.exe`, `Playnite.*.exe`, `Heroic.exe`, and the candidate's path is outside the launcher's own folder. | ~0.05 ms per new process | Launcher helpers in other folders (redistributable installers, `steamerrorreporter.exe`, browser windows opened by launchers). | Games started from a desktop shortcut without the launcher; parents that already exited and were never seen. | +25 |
| `engine_fingerprint` | Engine and SDK files next to the exe | `File.Exists` / one directory listing of the exe folder and up to 3 parents: `UnityPlayer.dll` + `<exe>_Data\` (Unity), `GameAssembly.dll` (IL2CPP), exe name ending `-Win64-Shipping.exe` or `Engine\Binaries` (Unreal), `nvngx_dlss.dll`, `libxess.dll`, `amd_fidelityfx_*.dll`, `sl.interposer.dll`, `D3D12\D3D12Core.dll`, `steam_api64.dll`, `EOSSDK-Win64-Shipping.dll`, `Galaxy64.dll`. | 1 to 5 ms once per new exe path | Unreal or Unity built apps that are not games (Epic launcher itself, some tools). `steam_api64.dll` and `vulkan-1.dll` ship with Wallpaper Engine. | Custom engines (War Thunder's Dagor, Source 2, Frostbite, REDengine, id Tech) leave no common marker. | Unity or Unreal +30; upscaler DLLs +20; `D3D12Core.dll` +10; `GameAssembly.dll` +10; store SDK DLLs +5; group cap 40. |
| `anticheat_link` | Anti-cheat points at the exe | `EasyAntiCheat\Settings.json` `"executable"` equals the exe name; parent is `start_protected_game.exe`, `*_BE.exe` or `BELauncher.exe`; a `BattlEye\` folder next to the exe; Riot `product_settings.yaml` `dependencies: vanguard: true` for that install. | ~1 ms once | Bootstrapper and setup exes themselves (they are part of the chain but not the game). | Kernel-only anti-cheat with no folder marker (Ricochet). | +30 |
| `pe_imports` | Graphics imports in the exe file | Parse the PE import directory of the exe on disk (no process handle needed, safe under anti-cheat): `d3d12.dll`, `vulkan-1.dll`, `GameInput.dll`, `xinput1_*.dll` +10; `d3d11.dll`, `d3d9.dll`, `dxgi.dll`, `opengl32.dll` +5. | ~1 ms once (read the first 1 to 4 MB) | Electron and CEF apps import `d3d11`/`dxgi` indirectly through `libGLESv2`/`libcef` (not in the exe's own imports, which helps), video players. | Unity, Unreal and launcher-style games whose exe is a stub (graphics imports live in `UnityPlayer.dll` or game DLLs). | Cap +15 |
| `modules_loaded` | Graphics DLLs loaded at runtime | `OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ)` + `K32EnumProcessModulesEx(LIST_MODULES_ALL)` + `K32GetModuleBaseNameW`; or ETW ImageLoad during a boost. | 0.2 to 2 ms per process | 19 to 20 non-game processes here had `d3d11.dll`/`dxgi.dll`. | Fails for games protected by kernel anti-cheat (handle rights stripped). | `d3d12`/`vulkan-1` +8, others +3, cap 10. Never read under anti-cheat. |
| `fullscreen_fg` | Foreground window covers its monitor | `GetForegroundWindow`, skip `GetShellWindow()`, classes `Progman`/`WorkerW`/`Shell_TrayWnd`, and cloaked windows (`DwmGetWindowAttribute(DWMWA_CLOAKED=14)`); `GetWindowRect` contains `MONITORINFO.rcMonitor` from `MonitorFromWindow(MONITOR_DEFAULTTONEAREST)`. Run on a thread with `SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4)`. | ~20 µs | Browser F11 and YouTube full screen, video players, PowerPoint slide show, RDP/VM windows, the desktop. | Windowed and multi-monitor play; alt-tab. | +10 after 3 s, +20 after 10 s. |
| `quns` | Shell notification state | `SHQueryUserNotificationState(out state)`: 3 `QUNS_RUNNING_D3D_FULL_SCREEN`, 2 `QUNS_BUSY` (full-screen app or presentation settings), 7 `QUNS_APP`. Global, not per process: attribute to the foreground process. | ~10 µs | `QUNS_BUSY` fires for any full-screen app. | With flip-model presentation many "exclusive" games are composed by DWM, so expect 2 more often than 3 (not measured here; check with a game running). | 3: +15; 2: +5 |
| `gpu_3d` | Per-process 3D engine load | PDH `\GPU Engine(*)\Utilization Percentage`, instance `pid_<pid>_luid_<hi>_<lo>_phys_<n>_eng_<n>_engtype_3D`; two collections 1 s apart; sum per PID, take max across adapters (Optimus: game on dGPU LUID, DWM on iGPU). | 0.7 ms per collection for 317 instances | Wallpaper Engine when not paused, Blender/editors, WebGL pages, DWM. | CPU-bound or 2D games with low GPU load. | Average of 30% or more over 5 s: +20; 10% or more: +10. |
| `present_rate` | Frames presented per second | ETW `Microsoft-Windows-DXGI` event 0x2A `Present_Start` (keyword 0x8000000000000002), plus D3D9 and DxgKrnl for other APIs, as in PresentMon. Only during an active check or boost. | ETW session; small while active | Browsers and video players present at refresh rate. | Vulkan and OpenGL games need DxgKrnl present events. | 30 fps or more while foreground: +15. Optional. |
| `presence_writer` | Game Bar presence writer started | `GameBarPresenceWriter.exe` appears within 10 s of the candidate starting or taking focus. | ~0 (seen by the process watcher) | Unknown. | Game Bar disabled. | +10 |
| `negative` | Known non-games | Deny list by app ID and exe/path (section 5); browsers (`chrome.exe`, `msedge.exe`, `firefox.exe`, `brave.exe`, `opera.exe`), video players (`vlc.exe`, `mpc-hc64.exe`, `PotPlayerMini64.exe`), Office, IDEs, creative apps (`blender.exe`, `Photoshop.exe`, `Resolve.exe`, `UnrealEditor.exe`, `Unity.exe`); Electron/CEF apps outside game libraries. | ~0 | Browser cloud gaming (GeForce NOW, Xbox Cloud in Edge). | n/a | Deny list −100; app classes −40. |
| `user_override` | User pins | "This is a game" / "Not a game" per exe path in `Config`. | ~0 | n/a | n/a | ±1000 (final). |

Also seen but not worth weighting: `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (11 entries here: apps the user set to "High performance") and NVIDIA's driver profile database (`C:\ProgramData\NVIDIA Corporation\Drs\nvdrsdb0.bin`, needs NvAPI and covers many non-games).

### 2.1 Scoring scheme

```
static  = library | path_pattern  +  win_gamelist  +  engine_fingerprint(cap 40)  +  anticheat_link  +  pe_imports(cap 15)
runtime = steam_running  +  launcher_parent  +  fullscreen_fg  +  quns  +  gpu_3d  +  modules_loaded(cap 10)  +  present_rate  +  presence_writer
score   = user_override ?? (static + runtime + negative)

Game         score >= 60   -> start a game session (automatic mode may boost)
Probable     35..59        -> boost only if it stays foreground and full screen for 10 s, or the user confirmed once
Not a game   < 35
Ineligible   session 0, other user's session, image under %WINDIR%, Light Feather itself
```

Rules that keep it stable:

- Compute `static` once per exe path. Re-score `runtime` only for the foreground candidate, at 1 Hz, for at most 15 s; PDH and ETW only run in that window.
- The session's main process is the highest-scoring process inside the session's install root that owns a visible top-level window, preferring the largest window and the most 3D load. Bootstrappers, crash handlers and launchers never become the main process.
- Sanity checks against this machine:
  - War Thunder (`aces.exe`, no manifest): path pattern 30 + known list 25 + Steam parent 25 → 80.
  - ROB RUN (manifest, not in Windows' list): library 45 + Unity 30 + Steam parent 25 + `RunningAppID` 60 → game.
  - Wallpaper Engine: path pattern 30, deny list −100 → not a game.
  - Chrome full-screen video: −40 + 20 + 10 + 5 → not a game.
  - A DRM-free Unity game in a custom folder such as `D:\Games`: Unity 30 + full screen 20 + GPU 20 → game after 10 s.
  - Blender: about 45 without a negative entry, so add creative apps to the negative list.
- Show the reasons in the UI, e.g. "War Thunder: Steam library, started by Steam, in Windows' game list."

### 2.2 Session start, end and restarts

- **Start**: score of 60 or more. Static evidence alone can reach it at process start, so the boost can begin before the game finishes loading.
- **Membership**: every process whose path is under the session's install root, every descendant of a member (validated with creation times), and the launcher chain above the first member.
- **End**: no member alive for 30 s and `RunningAppID` back to 0 (Steam). A launcher still running (Battle.net, EA app) does not keep the session alive.
- **Restart tolerance**: a new process from the same install root, Steam app ID or anti-cheat product inside the 30 s grace period continues the same session. This covers:
  - Steam's `SteamAPI_RestartAppIfNecessary`, which ends a game started outside Steam and relaunches it through Steam [Vendor];
  - EAC bootstrap, then the game;
  - Electron or own launchers that start the game, close and reopen;
  - games that restart to change graphics API or apply settings.

## 3. Watching for new processes from .NET 4.8

### 3.1 Options

| Option | Latency | Steady CPU | Gives | Downsides |
|---|---|---|---|---|
| Toolhelp snapshot polling (today: every 2 s in `Guard`) | Up to the interval | 5.8 ms per snapshot here (copies all process and thread data) | PID, parent PID, exe name | The most expensive way to ask "anything new?". Misses processes shorter than the interval. |
| `NtQuerySystemInformation(SystemProcessInformation)` polling | Up to the interval | 3.6 ms here | Same, plus create time | Undocumented layout; same miss window. |
| **`EnumProcesses` (K32) diff polling** | Up to the interval | **0.09 ms** here | PIDs only. Details only for new PIDs: `OpenProcess(0x1000)` → `QueryFullProcessImageNameW`, `GetProcessTimes`, `NtQueryInformationProcess(0)` for the parent PID, `ProcessIdToSessionId` | Misses processes that live shorter than the interval; handle the PID-reuse race with creation times. |
| WMI `Win32_ProcessStartTrace` (System.Management, a framework assembly) | Event-driven | WMI service plus the kernel trace provider in `WmiPrvSE` | ProcessID, ParentProcessID, ProcessName, SessionID, Sid [MS] | Admin only; DCOM marshalling; WMI may be broken or slow on some PCs; you still need a handle for the full path. |
| WMI `__InstanceCreationEvent WITHIN n WHERE TargetInstance ISA 'Win32_Process'` | Up to n | WMI polls the whole `Win32_Process` class | Full `Win32_Process` | Microsoft calls polling resource-intensive and recommends intervals over 5 minutes [MS]. Avoid. |
| ETW real-time session, provider Microsoft-Windows-Kernel-Process, keywords 0x10 and 0x40 | About 1 s (buffer flush) | Near zero when idle | Every start and stop, even very short ones; ProcessID, CreateTime, ParentProcessID, SessionID, ImageName (full NT path); ImageLoad for every DLL in every process, including protected games | Admin or Performance Log Users [MS]. A global resource: Microsoft says "developers should avoid starting event tracing sessions on customer machines" and to stop them when done [MS]; at most 64 sessions on most systems, and at most 8 sessions per manifest provider [MS]; the session survives a crash of the app until stopped by name. More P/Invoke code. |

### 3.2 Recommendation

1. **Always-on detector (lightweight)**
   - `EnumProcesses` diff every 1 s on a below-normal thread. Collect details only for new PIDs and key every process by (PID, creation time).
   - `SetWinEventHook(EVENT_SYSTEM_FOREGROUND = 3, ..., WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS)` on a thread with a message loop. Foreground changes trigger an immediate check.
   - `RegNotifyChangeKeyValue` on `HKCU\Software\Valve\Steam`, signalled on value changes. Re-arm after each signal.
   - This also lets `Guard` drop its 2 s Toolhelp snapshot.
2. **During a boost (or a 15 s evaluation window)**, optionally start one ETW session named `LightFeather-GameSession`:
   - Enable `Microsoft-Windows-Kernel-Process` with keywords 0x10 | 0x40 (process and image events). This captures the full launch chain and the DLLs loaded into protected games.
   - Optionally enable `Microsoft-Windows-DXGI` for present rates.
   - Stop it when the boost ends, and at startup stop any orphan with the same name (`ControlTraceW(0, "LightFeather-GameSession", props, EVENT_TRACE_CONTROL_STOP = 1)`).
   - If `StartTrace` fails (`ERROR_NO_SYSTEM_RESOURCES`, access denied), carry on with polling only.
3. **Do not use WMI.**

Expected steady cost with nothing running: about 0.1 ms of CPU per second plus a few ms per new exe (cached), far below today's guard.

### 3.3 Code sketches (C#, .NET 4.8)

```csharp
[DllImport("kernel32.dll", EntryPoint = "K32EnumProcesses", SetLastError = true)]
static extern bool EnumProcesses([Out] uint[] ids, uint cb, out uint bytesReturned);

uint[] buf = new uint[2048];
var known = new Dictionary<uint, long>();          // pid -> creation FILETIME

void Tick()                                        // every 1000 ms, detector thread
{
    uint got;
    for (;;)
    {
        if (!EnumProcesses(buf, (uint)buf.Length * 4, out got)) return;
        if (got < buf.Length * 4) break;           // buffer was big enough
        buf = new uint[buf.Length * 2];
    }
    var seen = new HashSet<uint>();
    for (int i = 0; i < got / 4; i++)
    {
        uint pid = buf[i];
        seen.Add(pid);
        if (!known.ContainsKey(pid)) known[pid] = OnNewProcess(pid);   // returns creation time
    }
    foreach (var pid in known.Keys.Where(p => !seen.Contains(p)).ToList()) { known.Remove(pid); OnExit(pid); }
}
```

```csharp
// Parent PID with PROCESS_QUERY_LIMITED_INFORMATION (verified on build 26300).
// This layout works for both 32- and 64-bit processes thanks to the padding.
[StructLayout(LayoutKind.Sequential)]
struct PROCESS_BASIC_INFORMATION
{
    public IntPtr ExitStatus; public IntPtr PebBaseAddress; public UIntPtr AffinityMask;
    public IntPtr BasePriority; public UIntPtr UniqueProcessId; public UIntPtr InheritedFromUniqueProcessId;
}
[DllImport("ntdll.dll")]
static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int len, out int ret);
// cls 0 = ProcessBasicInformation. cls 60 = ProcessCommandLineInformation returns a UNICODE_STRING
// followed by its buffer (use the IntPtr overload already in Native.cs). Never log command lines:
// Epic passes one-time auth codes on the game's command line [Unverified].
```

Always compare the parent's creation time with the child's. A parent that started after the child is an unrelated process that reused the PID; `ProcessScanner.KeptAncestor` already does this.

## 4. Install libraries: where each platform records its games

| Platform | Where | Fields to read | Notes |
|---|---|---|---|
| Steam | `HKCU\Software\Valve\Steam` `SteamPath` (REG_SZ, forward slashes); `<Steam>\steamapps\libraryfolders.vdf` (text VDF: `"<n>" { "path" ... "apps" { "<appid>" "<size>" } }`); per library `steamapps\appmanifest_<appid>.acf` | `appid`, `name`, `installdir` (folder under `steamapps\common`), `StateFlags` (4 = installed), `LauncherPath` | Also scan fixed-drive roots for `SteamLibrary\libraryfolder.vdf` and `*\steamapps\common`: this machine's D: library is missing from `libraryfolders.vdf`. Runtime: `RunningAppID`, `Apps\<id>\Running`. App type (game, application, tool) is in the binary `appcache\appinfo.vdf` (v29 has a string table); a small deny list of non-game app IDs is simpler. |
| Epic Games | `HKCU\Software\Epic Games\EOS` `ModSdkMetadataDir`, else `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` (JSON) [Community: GameFinder] | `DisplayName`, `InstallLocation`, `LaunchExecutable`, `AppName`, `CatalogItemId`, `MainGameCatalogItemId`, `AppCategories` | `AppCategories` separates games from apps and engines [Unverified]. `%ProgramData%\Epic\UnrealEngineLauncher\LauncherInstalled.dat` (`InstallationList`) is a second index. |
| GOG Galaxy | `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<id>` [Community: GameFinder] | `gameID`, `gameName`, `path`, `buildId`, `dependsOn` (DLC parent); commonly also `exe`, `launchCommand` [Unverified] | Each game folder also has `goggame-<id>.info` JSON with `playTasks` (`isPrimary`, `path`) [Unverified]. |
| EA app | `%ProgramData%\EA Desktop\530c11479fe252fc5aabc24935b9776d4900eb3ba58fdc271e0d6229413ad40e\IS`, AES-encrypted with a key derived from hardware information [Community: GameFinder] | `installInfos[].baseInstallPath`, `softwareId`, `baseSlug` | Decryption is fragile. Prefer per-game `__Installer\installerdata.xml` and the uninstall keys [Unverified], plus the `path_pattern` fallback. |
| Ubisoft Connect | `HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\<gameId>` [Unverified] | `InstallDir` | |
| Battle.net | `%ProgramData%\Battle.net\Agent\product.db` (protobuf) [Unverified]; simpler: uninstall keys with `Publisher` = "Blizzard Entertainment" and `InstallLocation` [Unverified] | | |
| Riot | `%ProgramData%\Riot Games\RiotClientInstalls.json`; `%ProgramData%\Riot Games\Metadata\<product>.<patchline>\<product>.<patchline>.product_settings.yaml` [Local] | JSON `associated_client` (game folder → client exe), `rc_default`; YAML `product_install_full_path`, `product_install_root`, `dependencies: vanguard: true` | The YAML states the Vanguard dependency directly. Parse the two keys with a line reader, no YAML library needed. |
| Rockstar | `HKLM\SOFTWARE\WOW6432Node\Rockstar Games\<title>` [Unverified] | `InstallFolder` | Launcher exe is the generic `Launcher.exe`: match it by path. |
| Xbox / Game Pass | `.GamingRoot` at each drive root: uint32 magic 0x58424752 ("RGBX"), uint32 folder count, then null-terminated UTF-16 relative paths; also `<drive>:\Program Files\ModifiableWindowsApps` [Community: GameFinder] | Each subfolder: `appxmanifest.xml` (or `Content\appxmanifest.xml`): `Identity.Name`, `Properties.DisplayName`; `Content\MicrosoftGame.config`: `<ExecutableList><Executable Name="..." Id="..."/>` [Unverified schema details] | Running processes carry package identity: `GetPackageFamilyName(hProcess, ...)` works with `PROCESS_QUERY_LIMITED_INFORMATION`; it returns 15700 `APPMODEL_ERROR_NO_PACKAGE` for Win32 apps. |
| itch | `%APPDATA%\itch\db\butler.db` (SQLite) [Unverified] | | No SQLite in the framework: use per-install `.itch\receipt.json.gz` [Unverified] and `path_pattern`. |
| Amazon Games | `%LOCALAPPDATA%\Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite` [Unverified] | | Per-game `fuel.json` (`Main.Command`) [Unverified]. |
| Others | Playnite (`Playnite.DesktopApp.exe`, `Playnite.FullscreenApp.exe`), Heroic (`Heroic.exe` → `legendary.exe`/`gogdl.exe` → game) | | Treat both as launchers for `launcher_parent`. |

Use `FileSystemWatcher` on the Steam and Epic manifest folders, or re-read when the detector sees a new candidate, instead of re-reading on a timer.

## 5. Non-games that live in game folders or look like games

| Exe | What | Treatment |
|---|---|---|
| `wallpaper32.exe`, `wallpaper64.exe` | Wallpaper Engine renderer (Steam app 431960), in `steamapps\common\wallpaper_engine`; D3D11, GPU 3D load, `steam_api64.dll`, `vulkan-1.dll` in its folder | Never a game (deny by app ID and path). Close it or leave it to the user's choice. It already offers to pause when another app is full screen [Community]. |
| `webwallpaper64.exe`, `edgewallpaper64.exe`, `applicationwallpaperinject64.exe`, `wallpaperui.exe`, `ui32.exe`, `launcher.exe` (in `wallpaper_engine`), `wallpaperservice64.exe` | Wallpaper Engine helpers. The service exe is installed in System32, so `IsPartOfWindows`-style checks treat it as Windows. | Same as above. Match by path, never by the generic `launcher.exe` name. |
| `WallpaperAlive.exe`, `WallpaperAliveMenu.exe` | Wallpaper Alive (Steam app 2003310) | Not a game. |
| `LosslessScaling.exe` | Lossless Scaling (Steam app 993090): scaling and frame generation applied to another game's window; windowed or borderless only [Vendor] | Companion: keep while a game session runs if it was running. Never the main game. |
| `vrserver.exe`, `vrcompositor.exe`, `vrmonitor.exe`, `vrdashboard.exe`, `vrwebhelper.exe`, `vrstartup.exe` | SteamVR runtime (app 250820) [Community] | Companion: keep when a VR game runs or SteamVR is running at boost time. |
| `_CommonRedist\*` installers: `vcredist_x64.exe`, `VC_redist.x64.exe`, `DXSETUP.exe`, `dotNetFx*.exe`, `oalinst.exe`, `UEPrereqSetup_x64.exe`, `UE4PrereqSetup_x64.exe`; Steamworks Common Redistributables (app 228980, folder `Steamworks Shared`) | First-run installers launched by Steam or the game | Never a game. Never close while running (an install could break). |
| Steam Controller Configs (app 241100, folder `Steam Controller Configs`) | Steam Input configuration data | Not a game; no exe. |
| `UnityCrashHandler64.exe`, `CrashReportClient.exe` (Unreal), `crashpad_handler.exe`, `BsSndRpt64.exe` (BugSplat), `CrashSender*.exe` (CrashRpt), `RiotClientCrashHandler.exe`, `steamerrorreporter64.exe` | Crash reporters that start with or after the game | Part of the game tree: keep. Never the main process. |
| `start_protected_game.exe`, `EasyAntiCheat_EOS_Setup.exe`, `*_BE.exe`, `BELauncher.exe`, `EAAntiCheat.GameServiceLauncher.exe` [Unverified] | Anti-cheat bootstrappers and installers | Part of the chain: keep. EAC's bootstrapper can wait for the game to exit (`wait_for_game_process_exit`). |
| `launcher.exe` + `gaijin_downloader.exe` (War Thunder), `GGDLauncher.exe` (Goose Goose Duck), `3dat.exe` (3D Aim Trainer, Electron), `PlayGTAV.exe`/`GTAVLauncher.exe`, `FortniteLauncher.exe` [Unverified], `VALORANT.exe` (stub) | Game-specific launchers | Part of the chain. Some stay alive for the whole session (Electron launchers, EAC with wait-for-exit). Keep them, never choose them as the main process. |
| `UnrealEditor.exe`, `Unity.exe`, Unity Hub, mod managers (`Vortex.exe`, `ModOrganizer.exe`), dedicated servers (`*Server.exe`) | Heavy 3D tools, sometimes inside game folders | Not games unless the user pins them. |
| RetroArch, Dolphin, PCSX2, Ryujinx; Moonlight, Parsec, Steam Link, GeForce NOW | Emulators and game-streaming clients | Behave like games; let the runtime signals decide and offer a pin. |
| Browsers, video players, PowerPoint slide show, RDP/VM windows | Full screen and GPU active | Negative weight. |
| `ndm.exe` and other name collisions in Windows' list | Matched by name only | Do not trust a known-list name hit alone. |

## 6. Launch chains and games that restart themselves

| Platform or game | Chain | Notes |
|---|---|---|
| Steam, plain | `steam.exe` → game exe | Game exe started directly instead: `SteamAPI_RestartAppIfNecessary` makes it exit and Steam relaunches it [Vendor]. |
| Steam + EAC (EOS) | `steam.exe` → `start_protected_game.exe` → (EAC service `EasyAntiCheat_EOS` starts, driver loads) → `Settings.json` `"executable"` | EAC Settings.json lives in `<game>\EasyAntiCheat\` [Vendor]. A The Finals EAC log shows it loading that file [Community]. With `"wait_for_game_process_exit": "true"` the bootstrapper stays alive [Local]. |
| Steam + own launcher | `steam.exe` → `launcher.exe` → `aces.exe` (War Thunder); `steam.exe` → `GGDLauncher.exe` → (EAC) → `Goose Goose Duck.exe`; `steam.exe` → `3dat.exe` (Electron) → `resources\bin\3D Aim Trainer.exe` (Unity) | [Local] folder layouts; the exact process order needs a check while the games run. |
| Epic | `EpicGamesLauncher.exe` → game exe with `-epicapp=<AppName> -EpicPortal` [Unverified]; Fortnite: `FortniteLauncher.exe` → `FortniteClient-Win64-Shipping_EAC_EOS.exe` → `FortniteClient-Win64-Shipping.exe` [Unverified] | |
| Riot | `RiotClientServices.exe` → `VALORANT.exe` → `VALORANT-Win64-Shipping.exe`; League: `LeagueClient.exe` → `League of Legends.exe` [Unverified order] | Requires `vgc` running and `vgk` loaded. |
| Rockstar | Rockstar Games Launcher (`Launcher.exe`) → `PlayGTAV.exe`/`GTAVLauncher.exe` → `GTA5.exe` [Community] | Rockstar support asks that both the game exe and the launcher run with the same rights [Vendor]. |
| Battle.net | `Battle.net.exe` → game exe (`Overwatch.exe`, ...); `Agent.exe` handles updates | Windows' `ProcessDependencies` for Blizzard games list `battle.net.exe` and `battle.net helper.exe`. |
| Ubisoft | `upc.exe` → game, sometimes through `UbisoftGameLauncher.exe`/`UbisoftGameLauncher64.exe` [Unverified] | |
| EA app | `EADesktop.exe` → game, Javelin titles also start the EA AntiCheat service [Unverified] | |
| Xbox / Game Pass | Start menu or `XboxPcApp.exe` → package entry point (commonly `gamelaunchhelper.exe`) → game exe from `MicrosoftGame.config` [Unverified] | |
| Wallpaper Engine (non-game) | `launcher.exe` → `wallpaper64.exe` (+ `webwallpaper64.exe`); service `wallpaperservice64.exe` | Same generic `launcher.exe` name as War Thunder: always match by path. |

Session logic for restarts is in section 2.2. Two more cases:

- **Parent already gone.** Short bootstrappers (`PlayGTAV.exe`) can exit before the 1 s poll sees them. The game's parent PID then points at a dead or unknown process. Score the game on its own evidence, and fall back to "the most recent launcher seen" when attributing the platform. ETW during an evaluation window fixes this.
- **The game outlives its launcher, or the launcher outlives the game.** Both are normal. End the session on game processes only.

## 7. "What does this game need"

### 7.1 Process tree

1. **Members**: the main game process, every process under the install root (crash handlers, Electron launcher helpers, CEF subprocesses), and every descendant of a member. Descendants are found by walking parent PIDs from the process table, validated by creation time.
2. **Ancestors**: walk up from the first member through bootstrappers and launchers until Explorer, a service or an unknown parent. Keep each ancestor and that launcher's own helper tree (e.g. `steam.exe` → `steamwebhelper.exe` ×N).
3. **Platform services and processes** from the table in 7.2.
4. **Anti-cheat** from folder markers and running services (7.3).
5. **Overlays** from loaded modules (7.4), or from running overlay apps when modules are unreadable.
6. **Windows' `ProcessDependencies`** for the matched `GameConfigStore` entry.
7. **In-use apps** (section 8), **VPN** if a tunnel adapter is up, and the existing `Defaults.cs` driver, peripheral and laptop-control lists.

Everything else is a close candidate, subject to the user's keep lists.

### 7.2 Platform → required processes and services

| Platform | Keep processes | Keep services | Notes |
|---|---|---|---|
| Steam | `steam.exe`, `steamwebhelper.exe`, `gameoverlayui.exe`/`gameoverlayui64.exe`, `steamerrorreporter(64).exe` | `Steam Client Service` (`steamservice.exe`, manual start) [Local] | Steam must stay up: Steamworks API, overlay, Steam Input. |
| Epic | `EpicGamesLauncher.exe`, `EpicWebHelper.exe`, `EOSOverlayRenderer-Win64-Shipping.exe` | `EpicOnlineServices` (`EpicOnlineServicesHost.exe`, manual) [Local]; `EpicGamesUpdater` can wait | |
| GOG Galaxy | `GalaxyClient.exe`, `GalaxyClient Helper.exe`, `GalaxyClientService.exe`, `GalaxyCommunication.exe` | `GalaxyClientService`, `GalaxyCommunication` [Unverified] | GOG games usually run without Galaxy; needed for overlay, achievements and online play. |
| EA app | `EADesktop.exe`, `EABackgroundService.exe` [Unverified], `EALocalHostSvc.exe` [Unverified] | `EABackgroundService` [Unverified] + EA AntiCheat service | |
| Ubisoft Connect | `upc.exe`, `UplayWebCore.exe`, `UbisoftConnect.exe`, `UbisoftGameLauncher.exe`, `UbisoftGameLauncher64.exe` | none known [Unverified] | |
| Battle.net | `Battle.net.exe`, `Agent.exe`, `Battle.net Helper.exe` | none | Confirmed in part by Windows' `ProcessDependencies`. |
| Riot | `RiotClientServices.exe`, `Riot Client.exe`/`RiotClientUx*.exe`, `RiotClientCrashHandler.exe`, `vgtray.exe` | `vgc` (must run); driver `vgk` (boot/system start) [Local] | |
| Rockstar | `Launcher.exe` (by path `\Rockstar Games\Launcher\`), `RockstarService.exe`, `SocialClubHelper.exe`, `LauncherPatcher.exe` | `Rockstar Service` [Unverified name] | |
| Xbox / Game Pass | `XboxPcApp.exe`, `gamingservices.exe`, `gamingservicesnet.exe`, `GameBar.exe`/`GameBarFTServer.exe` if the overlay is used | `GamingServices`, `GamingServicesNet`, `XblAuthManager`, `XblGameSave`, `XboxNetApiSvc`, `XboxGipSvc` (Xbox accessories), `GameInputSvc` | On this machine the four Xbl/Xbox services are Disabled. A Game Pass game would fail to sign in; Smart Boost can warn about it. |
| itch, Amazon, Playnite, Heroic | `itch.exe` + `butler.exe`; `Amazon Games.exe` [Unverified]; Playnite; Heroic + `legendary.exe`/`gogdl.exe` | | |

Windows services a game always needs (never on a stop list): `Audiosrv`, `AudioEndpointBuilder`, `Dhcp`, `Dnscache`, `NlaSvc`, `nsi`, `BFE` and `mpssvc` (stopping the firewall engine breaks networking), `iphlpsvc` (Teredo, used by Xbox networking) [Unverified for the Teredo detail], `hidserv`, and the GPU and audio vendor services already kept by path.

### 7.3 Anti-cheat → detection, processes, services, drivers

Rules for every anti-cheat:

- Never stop, kill, suspend, trim, or change the priority or affinity of these services, processes or drivers.
- Never open `PROCESS_VM_READ`, `PROCESS_VM_WRITE`, `PROCESS_CREATE_THREAD` or `PROCESS_DUP_HANDLE` handles to the protected game.
- `ServiceTweak.List` already leaves add-on services unselected by default. Smart Boost must keep these services out of any automatic stop list, and the guard must not "re-stop" them when the game starts them.

Driver patterns come from the kac-inspector list [Community]; treat them as leads and confirm against the installed service's `ImagePath`.

| Anti-cheat | Detect (files, folders) | Processes | Services | Drivers |
|---|---|---|---|---|
| Easy Anti-Cheat (EOS) | `<game>\EasyAntiCheat\Settings.json` (`executable`, `productid`, `sandboxid`, `deploymentid`, `wait_for_game_process_exit`), `EasyAntiCheat_EOS_Setup.exe`, `start_protected_game.exe` in the game root [Local, Vendor] | `start_protected_game.exe`, `EasyAntiCheat_EOS.exe` | `EasyAntiCheat_EOS` (manual, started on demand) [Local] | `EasyAntiCheat_EOSSys` (`EasyAntiCheat_EOS*.sys`); can stay loaded long after the game exits [Community] |
| Easy Anti-Cheat (legacy) | `<game>\EasyAntiCheat\` with `EasyAntiCheat_Setup.exe`, `Settings.json` | `EasyAntiCheat.exe` | `EasyAntiCheat` [Unverified] | `EasyAntiCheat.sys`, `EasyAntiCheat_x64.sys` [Community] |
| BattlEye | `<game>\BattlEye\` (client DLL, install script), launcher `<Game>_BE.exe` [Vendor, Community] | `BEService.exe` / `BEService_x64.exe` in `%CommonProgramFiles(x86)%\BattlEye` [Vendor] | `BEService` | `BEDaisy` (`BEDaisy*.sys`) [Community] |
| Riot Vanguard | `product_settings.yaml` `dependencies: vanguard: true` [Local]; `C:\Program Files\Riot Vanguard\` | `vgc.exe`, `vgtray.exe` | `vgc` | `vgk` (`vgk.sys`, system start, always loaded) [Local] |
| FACEIT | `C:\Program Files\FACEIT AC\` [Vendor] | `FACEIT.exe` (client), `faceitservice.exe` [Community] | `FACEIT` [Unverified] | `FACEIT_AC.sys` per FACEIT support; pattern `faceit*.sys` [Vendor, Community] |
| EA Javelin | `C:\Program Files\EA\AC\EAAntiCheat.Installer.exe`; needs Windows 10 20H1 or later [Vendor] | `EAAntiCheat.GameServiceLauncher.exe` [Unverified] | `EAAntiCheatService` [Unverified] | `EAAntiCheat*.sys` [Community] |
| Ricochet (Call of Duty) | No folder marker; the game loads the driver | none separate [Unverified] | none persistent [Unverified] | `*randgrid*.sys` [Community] |
| ACE (Tencent AntiCheatExpert) | `%ProgramFiles%\AntiCheatExpert\` (already a kept path in `Defaults.cs`) | `SGuard64.exe`, `SGuardSvc64.exe` [Unverified] | `AntiCheatExpert Service` [Unverified] | `ACE-*.sys` (e.g. `ACE-BASE.sys`) [Community] |
| nProtect GameGuard | `<game>\GameGuard\` (`*.des`, `npgg*.erl`) [Unverified] | `GameMon.des`, `GameMon64.des` [Unverified] | none persistent [Unverified] | `dump_wmimmc.sys`, `npptNT*.sys` [Community] |
| XIGNCODE3 | `<game>\XIGNCODE\` (`x3.xem`, `xcorona*.xem`) [Unverified] | in-game module | none | `xhunter*.sys` [Community] |
| HoYoverse (mhyprot, HoYoKProtect) | Genshin/Star Rail/ZZZ folders | game process | driver service only | `mhyprot*.sys`, `HoYoKProtect*.sys`; `mhyprot2.sys` is a known abused vulnerable driver [Community] |
| PunkBuster | `<game>\pb\` [Unverified] | `PnkBstrA.exe`, `PnkBstrB.exe` (in the Windows folder) [Unverified] | `PnkBstrA`, `PnkBstrB` [Unverified] | `PnkBstrK*.sys` [Community] |
| EQU8 | `<game>\equ8\` [Unverified] | none separate | none | `EQU8*.sys` [Community] |
| NetEase (NEAC) | NetEase titles | `NeacClient.exe` [Unverified] | driver service | `*NeacSafe*.sys`, `Neac*.sys` [Community] |
| Denuvo Anti-Cheat | Denuvo-protected titles | update service [Unverified] | `denuvo-anti-cheat` [Unverified] | `denuvo-anti-cheat*.sys` [Community] |

The same community list also names ESEA, RedKard, TenProtect, TerSafe, Seasun, KSophon, Perfect World, YY, KGameProtect, Zakynthos, UNCHEATER, nProtect KeyCrypt, AhnLab HackShield, X-Trap, Nexon BlackCipher, WFSDrv, IronShield, MRAC, MY.GAMES, 4game Frost, SARD, Akros, EMAC, Gamers Club, Esportal, FastCup and GFAC drivers. Keep the full pattern list as data, so a running driver whose name matches any pattern marks its game as anti-cheat protected.

### 7.4 Overlay and hook DLLs → owning app

DLL names below come from the ZeroHook table [Community] unless marked [Local].

| DLL(s) in the game | Owner | Keep processes | Notes |
|---|---|---|---|
| `GameOverlayRenderer64.dll`, `GameOverlayRenderer.dll`, `SteamOverlayVulkanLayer64.dll`, `SteamFossilizeVulkanLayer64.dll` | Steam | `steam.exe`, `steamwebhelper.exe`, `gameoverlayui.exe`/`gameoverlayui64.exe` | Injected even with the overlay turned off [Community]. |
| `DiscordHook64.dll`, `DiscordHook.dll`, `DiscordOverlay.dll` | Discord | `Discord.exe` tree | |
| `RTSSHooks64.dll`, `RTSSHooks.dll`, `RTSSVkLayer64.dll` | RivaTuner Statistics Server (also MSI Afterburner's OSD) | `RTSS.exe`, `RTSSHooksLoader64.exe`, `EncoderServer64.exe`, `MSIAfterburner.exe` | |
| `graphics-hook64.dll`, `graphics-hook32.dll`, `obs-vulkan64.dll` | OBS Studio, Streamlabs | `obs64.exe`, `Streamlabs OBS.exe`, `inject-helper64.exe` [Unverified], `get-graphics-offsets64.exe` [Unverified] | |
| `nvspcap64.dll`, `nvspcap.dll` | NVIDIA app / GeForce Experience capture | `NVIDIA Overlay.exe` [Local], `nvcontainer.exe` (`NvContainerLocalSystem`) [Local], `NVDisplay.Container.exe` | Found in 4 non-game D3D processes here [Local]. |
| `OWClient.dll`, `ow-graphics-hook64.dll`, `ow-graphics-vulkan.dll`, `ow-vulkan-overlay64.dll` | Overwolf (Outplayed, CurseForge) | `Overwolf.exe`, `OverwolfBrowser.exe` [Unverified] | |
| none verified | Medal | `Medal.exe`, `MedalEncoder.exe` [Unverified] | Detect by process. |
| `EOSOVH-Win64-Shipping.dll` | Epic Online Services overlay | `EOSOverlayRenderer-Win64-Shipping.exe`, `EpicGamesLauncher.exe` | |
| `IGO64.dll`, `IGO32.dll` | EA app / Origin overlay | `EADesktop.exe` (`Origin.exe`) | |
| `overlay64.dll`, `overlay.dll` | Ubisoft Connect overlay | `upc.exe` | Generic names: confirm the DLL path is under Ubisoft's folder. |
| `GalaxyOverlay.dll`, `overlay_mediator_x64_*.dll` | GOG Galaxy | `GalaxyClient.exe`, `GalaxyClient Helper.exe` | |
| `amdihk64.dll`, `amddvr64.dll` | AMD Software overlay and recording | `RadeonSoftware.exe`, `AMDRSServ.exe` [Unverified] | |
| ReShade: `dxgi.dll`, `d3d11.dll`, `d3d9.dll`, `opengl32.dll` or `ReShade64.dll` loaded from the game folder instead of System32 | ReShade (a mod) | none | Part of the game. Tell it apart by the module's path. |
| none | Xbox Game Bar | `GameBar.exe`, `GameBarFTServer.exe`; `BcastDVRUserService_*` while recording | Captures through the OS; no injection. |

How to read a game's modules:

- `OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ)` → `K32EnumProcessModulesEx(h, HMODULE[], cb, out needed, LIST_MODULES_ALL = 0x03)` → `K32GetModuleBaseNameW` / `K32GetModuleFileNameExW` for each handle. Grow the array while `needed > cb` [MS].
- `CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32 = 0x18, pid)` + `Module32FirstW/NextW` is the alternative. Retry on `ERROR_BAD_LENGTH` (24); it reads the same loader data.
- A 32-bit caller cannot list a 64-bit process (`ERROR_PARTIAL_COPY` 299) [MS]. Light Feather is 64-bit, so this only matters if `Prefer32Bit` ever changes.
- Under kernel anti-cheat, `OpenProcess` succeeds but the rights are stripped, or fails with `ERROR_ACCESS_DENIED`. `EnumProcessModulesEx` then fails with 5 or 299. ZeroHook reports that EAC, BattlEye and Vanguard games "usually hide their DLL list" [Community].
- Opening read handles to those games is itself something anti-cheats watch. Do not try.
- Anti-cheat-safe alternatives:
  - ETW `Microsoft-Windows-Kernel-Process` event 5 ImageLoad (ProcessID at offset 16 and ImageName at offset 36 in the x64 payload; NT device path, convert with `QueryDosDeviceW`) while a session is active;
  - or infer from owners: if `RTSS.exe`, `obs64.exe` (game capture), `Discord.exe` (overlay enabled), `Overwolf.exe` or `NVIDIA Overlay.exe` are running, assume they may hook the game and keep them.

### 7.5 Generic keep rules that come out of this

- A process that the game, the launcher or an anti-cheat started after the boost began is part of the session (the guard already allows "started by an app that is already running").
- Anything with an active audio capture session, or the microphone or camera in use, stays (section 8).
- VPN: if a tunnel adapter is up (`GetAdaptersAddresses`, `IfType` 53 PROP_VIRTUAL, or descriptions containing WireGuard, Wintun or TAP), keep the VPN's processes and service. This machine runs `WindscribeService`. Closing a VPN mid-match drops the connection.

## 8. "The user is actively using it" signals

### 8.1 Microphone and camera: CapabilityAccessManager ConsentStore

- Keys (per user):
  - `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\<PackageFamilyName>` (packaged apps);
  - `...\microphone\NonPackaged\<full exe path with '\' replaced by '#'>` (Win32 apps);
  - the same under `webcam`.
- Values: `LastUsedTimeStart` and `LastUsedTimeStop` (REG_QWORD FILETIME), `PersistedInDatabase` (DWORD), `LastUserAnnotatedLabel` (DWORD) [Local]. A stop value of 0 means the app is using the device right now [Community: gist, call-detection notes, forensics write-ups]. The store keeps only the latest session per app [Community].
- **Stale entries happen.** Here, `...#Discord#app-1.0.9209#Discord.exe` (start 2025-09-24) and `...#app-1.0.9219#Discord.exe` (start 2026-01-14) still have stop = 0 though neither version is running. Validate each "in use" hit:
  - NonPackaged: a running process whose `QueryFullProcessImageNameW` equals the decoded path, and whose creation time is at or before `LastUsedTimeStart`;
  - Packaged: a running process whose `GetPackageFamilyName` equals the key name, same time check.
- Games show up too (`VALORANT-Win64-Shipping.exe`, `ROB RUN.exe` used the microphone for in-game voice). That is fine: they are kept anyway.
- **Elevation caveat**: `HKCU` in an elevated process is the elevating account's hive. With over-the-shoulder elevation (standard user + admin password) that is the wrong user. Read `HKEY_USERS\<SID>\...` with the SID of the token owner of the session's `explorer.exe` (`OpenProcessToken(TOKEN_QUERY)` + `GetTokenInformation(TokenUser)`). The same caveat applies to `GameConfigStore` and Steam's keys.

```csharp
static IEnumerable<KeyValuePair<string, long>> InUse(RegistryKey userRoot, string capability)
{
    string root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + capability;
    using (var store = userRoot.OpenSubKey(root))
    {
        if (store == null) yield break;
        foreach (var name in store.GetSubKeyNames())
        {
            bool nonPackaged = name == "NonPackaged";
            using (var k = store.OpenSubKey(name))
            foreach (var sub in nonPackaged ? k.GetSubKeyNames() : new[] { (string)null })
            using (var e = sub == null ? store.OpenSubKey(name) : k.OpenSubKey(sub))
            {
                if (e == null) continue;
                object stop = e.GetValue("LastUsedTimeStop"), start = e.GetValue("LastUsedTimeStart");
                if (stop is long s && s == 0 && start is long t && t != 0)
                    yield return new KeyValuePair<string, long>(sub != null ? sub.Replace('#', '\\') : name, t);
            }
        }
    }
}
// Then keep only hits backed by a live process that started at or before the timestamp.
```

### 8.2 Apps playing or capturing audio: WASAPI session enumeration

Verified on this machine with the interop below (render and capture endpoints enumerated; system sessions return `AUDCLNT_S_NO_SINGLE_PROCESS`). GUIDs and vtable order are from the Windows SDK 10.0.26100 headers (`mmdeviceapi.h`, `audiopolicy.h`, `endpointvolume.h`, `audiosessiontypes.h`) [MS].

```csharp
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices); // eRender 0, eCapture 1; DEVICE_STATE_ACTIVE 1
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { [PreserveSig] int GetCount(out int n); [PreserveSig] int Item(int i, out IMMDevice d); }

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); } // CLSCTX_ALL 23

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);  // IAudioSessionManager slots
    [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
}
[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s); }

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    // IAudioSessionControl (F4B1A599-7266-4319-A8CA-E70ACB11E8CD), in vtable order
    [PreserveSig] int GetState(out int state);              // 0 Inactive, 1 Active, 2 Expired
    [PreserveSig] int GetDisplayName(out IntPtr s);         // CoTaskMemFree the string
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string v, ref Guid ctx);
    [PreserveSig] int GetIconPath(out IntPtr s);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string v, ref Guid ctx);
    [PreserveSig] int GetGroupingParam(out Guid g);
    [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid ctx);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
    // IAudioSessionControl2
    [PreserveSig] int GetSessionIdentifier(out IntPtr s);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr s);
    [PreserveSig] int GetProcessId(out uint pid);            // 0x0889000D AUDCLNT_S_NO_SINGLE_PROCESS for cross-process sessions
    [PreserveSig] int IsSystemSoundsSession();               // S_OK (0) = system sounds
    [PreserveSig] int SetDuckingPreference(bool optOut);
}
[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float peak); }   // QueryInterface on the session object
```

How to use it:

- Run on a dedicated MTA thread (`new Thread(...)` with `SetApartmentState(ApartmentState.MTA)`), not the WinForms STA thread. Release everything with `Marshal.ReleaseComObject` after each scan.
- For each active endpoint in both directions (render 0, capture 1), call `Activate(IID_IAudioSessionManager2, CLSCTX_ALL = 23)` → `GetSessionEnumerator` → each session: `GetState`, `GetProcessId`, `IsSystemSoundsSession`, and cast the same object to `IAudioMeterInformation` for `GetPeakValue` (0.0 to 1.0 [MS]).
- **Playing** = render session `State == 1` and peak above about 0.001 in any of 5 samples over 1 s. Sessions stay registered (Inactive) after playback stops, so state alone is not enough.
- **Capturing** (voice chat, recording) = capture session `State == 1`. Peak can be 0 while the user is silent, so do not require a peak.
- Map the session PID to its app root by walking parent PIDs. Chromium browsers play audio from an `audio.mojom.AudioService` utility process; keep the browser tree. Discord's voice runs in a Discord child process.
- Cost: a few ms per scan. Scan once when building the keep set and every 10 s while boosted.
- Event-driven alternative: `IAudioSessionManager2.RegisterSessionNotification` plus per-session `IAudioSessionEvents`. It needs COM callbacks implemented in C#, and polling is simpler.

### 8.3 Voice, streaming and recording apps

- **Voice**: `Discord.exe` (and Canary/PTB), TeamSpeak (`ts3client_win64.exe`, `TeamSpeak.exe`), `mumble.exe`, Steam voice (`steam.exe`), Guilded, Zoom (`Zoom.exe`), Teams (`ms-teams.exe`), Slack, WhatsApp (packaged), Telegram. Keep when a capture session is active or the microphone is in use. Otherwise they are ordinary apps, except Discord, which `Defaults.cs` already keeps.
- **Streaming and recording**: OBS (`obs64.exe`), Streamlabs, XSplit, NVIDIA app capture (`nvcontainer.exe`, `NVIDIA Overlay.exe`), AMD ReLive, Medal, Outplayed (Overwolf), Game Bar recording (`BcastDVRUserService_*`, `GameBar.exe`), Elgato tools, Stream Deck. Keep them if running. A running OBS should always be kept, because Light Feather cannot tell cheaply whether it is live.
- **Recently used**: the foreground hook can record when each app last had focus. Apps focused in the last few minutes before the game started can be listed as "you were just using these" instead of being closed silently.

## 9. Implementation notes (P/Invoke cheat sheet)

| Need | Declaration | Notes |
|---|---|---|
| PIDs | `kernel32!K32EnumProcesses(uint[] ids, uint cb, out uint bytes)` | Grow the buffer while `bytes == cb`. |
| Open for queries | `OpenProcess(0x1000 PROCESS_QUERY_LIMITED_INFORMATION, false, pid)` | Enough for everything except module lists. |
| Path | `QueryFullProcessImageNameW(h, 0, StringBuilder, ref uint size)` | Already in `Native.cs`. |
| Start time | `GetProcessTimes` | Use it for PID-reuse checks. |
| Parent, command line | `ntdll!NtQueryInformationProcess(h, 0 / 60, ...)` | Verified with limited access. Class 60 is `ProcessCommandLineInformation` [Community: ntdoc]. |
| Package identity | `kernel32!GetPackageFamilyName(h, ref uint len, StringBuilder)` | 15700 = not packaged. |
| Session | `ProcessIdToSessionId` | Already used. |
| Foreground | `GetForegroundWindow`, `GetWindowThreadProcessId`, `GetShellWindow`, `GetClassNameW`, `GetWindowRect`, `MonitorFromWindow(h, 2)`, `GetMonitorInfoW(ref MONITORINFO{cbSize=40})`, `DwmGetWindowAttribute(h, 14, out int, 4)` | |
| Foreground events | `SetWinEventHook(3, 3, IntPtr.Zero, WinEventProc, 0, 0, 0x0000 | 0x0002)` | Keep the delegate in a static field; needs a message loop on the hook thread. |
| DPI | `user32!SetThreadDpiAwarenessContext((IntPtr)(-4))` on the detector thread | The manifest is only system-DPI aware. |
| Notification state | `shell32!SHQueryUserNotificationState(out int)` | Values 1 to 7 [MS]. |
| Registry change | `advapi32!RegNotifyChangeKeyValue(hKey, false, 0x4 REG_NOTIFY_CHANGE_LAST_SET, hEvent, true)` | Re-arm after each signal. |
| DPAPI (optional) | `System.Security.Cryptography.ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser)` (System.Security.dll, framework) or `crypt32!CryptUnprotectData` | Only for `GameConfigStore` `Parent`; fails for another user's blobs. |
| JSON | `DataContractJsonSerializer` (System.Runtime.Serialization, already referenced) | Epic `.item`, Riot JSON, GameMRU. |
| VDF, YAML | ~60-line hand parser for text VDF; line reader for the two Riot YAML keys | No NuGet. |
| GPU load | `pdh!PdhOpenQueryW`, `PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", ...)`, `PdhCollectQueryData` ×2, `PdhGetFormattedCounterArrayW(c, 0x200 PDH_FMT_DOUBLE, ref size, out count, buf)` | x64 item = 24 bytes: `IntPtr szName`, `uint CStatus` + 4 padding, `double`. Filter `engtype_3D` case-insensitively. |
| Modules (no anti-cheat only) | `OpenProcess(0x0400 | 0x0010)`, `K32EnumProcessModulesEx(h, IntPtr[], cb, out needed, 3)`, `K32GetModuleBaseNameW` | See 7.4. |
| ETW (boost only) | `advapi32!StartTraceW`, `EnableTraceEx2(h, ref providerGuid, 1 EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4 level, 0x50 anyKeyword, 0, 0, IntPtr.Zero)`, `OpenTraceW` (real-time + `PROCESS_TRACE_MODE_EVENT_RECORD`), `ProcessTrace` on its own thread, `CloseTrace`, `ControlTraceW(..., 1 STOP)` | Take struct layouts from `evntrace.h` in the installed SDK and assert `Marshal.SizeOf` in a test. ProcessStart payload starts with ProcessID (UInt32); ImageLoad has ProcessID at offset 16 and ImageName at 36 (x64). For anything else use TDH (`TdhGetProperty`). |

Suggested files:

- `src/Core/GameDetector.cs`: watcher, scoring, sessions.
- `src/Core/GameLibrary.cs`: library readers and the Windows game list.
- `src/Core/GameNeeds.cs`: keep-set builder, platform, anti-cheat and overlay tables as data.
- `src/Core/InUse.cs`: ConsentStore, WASAPI, VPN.

Keep the tables in one data file (like `Defaults.cs`), so they can be updated without touching logic.

Privacy: command lines, ConsentStore paths and the GameMRU list are personal. Use them in memory; do not write them to `active.json` or the Activity log beyond what is needed to restore state.

## 10. What is weak, placebo or risky

- "Graphics DLL loaded = game": weak, as measured above. `d3d12.dll` and `vulkan-1.dll` are better, but Wallpaper Engine and Chromium ship Vulkan too.
- "Full screen = game": many games run windowed or borderless on a second monitor, and many non-games go full screen.
- `QUNS_RUNNING_D3D_FULL_SCREEN`: only reports true exclusive mode. Expect it rarely with modern flip-model games (not measured: check with a game running).
- Windows' known-game list: excellent coverage of popular titles (every major one tested was present), but name-only matching gives collisions, and new indie games are missing.
- Reading game modules under anti-cheat: does not work, and trying is risky. Use ETW or owner apps.
- WMI process watching: works, but costs more than the alternatives and can be slow or broken on some PCs.
- ConsentStore "in use": correct when validated, wrong when trusted blindly (stale entries on this machine).

## Sources

Microsoft:

- [GameList class](https://learn.microsoft.com/en-us/uwp/api/windows.gaming.preview.gamesenumeration.gamelist), [GameListCategory](https://learn.microsoft.com/en-us/uwp/api/windows.gaming.preview.gamesenumeration.gamelistcategory?view=winrt-26100), [GameModeConfiguration.RelatedProcessNames](https://learn.microsoft.com/en-us/uwp/api/windows.gaming.preview.gamesenumeration.gamemodeconfiguration.relatedprocessnames?view=winrt-22621), [GamesEnumeration namespace (gameList capability)](https://learn.microsoft.com/en-us/uwp/api/windows.gaming.preview.gamesenumeration)
- [Performance, capture, and system-level gaming features (Game Mode)](https://learn.microsoft.com/en-us/training/modules/optimize-windows-gaming/4-performance-gaming-features)
- [QUERY_USER_NOTIFICATION_STATE](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-query_user_notification_state)
- [EnumProcessModulesEx](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-enumprocessmodulesex), [EnumProcessModules](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-enumprocessmodules)
- [NtQueryInformationProcess](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntqueryinformationprocess)
- [Configuring and Starting an Event Tracing Session](https://learn.microsoft.com/en-us/windows/win32/etw/configuring-and-starting-an-event-tracing-session), [StartTraceW](https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-starttracew)
- [Win32_ProcessStartTrace](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/krnlprov/win32-processstarttrace), [WMI WITHIN clause](https://learn.microsoft.com/en-us/windows/win32/wmisdk/within-clause), [Use PowerShell to monitor for process startup](https://devblogs.microsoft.com/scripting/use-powershell-to-monitor-for-process-startup/)
- [GPUs in the Task Manager (DirectX blog)](https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/)
- [IAudioSessionControl2](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nn-audiopolicy-iaudiosessioncontrol2), [IAudioSessionControl2::GetProcessId](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid), [Peak meters](https://learn.microsoft.com/en-us/windows/win32/coreaudio/peak-meters), [IAudioMeterInformation::GetPeakValue](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nf-endpointvolume-iaudiometerinformation-getpeakvalue)
- Windows SDK 10.0.26100.0 headers on the dev machine: `mmdeviceapi.h`, `audiopolicy.h`, `endpointvolume.h`, `audiosessiontypes.h`; local `logman query providers` and `wevtutil gp Microsoft-Windows-Kernel-Process` output.

Source code and tools:

- [repnz/etw-providers-docs: Microsoft-Windows-Kernel-Process manifest](https://raw.githubusercontent.com/repnz/etw-providers-docs/master/Manifests-Win10-18990/Microsoft-Windows-Kernel-Process.xml)
- [Velociraptor Windows.ETW.KernelProcess](https://docs.velociraptor.app/artifact_references/pages/windows.etw.kernelprocess), [Elastic: Kernel ETW is the best ETW](https://www.elastic.co/security-labs/kernel-etw-best-etw)
- [PresentMon](https://github.com/GameTechDev/PresentMon), [Microsoft_Windows_DXGI.h](https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/ETW/Microsoft_Windows_DXGI.h)
- [ntdoc PROCESSINFOCLASS](https://ntdoc.m417z.com/processinfoclass)
- [GameFinder](https://github.com/erri120/GameFinder): [EGSHandler.cs](https://raw.githubusercontent.com/erri120/GameFinder/master/src/GameFinder.StoreHandlers.EGS/EGSHandler.cs), [GOGHandler.cs](https://raw.githubusercontent.com/erri120/GameFinder/master/src/GameFinder.StoreHandlers.GOG/GOGHandler.cs), [XboxHandler.cs](https://raw.githubusercontent.com/erri120/GameFinder/master/src/GameFinder.StoreHandlers.Xbox/XboxHandler.cs), [EADesktopHandler.cs](https://raw.githubusercontent.com/erri120/GameFinder/master/src/GameFinder.StoreHandlers.EADesktop/EADesktopHandler.cs)
- [kac-inspector (anti-cheat driver patterns)](https://github.com/saadahmedscse/kac-inspector)
- [ZeroHook (overlay DLL table)](https://github.com/GS-ZeroHook/ZeroHook)
- [ConsentStore webcam gist](https://gist.github.com/cobryan05/8e191ae63976224a0129a8c8f376adc6), [Velociraptor CapabilityAccessManager artifact](https://docs.velociraptor.app/exchange/artifacts/pages/windows.registry.capabilityaccessmanager)

Vendors:

- [Steamworks steam_api (SteamAPI_RestartAppIfNecessary)](https://partner.steamgames.com/doc/api/steam_api)
- [Epic: Easy Anti-Cheat game issues (EasyAntiCheat folder and Settings.json)](https://www.epicgames.com/help/c-202300000001639/c-202300000001736/easy-anti-cheat-eac-game-issues-a202300000013639)
- [BattlEye FAQ (BEService location)](https://battleye.com/support/faq)
- [EA Javelin Anticheat help](https://help.ea.com/en/help/pc/ea-anticheat/)
- [FACEIT: troubleshooting blue screens (FACEIT_AC.sys)](https://support.faceit.com/hc/en-us/articles/360014175140-Troubleshooting-blue-screens), [What is FACEIT Anti-cheat](https://support.faceit.com/hc/en-us/articles/9394666828188-What-is-FACEIT-Anti-cheat-and-how-does-it-work)
- [Rockstar: unable to launch GTAV.exe due to lack of privileges](https://support.rockstargames.com/articles/3Ence08CsfDsHmfbF0EAot/unable-to-launch-gtav-exe-due-to-lack-of-privileges-on-the-game-library-directory-error)
- [Lossless Scaling store page](https://store.steampowered.com/app/993090/Lossless_Scaling/)

Community:

- [Steam forum: RunningAppID](https://steamcommunity.com/discussions/forum/0/3492005739884341087/), [Level1Techs: registry trigger on RunningAppID](https://forum.level1techs.com/t/scheduled-task-trigger-off-of-registry-key-change-shadowplay-automation/203720), [save-game #49: RunningAppID unreliable on relaunch](https://github.com/YxngDjin/save-game/issues/49)
- [The Finals EAC log thread](https://steamcommunity.com/app/2073850/discussions/0/4031348273657701912), [VRChat: EasyAntiCheat_EOSSys not unloading](https://feedback.vrchat.com/bug-reports/p/eac-failing-to-unload-preventing-starting-vrchat-again), [Helldivers wiki: EAC troubleshooting](https://helldivers.wiki.gg/wiki/EAC_Troubleshooting)
- [Blizzard forum: Windows game-list registry entries](https://us.forums.blizzard.com/en/overwatch/t/still-feel-like-ow2-mouse-input-is-off-this-may-fix-it/744937), [MSMG Toolkit thread: KnownGameList.bin](https://forums.mydigitallife.net/threads/msmg-toolkit.50572/page-124), [Windows forum: presence writer still launching](https://www.windowsphoneinfo.com/threads/disabled-gamebar-gamemode-gamedvr-in-every-way-possible-and-yet.70289/)
- [Eleven Forum: Remember this is a game](https://www.elevenforum.com/t/enable-or-disable-remember-this-is-a-game-for-xbox-game-bar-in-windows-11.15542/)
- [Steam: GTA V PlayGTAV.exe and GTA5.exe](https://steamcommunity.com/app/271590/discussions/0/611703709831663735)
- [Wallpaper Engine pause settings thread](https://steamcommunity.com/app/431960/discussions/2/3374780959386084217/)
- [Windows IR: ConsentStore plugin](https://windowsir.blogspot.com/2020/06/plugin-spotlight-consentstore.html)
