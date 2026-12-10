# Memory, storage and IO for Smart Boost

Research key `memory-storage-io`. Second pass, 5 December 2026. This pass re-checked the first report, fixed four claims, added read-only measurements from the dev machine, and added sections on RAM configuration, memory-list monitoring, BypassIO checks, VRAM spill, wallpaper engines and SeDebugPrivilege. The web search budget ran out partway through this pass, so a few claims stay unverified. They are listed near the end.

Scope: what Light Feather (C#, .NET Framework 4.8, P/Invoke only, elevated) can do about RAM, the page file, disk IO and VRAM when a game starts, which popular tweaks are real, and which are placebo. Sources are Microsoft documentation, Windows Internals, Microsoft's public driver samples, the Windows SDK headers, measured third-party tests, and read-only checks on the dev machine. Where I could not verify something, the text says so.

## Corrections to the first pass

1. SysMain. The first pass said a two-PC benchmark found cold app launches slightly slower with SysMain off. The article found little or no change on a 16 GB PC. On a 4 GB VM, restarts got faster (42.83 s to 35.18 s) and ClipChamp's launch got much slower (3.14 s to 8.48 s). The recommendation to keep SysMain stands.
2. `MemoryTweak.Trim`. The first pass said it trims dwm.exe and audiodg.exe. A handle test shows it most likely cannot open System-integrity processes at all. It does trim the user's own shell processes and every app that refused to close, with no pressure check. Replacing it is still right, for a different reason.
3. IO priority. The first pass said very-low-priority IO starts 50 ms after normal IO stops, which is what Windows Internals 6th edition describes. Microsoft's current classpnp sample waits 12 ms, keeps one idle request in flight, and releases a starved one every 500 ms. The C# now enables SeIncreaseBasePriorityPrivilege before setting IO priority.
4. BypassIO. The first pass said checking it needs admin. `fsutil bypassIo state` runs elevated, but the FSCTL underneath works from a normal process. Measured here.

Also changed: the background profile for surviving processes now copies the values Task Scheduler uses on this machine (memory priority 2, IO Low) instead of putting everything at VeryLow.

## Bottom line

1. The large memory wins come from closing what the game does not need, which Light Feather already does, and from catching hardware and configuration problems. TechSpot measured single-channel RAM 12% slower on average and 16% slower in 1% lows than dual channel. A game on a hard drive loaded up to ten times slower than from NVMe in PCWorld's test. No software memory tweak in this file comes close. Detect both and tell the user.
2. Two current defaults work against the goal.
   - `Defaults.Services` stops SysMain. SysMain creates the memory compression store at boot, and the dev machine has no compression because another tool disabled SysMain. The only benchmark found shows no benefit on 16 GB and a slower app launch on 4 GB. Remove it from the default stop list.
   - `MemoryTweak.Trim` runs on every boost with no pressure check. It trims Start, search, the text input host and other shell processes, so on a PC short of RAM they come back from disk when the user alt-tabs mid-game. Replace it.
3. The better tool is the profile Windows itself gives background work. Memory priority LOW (2) and IO priority Low (1) for every survivor the game does not need. VERY_LOW (1) and VeryLow (0) for apps that refused to close. It costs nothing when RAM is plentiful. Under pressure, Windows repurposes their pages first and makes their disk requests wait for idle time. On this 16 GB machine normal-priority standby pages were being repurposed at about 6 GB per hour, so the pressure case is real.
4. Standby purging (ISLC) is placebo on current builds for most PCs and can lengthen loads by throwing away cached game files. Offer it at most off by default, once, before launch, behind a strict free-memory condition.
5. Leave Defender, the page file, memory compression, NTFS last-access updates and the Memory Management registry values alone. Detect bad states and say so.
6. VRAM is the gap nobody handles well. On this 6 GB laptop GPU, desktop apps held 0.85 to 1.5 GB before any game started. PDH reports dedicated VRAM per process without opening a process handle. Wallpaper engines survive today because of the `\steamapps\` keep rule. They should be closed instead.
7. Measure before acting. Per-priority standby sizes and repurpose counters are readable without admin and show whether the game's cached files are being thrown away. That is the signal the "iterate until best" loop needs.

## Facts from the dev machine

All checks ran from a normal, non-elevated process while the developer was working, so the numbers describe a loaded desktop. Nothing was changed.

| Item | Observed |
|---|---|
| OS | Windows 11 Enterprise, build 26300. |
| CPU, GPU | i7-11800H, 11th gen Intel, inside the range of the 2022 Defender counter bug (section 10). RTX 3060 Laptop GPU, 5,994 MB dedicated per DXGI, 6.00 GB per `HardwareInformation.qwMemorySize`. DXGI lists one other adapter, the Microsoft Basic Render Driver, with the software flag set. |
| RAM | Two 8 GB DDR4-3200 SK hynix modules in DIMM A and DIMM B. Rated 3200 MT/s and configured 3200 MT/s. WMI and raw SMBIOS agree. Dual channel at rated speed. Both modules report bank label "BANK 0", so the bank label says nothing about channels. |
| Memory state | Four samples during this research. Available 0.98 to 3.9 GB, Free+Zero 22 to 832 MB, page reads 2 to 375 per second. Commit 19.0 of 30.4 GB at the last sample. |
| Standby by priority | `NtQuerySystemInformation` class 80, MB for priorities 0 to 7: 0, 6, 49, 0, 475, 4194, 0, 0. Zero list 683 MB, free list 0, modified 28 MB. |
| Repurposed since boot | Uptime 37.6 h. Priority 5: 59.1 million pages, about 225 GB, about 6.0 GB per hour. Priority 2: 30.2 million pages, about 115 GB, about 3.1 GB per hour. Priorities 0, 1, 3 and 4 together: about 53 GB. Priorities 6 and 7: none. |
| PDH standby counters | Read side by side with class 80. `Standby Cache Reserve Bytes` equals priorities 0 to 4 (507 MB = 2 + 10 + 32 + 0 + 463). `Standby Cache Normal Priority Bytes` equals priority 5 (4,269 MB). `Standby Cache Core Bytes` equals priorities 6 and 7 (0). |
| Standby lifetime | `\Memory\Long-Term Average Standby Cache Lifetime (s)` read 14,400 while priority-5 pages were churning at about 6 GB per hour. Too slow to drive a pre-launch decision. |
| Page file | System-managed (`PagingFiles` = `?:\pagefile.sys`), 12,800 MB on C:, 2.8 to 3.6 GB in use, peak since boot 6.0 GB. |
| SysMain, WSearch | Both stopped, start type Disabled. `EnablePrefetcher` = 3. |
| Memory compression | No "Memory Compression" process, so compression is off. That matches SysMain being disabled. |
| Leftover registry tweaks | `DisablePagingExecutive` = 1 and `IoPageLockLimit` = 128 MB under `Session Manager\Memory Management`. Both placebo (section 18). |
| NTFS last access | `NtfsDisableLastAccessUpdate` = 0x80000002: system managed, updates enabled. |
| Storage | NVMe SSD (SK hynix PC711). C: and D: both report stornvme.sys and the "compatible storage driver" BypassIO flag. A game file opened non-cached passes the BypassIO query with Defender's WdFilter loaded. |
| Defender | Real-time protection on. WdFilter running, boot start. |
| Process priorities | 126 processes readable without elevation. 122 at memory priority 5, IO Normal, page priority 5. Four at memory priority 2, IO Low, page priority 2 and BELOW_NORMAL CPU class: two started by Task Scheduler (task priority 7), and an Adobe sync process with its child. `ProcessMemoryPriority` equaled `ProcessPagePriority` (class 39) for all 126. |
| Handle access from medium integrity | `PROCESS_QUERY_LIMITED_INFORMATION` plus either `PROCESS_SET_INFORMATION` or `PROCESS_SET_QUOTA` opened explorer, StartMenuExperienceHost, SearchHost, TextInputHost, sihost, RuntimeBroker, NVIDIA Overlay, nvcontainer and Claude. It failed with error 5 for dwm, ctfmon, fontdrvhost, csrss, svchost, MsMpEng and WmiPrvSE. |
| Dedicated VRAM before any game | Three samples, adapter total 0.85, 1.29 and 1.53 GB of 6 GB. Largest: dwm 717 to 889 MB (inflated by double counting, section 16), Brave 288 MB, Claude 136 to 213 MB, Wallpaper Engine's webwallpaper64 120 MB, YouTube Music 102 MB, NVIDIA Overlay about 100 MB across two processes, msedgewebview2 41 to 110 MB, explorer 67 to 82 MB. |
| Wallpaper apps | Wallpaper Engine in `Steam\steamapps\common\wallpaper_engine` (wallpaper64.exe, bin\webwallpaper64.exe and helpers), plus a "Wallpaper Engine Service" that runs wallpaperservice64.exe from System32. Wallpaper Alive in `SteamLibrary\steamapps\common\Wallpaper Alive` (WallpaperAlive.exe, WallpaperAliveMenu.exe). Both main apps match the `\steamapps\` keep rule. |

## Verdict table

| # | Technique | Evidence grade | Recommendation |
|---|---|---|---|
| 1 | Keep SysMain running (drop it from the default stop list) | moderate | must |
| 2 | Detect memory compression off, offer a repair | moderate | should |
| 3 | Memory-list monitor and pressure signals | strong as measurement | must |
| 4 | Background profile for survivors: memory LOW (2), IO Low (1) | moderate mechanism, unmeasured in games | should |
| 5 | Apps that refused to close: memory VERY_LOW (1), IO VeryLow (0) | same | should |
| 6 | Pressure-gated selective trim in place of `MemoryTweak.Trim` | weak | should |
| 7 | High IO priority for the game | placebo | avoid |
| 8 | One conditional standby purge before launch | weak | could, off by default |
| 9 | ISLC-style periodic standby purge | placebo on current builds | avoid |
| 10 | Modified page list flush | placebo | avoid |
| 11 | Forced memory combining | placebo | avoid |
| 12 | Stop Windows Search during play | weak | could |
| 13 | Defender: no disabling, no automatic exclusions | moderate | must |
| 14 | Page file and commit guard, detect only | strong | must |
| 15 | Disable NTFS last-access updates | placebo | avoid |
| 16 | Game drive diagnostics: HDD, SATA, NVMe | strong for HDD | should |
| 17 | BypassIO diagnostic for DirectStorage games | weak | could |
| 18 | RAM configuration diagnostic: single channel, below rated speed | strong | should |
| 19 | Per-process VRAM through PDH, spill detection | moderate | should |
| 20 | Close VRAM hogs, wallpaper engines included | moderate at 8 GB or less, weak above | should |
| 21 | Memory Management registry values | placebo | avoid |
| 22 | Hard working-set minimum on the game | weak, risky | avoid |
| 23 | Enable SeDebugPrivilege to reach system processes | harmful | avoid |
| 24 | Per-game memory and VRAM profile | design, unmeasured | should |

## 1. Working-set trimming (EmptyWorkingSet)

What it does. `EmptyWorkingSet` (psapi.h; kernel32.dll exports it as `K32EmptyWorkingSet`) removes as many pages as it can from a process's working set. The handle needs `PROCESS_QUERY_INFORMATION` or `PROCESS_QUERY_LIMITED_INFORMATION`, plus `PROCESS_SET_QUOTA`. Clean pages go to the standby list and dirty pages to the modified list. Both stay in RAM until the memory manager repurposes them. Touching a page that is still on a list costs a soft fault, which is cheap. Touching one that was repurposed costs a hard fault and a disk read. A dirty page has to reach the page file, or the compression store when compression is on, before its RAM can be reused.

Benefit versus cost.
- The benefit is timing. Under real pressure the memory manager trims working sets anyway, by age, while the game runs. Trimming idle background processes before the game loads moves that work, and the page-file writes for their dirty pages, out of gameplay.
- The cost comes later. Every trimmed page a process needs again is a soft fault if it is still on standby and a hard fault if it is not. With compression off, as on the dev machine, every dirty page trimmed becomes a page-file write. A large blanket trim is a burst of disk writes now and disk reads later.
- Free memory rises for a cosmetic reason. Windows counts standby as available, so moving pages from working sets to standby raises Available without making memory more usable. Bitsum shows a Resource Monitor screenshot with 9,041 MB available, of which 6,627 MB is standby cache. Russinovich made the same argument against RAM optimizers in 2003. The README's "7.4 GB to 9.0 GB" mixes the real gain from closing apps with this cosmetic one.

Bitsum's SmartTrim is the careful version. It is off by default. It acts only when RAM load passes 65% on 16 GB or 75% on 32 GB, only on processes whose working set passes 196 MB or 512 MB, never on the foreground app, and checks every 15 minutes. Bitsum says most PCs with 16 GB or more never need it.

What Light Feather does now (corrected). `MemoryTweak.Trim` (`src/Tweaks/ShellTweak.cs`, lines 165 to 179) runs at the "Memory" step of `GamingMode.Enter`, after apps are closed. It rescans, reclassifies, and calls `EmptyWorkingSet` on every process that is not `IsKept`, skipping only PIDs 0 and 4. `IsKept` (`src/Core/ProcessScanner.cs`, line 30) is false for both `Verdict.Close` and `Verdict.Protected`.
- What it cannot reach. A medium-integrity test process was refused `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA` on dwm, csrss, fontdrvhost, ctfmon, svchost, MsMpEng and WmiPrvSE. These run at System integrity. The default mandatory label policy blocks write-type rights such as `PROCESS_SET_QUOTA` from lower integrity levels, and their DACLs do not grant it to the user either. Light Feather runs at High integrity and has no privilege code (no `AdjustTokenPrivileges` anywhere in `src/`), so it never enables SeDebugPrivilege. The same denials are expected when it runs elevated. I could not test elevated on the dev machine.
- What it does reach. The user's shell, which lives under C:\Windows and therefore counts as Protected: StartMenuExperienceHost, SearchHost, TextInputHost, sihost and RuntimeBroker all opened in the test, and so did explorer, which gets trimmed whenever the shell stays running. SecurityHealthSystray and smartscreen are in `NeverTouch`, which makes them Protected rather than kept, so they get trimmed too if their handles open. Every app that refused to close.
- No pressure check. A 32 GB PC with 20 GB free still gets the trim on every boost.

On a PC with spare RAM the trimmed shell pages come back from standby and nobody notices. On a PC under pressure they come back from disk when the user opens Start or alt-tabs mid-game. That second case is the one Light Feather is for.

Recommendation. Remove the blanket trim. Apply the background profile (sections 2 and 6) on every boost, and keep a selective trim only behind a pressure gate.
- Gate: `MEMORYSTATUSEX.dwMemoryLoad` above 65% on machines up to 16 GB or 75% at 32 GB and up, or the per-game profile predicts a shortfall (section 21).
- Candidates: user-session processes outside the needed set, not the foreground process, working set above 196 MB on 16 GB or 512 MB on 32 GB.
- Never trim the shell processes listed above, dwm, csrss, audiodg, ctfmon, fontdrvhost, Defender, any session 0 process, the game and its children, or anything in the needed set.
- Run it once, before the game loads.
- `MainForm`'s `TrimSelf` only touches Light Feather's own process and can stay.

Grade: weak. The mechanism is documented and no frame-time study exists. The blanket version is placebo at best.

## 2. Memory priority

API (Microsoft Learn).
- `SetProcessInformation(hProcess, ProcessMemoryPriority, &info, sizeof(MEMORY_PRIORITY_INFORMATION))`, kernel32.dll, Windows 8 and later. The handle needs `PROCESS_SET_INFORMATION` (0x0200). `GetProcessInformation` reads the value. On the dev machine it worked with only `PROCESS_QUERY_LIMITED_INFORMATION`.
- `ProcessMemoryPriority` is 0 in `PROCESS_INFORMATION_CLASS`. `MEMORY_PRIORITY_INFORMATION` is one ULONG.
- Values: `MEMORY_PRIORITY_VERY_LOW` 1, `LOW` 2, `MEDIUM` 3, `BELOW_NORMAL` 4, `NORMAL` 5. Normal is the default for every process.
- Microsoft describes it as the default priority of the physical pages that enter the process working set. Priority decides how long pages stay before trimming, and the memory manager trims lower-priority pages first. The remarks suggest lowering it for background work such as indexing.
- Windows keeps standby pages on eight lists, priority 0 to 7, and repurposes from the lowest list first (Windows Internals; the AskPerf blog notes that processes default to page priority 5).

Measured on the dev machine.
- `GetProcessInformation(ProcessMemoryPriority)` returned the same value as `NtQueryInformationProcess(ProcessPagePriority = 39)` for all 126 readable processes. It is one setting under two names.
- Windows uses it. Processes started by Task Scheduler tasks at the default task priority 7 ran at BELOW_NORMAL CPU class, memory priority 2 and IO Low. Microsoft's `TaskSettings.Priority` page documents only the CPU class mapping. The memory and IO values come from this measurement.
- An Adobe sync process and its child both ran at memory 2 and IO Low. That fits inheritance from parent to child, but one case proves little.
- The low-priority standby lists were nearly empty (0 to 475 MB each), so the memory manager repurposed priority-5 pages at about 6 GB per hour. On this 16 GB machine, a game's cached files at priority 5 compete directly with every desktop app's cache. Moving survivors to priority 2 puts their future pages on a list that gets repurposed first.

Why not background mode. `SetPriorityClass(PROCESS_MODE_BACKGROUND_BEGIN)` lowers CPU, memory and IO scheduling together. Microsoft's remarks explain why it exists: a low CPU priority alone does not stop a process from hurting responsiveness through disk and memory use. The mode only applies to the calling process, though, so Light Feather has to set memory and IO priority on other processes directly. The exact values background mode uses are not documented.

What it means for Light Feather. Normal (5) is the highest value the API accepts, and the game already has it. The lever is lowering what the game does not need. With plenty of RAM nothing changes. Under pressure their pages, and the cache pages they read in, go first.

Caveat. Microsoft describes the priority given to pages as they enter the working set. Pages already resident probably keep their old priority until they are faulted in again, so apply the change as soon as the boost starts. I found no gaming measurement of this.

Values. LOW (2) for survivors outside the needed set, matching Task Scheduler. VERY_LOW (1) for apps that refused to close. Journal the old value before changing it and restore it on exit. A process that exits takes the setting with it.

Grade: moderate for the mechanism, effect in games unmeasured. Cost: one `OpenProcess` and two calls per process.

## 3. Standby list purge and ISLC

API. `NtSetSystemInformation(SystemMemoryListInformation = 80 (0x50), &command, sizeof(int))`, ntdll.dll. `SYSTEM_MEMORY_LIST_COMMAND`: 0 MemoryCaptureAccessedBits, 1 MemoryCaptureAndResetAccessedBits, 2 MemoryEmptyWorkingSets, 3 MemoryFlushModifiedList, 4 MemoryPurgeStandbyList, 5 MemoryPurgeLowPriorityStandbyList. The caller needs `SeProfileSingleProcessPrivilege` enabled. Administrators hold it, disabled by default. Without it the call returns `STATUS_PRIVILEGE_NOT_HELD` (0xC0000061). Process Hacker's memlists.c maps "Empty standby list" to command 4 and "Empty priority 0 standby list" to command 5. RAMMap offers the same operations.

The query side needs no privilege. `NtQuerySystemInformation(80)` returned `SYSTEM_MEMORY_LIST_INFORMATION` (176 bytes on x64) to a normal process: zero, free, modified, modified-no-write and bad page counts, standby pages per priority, repurposed pages per priority since boot, and modified pages bound for the page file. Section 15 builds on it.

What a purge does. It moves standby pages to the free list, and the zero-page thread zeroes them in the background. Later allocations take zeroed pages instead of repurposing standby pages. Repurposing is the normal path and it is cheap. The only work a purge saves is the zeroing that a demand-zero fault would otherwise do inline, a few microseconds per 4 KB page. What it costs is the cache. Files that would have come back from RAM now come from disk. That includes the game's own files from its last session and files the prefetcher loaded for this launch.

ISLC. Wagnardsoft's Intelligent Standby List Cleaner (2018) purges when the standby list passes one size and free memory is below another. Both default to 1,024 MB, and it polls about every 500 ms according to a post on its forum. It appeared after stutter reports on Windows 10 1703 and later builds, where users saw standby memory not being handed back. The evidence is forum threads and articles (gHacks, Guru3D, EA and Blizzard forums, MakeUseOf). I found no controlled frame-time comparison. A Bitsum QA engineer wrote that the problem went away for him on Windows 10 1909 and later. Microsoft's Tech Community has recent threads about stutter on Windows 11 24H2 and 25H2 that mention standby memory. They are anecdotal too.

ISLC also has a timer-resolution option. Timers belong to another topic, but one point affects how to read ISLC reports. Since Windows 10 2004, a timer resolution request mostly affects the process that makes it (Bruce Dawson measured this), and on Windows 11 Microsoft says requests from processes whose windows are occluded or minimized may be ignored. Whatever users felt from that option on older builds does not carry over.

Bitsum leaves its own purge off by default. When enabled it purges only when free RAM, cache excluded, is below 1,024 MB on 16 GB or 2,048 MB on 32 GB, and only while its Performance Mode is active.

When could a purge help? When Free+Zero is near zero and the game is about to allocate a lot, a pool of pre-zeroed pages saves some zeroing during the load. That is the whole upside. On 8 GB machines the real problem is that the game and the desktop do not fit together. A purge creates no memory, because standby pages would have been repurposed anyway. Closing apps helps. Purging does not.

Verdict.
- Periodic purging during play: placebo on current builds for most PCs, and harmful to streaming when it drops data the game reads again.
- One purge before launch on a machine with an empty free list: weak evidence, small possible benefit.
- Light Feather: optional, off by default, only in the manual "boost, then launch" path, only when Free+Zero is below 1 GB and standby is above 1 GB (double both on 32 GB), only once, and never after the game process exists. Command 5 (priority 0 only) is harmless and nearly useless. Priority 0 held 0 to 2 MB on this machine.

## 4. Modified page list flush

Command 3 makes the modified page writer write every dirty page now. The pages then sit on standby, so nothing becomes free. The cost is a burst of disk writes, or compression CPU time when compression is on, for work Windows would do later anyway. The modified list held 28 MB on the dev machine. No gaming benefit. Avoid.

## 5. Memory combining

Windows 8.1 and later merge identical private pages into one copy-on-write page. Kaimi.io, citing Windows Internals 7th edition, says the OS looks for duplicates every 15 minutes. A Microsoft blog from 2012 says page combining is on by default on client Windows 8 and off on Server 2012. `Get-MMAgent` shows the setting.

A tool can force a pass with `NtSetSystemInformation(SystemCombinePhysicalMemoryInformation = 130, &MEMORY_COMBINE_INFORMATION_EX, size)` with `SeProfileSingleProcessPrivilege` enabled. The struct is `{ HANDLE Handle; SIZE_T PagesCombined; ULONG Flags; }`, and flag 4 means common pages only. Forcing it scans physical memory, which costs CPU time, to save a modest amount of RAM, and every later write to a combined page takes a copy fault. Page combining also had a side channel that let one process infer another's memory contents (Kaimi.io, 2020; Microsoft told the author it was mostly fixed). No gaming benefit found. Avoid.

## 6. IO priority

API.
- `NtSetInformationProcess(h, ProcessIoPriority = 33, &ULONG, 4)` to set and `NtQueryInformationProcess` with the same class to read, both in ntdll.dll. Setting needs `PROCESS_SET_INFORMATION`. Reading worked with only `PROCESS_QUERY_LIMITED_INFORMATION` on the dev machine.
- Values (`IO_PRIORITY_HINT`): 0 VeryLow, 1 Low, 2 Normal (the default), 3 High, 4 Critical. phnt marks Critical as reserved for the memory manager and not available to applications.
- Privilege. ntdoc's PROCESSINFOCLASS page says setting it requires `SeIncreaseBasePriorityPrivilege`. phnt annotates the privilege only on the thread class. I could not settle whether the check covers every value or only raising above Normal. Enable the privilege once per boost (administrators hold it, disabled by default) and treat `STATUS_PRIVILEGE_NOT_HELD` (0xC0000061) as "skip this process".
- Can user mode set High? An elevated process with the privilege enabled and `PROCESS_SET_INFORMATION` on the target can, according to ntdoc. It does not matter, because High does nothing on the standard disk path.

How Windows enforces it. The storage class driver decides. classpnp sits under disk.sys above the NVMe, SATA and USB miniports. Microsoft's public Windows-driver-samples source shows:
- Any request at or below Low counts as idle when the disk supports idle priority (`ClasspIsIdleRequestSupported` in classp.h). Support defaults to on (`IdlePrioritySupported` starts TRUE in `ClasspInitializeIdleTimer`). So Low and VeryLow behave the same.
- Idle requests wait in a separate queue. One is released after 12 ms without normal IO (`CLASS_IDLE_INTERVAL`, which is also the minimum), with at most one idle request in flight (`IdleOutstandingIoMax`, default 1). A starved idle request still goes through every 500 ms (`CLASS_STARVATION_INTERVAL`).
- Per-disk overrides live under the disk's `Device Parameters\Classpnp` key in the Enum tree: `IdlePrioritySupported`, `IdleInterval`, `IdleOutstandingIoMax` (REG_DWORD). Light Feather should not touch them.
- There is no separate path for High. The public storahci sample passes a priority only to hybrid (SSHD) drive caching and has no NCQ priority mapping.
- Windows Internals 6th edition describes the same scheme with a 50 ms delay, and the in-box driver may differ from the public sample. Microsoft's FILE_IO_PRIORITY_HINT_INFO page calls IO priorities hints whose effect depends on the drivers.

Windows uses this itself. Task Scheduler tasks ran at IO Low on the dev machine. Windows Internals lists Superfetch, defragmentation, Defender scans and search indexing among the users of very-low-priority IO.

What to do.
- IO Low (1) for survivors outside the needed set. It equals VeryLow in classpnp and matches Task Scheduler. It matters most when a background app reads or writes heavily during a load or while the game streams assets. NVMe with deep queues feels it less than SATA or a hard drive.
- VeryLow (0) for apps that refused to close.
- Normal for anything the user keeps on purpose to use during play, such as a music player or a browser with a stream. A local music player whose reads become idle IO could wait up to 500 ms per read while the game loads.
- Never touch the needed set or services.
- Raising the game to High is effectively Normal on the standard stack, needs a write handle to the game process (anti-cheat exposure), and needs a privilege. Placebo. Avoid.

Priority inversion. A Low or VeryLow process that holds a lock or a file another process needs can stall the waiter. Windows Internals also notes that very-low-priority IO makes the cache manager skip read-ahead and write through for that process. That is fine for background apps and wrong for anything the game talks to.

## 7. SysMain

Evidence.
- Windows Latest, 26 October 2026, two machines. On a 16 GB PC, disabling SysMain changed boot and app launch times little or not at all. On a 4 GB VM, a restart got faster (42.83 s to 35.18 s) but ClipChamp's launch got much slower (3.14 s to 8.48 s), and cached memory fell by only about 100 MB. Deleting the Prefetch folder did not help either.
- The same article cites Tom's Hardware from 2007 (Vista, 512 MB, hard drive), where SuperFetch cut OpenOffice Writer's launch from 9 s to 2 to 4 s, and Microsoft's 2009 statement that Superfetch is turned off on SSDs with good random-read performance.
- Windows Internals 7th edition, quoted on Guru3D: at startup the SysMain service tells the Store Manager to create the system store that memory compression uses. Noverse: without SysMain the Memory Compression process is never created and MMAgent settings do not apply. The dev machine shows it: SysMain disabled, no compression.
- What happens to an existing compression store when SysMain is stopped at runtime, which is what Light Feather does, is not documented.

Recommendation. Remove `new CuratedService("SysMain", "Preloads apps into memory")` from `Defaults.Services` (`src/Core/Defaults.cs`, line 88). Make it opt-in for anyone who wants it. Report a disabled SysMain in diagnostics together with the compression repair from section 8. Must.

## 8. Memory compression

- On by default on client Windows since Windows 10. Instead of writing modified pages to the page file, the memory manager compresses them into a store owned by the Memory Compression minimal process.
- TweakTown (2026, one laptop, 20 minutes, same workload): with compression off, page-file writes rose from 0.09 GB to 3.1 GB, page-file usage from about 5% to 37%, and page-file reads from 0.9 GB to 1.7 GB. Available RAM fell from 3.3 GB to 2.7 GB. CPU use was 7.2% with compression and 7.8% without. Nobody has published a game frame-time test.
- Keep it on. Turning it back on needs SysMain running, `Enable-MMAgent -MemoryCompression` (admin) and a restart.

Detection without admin: no process named "Memory Compression" (`Process.GetProcessesByName("Memory Compression")` is empty), or `HKLM\SYSTEM\CurrentControlSet\Services\SysMain\Start` (REG_DWORD) equal to 4, which means Disabled. Offer a one-time repair after explicit consent. It is a persistent change, so it belongs outside the reversible gaming-mode toggle and must never run silently. Should.

## 9. Windows Search

- Since 20H1 (build 19025) the indexer watches for peak usage and throttles or stops when gaming mode, power saving or low power mode is on, when CPU use passes 80%, or when disk use passes 70% (Thurrott's report on build 19025; the Insider blog announced the algorithm).
- Microsoft's Windows Search Platform blog describes the 20H1 backoff that follows the power mode.
- Its background IO already runs at very low IO priority (Windows Internals).

Stopping WSearch for a session saves some RAM and avoids indexing work after a large game patch. The FPS gain is close to zero. Light Feather already stops it (`Defaults.cs`, line 89), and the stop is reversible. Keep it as an option. On the dev machine it is disabled outright by another tool. Could.

## 10. Microsoft Defender

- FPS. Kaspersky's test (22 March 2023; Windows 10; i7-12700K; RTX 2070; five games; FPS only) compared Windows Defender, Norton 360 for Gamers and Kaspersky Internet Security with no antivirus. In four of the five games the differences stayed within measurement error. A vendor ran it, but it is a measurement, and it matches how real-time scanning works: the cost lands on file open, create and write, not on each frame.
- Load times. The evidence is anecdotal. A LINQPad forum thread traced slow first runs to cloud-delivered protection, and an old Dark Age of Camelot guide reports faster loads with exclusions. I found no controlled game load-time test.
- Where the cost lands: the first launch after an update, patching, shader-cache writes, mod installs, and games that open thousands of small files.
- DirectStorage. On the dev machine a game file passed the BypassIO query with WdFilter loaded, so Defender's filter does not block the DirectStorage fast path there.
- Exclusions, weighed honestly. An exclusion would speed up file-heavy work in that folder. It would also let anything dropped there run without a scan on access: mods, workshop items, downloaded maps, cracked files, a compromised update. A process exclusion skips every file the game process opens, downloads included. Microsoft's exclusion guidance warns against excluding folders users can write to and notes that attackers look for existing exclusions. Game folders are writable by the user. The benefit is unmeasured and the risk is concrete, so a one-click tool should not make that trade for the user.
- Dev Drive (Windows 11, ReFS) with Defender's performance mode scans asynchronously instead of blocking each open. Microsoft built it for developer workloads. XDA's game-library test is anecdotal, and anti-cheat compatibility with ReFS game libraries is unknown. It can appear as advice, with the trade-off stated.
- Intel 8th to 11th gen counter bug (TechPowerUp, June 2022). Defender sometimes programs the fixed performance counters (IA32_FIXED_CTR_CTRL, MSR 0x38D, value 0x222), costing up to about 6% in Cinebench on an i9-10850K. The workarounds write the MSR through a kernel driver. I found no confirmed Microsoft fix. Light Feather should not ship an MSR-writing driver. Anti-cheats block known vulnerable drivers, and a driver adds attack surface.

Recommendation: never disable real-time protection and never add exclusions automatically. Must.

## 11. Page file and commit

- Microsoft's sizing article: page files are system-managed by default. A system-managed page file grows when commit charge passes 90% of the commit limit, up to 3 times RAM or 4 GB, whichever is larger, capped at one eighth of the volume. Its minimum depends on recent commit history, RAM divided by 8 (up to 32 GB), and the crash-dump setting.
- Disabling or shrinking it lowers the commit limit. A game that commits a lot then fails with out-of-memory errors even when RAM looks free.
- Reading it. `GlobalMemoryStatusEx` field names mislead: `ullTotalPageFile` is the commit limit and `ullAvailPageFile` is the commit still available. `PagingFiles` (REG_MULTI_SZ) under `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management` holds the configuration. `?:\pagefile.sys` is the "automatically manage all drives" setting seen on the dev machine. An entry with two numbers after the path is a custom size in MB. An empty value means no page file.
- Light Feather: warn when there is no page file, when a custom maximum is small, or when available commit is below the game's known peak commit plus a margin. Never change it automatically. Must, as a guard.

## 12. NTFS last-access updates

- Controlled by `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\NtfsDisableLastAccessUpdate` (REG_DWORD, a bitfield since 1803: 0x1 disabled, 0x2 system managed, 0x80000000 flags initialized) and `NtfsLastAccessUpdatePolicyVolumeSizeThreshold` (MS-FSA product behavior notes). `fsutil behavior set disablelastaccess` writes the same value.
- NTFS keeps the exact value in memory and defers the on-disk update for up to an hour, folding it into other metadata writes (fsutil docs).
- A game that reads the same files over and over pays at most one deferred metadata write per file per hour. No measurement shows a gaming effect, and the change needs a reboot. Placebo. Avoid. The dev machine has the default, 0x80000002.

## 13. DirectStorage, BypassIO, Dev Drive and the game's drive

- DirectStorage is an API the game uses. Light Feather cannot turn it on.
- Measured gains on NVMe are modest. Ars Technica (GDC 2022 Forspoken demo): throughput rose from 2,862 MB/s with Win32 to 4,829 MB/s with DirectStorage, and the load fell from 2.1 s to 1.9 s. Digital Foundry (shipping Forspoken, 31 January 2023): 4.1 s with DirectStorage against 5.4 s without on a Core i9-12900K with NVMe, 6.8 s against 11.7 s on a Ryzen 5 3600, and 10.2 s from a SATA SSD. With DirectStorage on, Windows 11 loaded in 6.8 s and Windows 10 in 8.8 s. Digital Foundry also found that on GPUs with 8 GB or less, Forspoken's textures often never finished loading. Fast streaming does not help when VRAM is full (section 16).
- BypassIO (Windows 11) lets DirectStorage reads skip the file-system filter stack when every filter and the storage driver support it. `FSCTL_MANAGE_BYPASS_IO` reports the state to a normal process (code in the C# section):
  - `FS_BPIO_OP_GET_INFO` on the volume root returns the storage driver name, the count of active BypassIO streams, and out-flags. 0x8 means a compatible storage driver, 0x4 means a filter blocked attach, 0x1 and 0x2 mean the volume stack or the stream is paused.
  - `FS_BPIO_OP_QUERY` on a file returns an NTSTATUS, and on failure the blocking driver's name and a reason. Open the file with `FILE_FLAG_NO_BUFFERING`. A cached handle always fails with 0xC00004D5 (`STATUS_NOT_SUPPORTED_WITH_CACHED_HANDLE`) from ntfs.sys, which says nothing about the stack.
  - Dev machine: stornvme.sys compatible on C: and D:, and a game file query returned status 0.
  - Tell the user only when the query fails for a game known to use DirectStorage, and name the driver. Never unload filters.
- Drive type. PCWorld (February 2025) compared a WD SN770 NVMe drive with a Seagate BarraCuda hard drive: Cyberpunk 2077 loaded in 6 s against 63 s, Marvel Rivals in 8 s against 67 s, Vermintide 2 in 14 s against 22 s. TechSpot (2025) saw slow asset loading and noticeable stutter in Black Myth: Wukong on a 5,400 rpm drive, and Assassin's Creed Shadows warns when installed on a hard drive. Past "any SSD" the differences shrink: TechSpot (2020) found most games within about 2 s between SATA and the fastest PCIe 4.0 drive, and Tom's Hardware (2026) found measurable 1% low differences between SATA and PCIe in only 2 of 11 games (Forspoken, Ratchet & Clank).
- Light Feather: when a game is detected, find its install volume, query `IOCTL_STORAGE_QUERY_PROPERTY` for seek penalty and bus type (no admin), and tell the user if it sits on a hard drive (strong evidence) or a SATA SSD (mild). Should.
- Never clear shader caches (DirectX Shader Cache, NVIDIA and AMD caches) as part of a cleanup. Rebuilding them causes compile stutter on the next run.

## 14. RAM configuration

- TechSpot (December 2025; Ryzen 7 9700X, RTX 5090, DDR5-6000, 13 games): one stick against two at 1080p cost 12% of average FPS and 16% of 1% lows. At 4K the losses were 9% and 13%. PC Gamer's write-up notes that the size of the hit depends on the CPU.
- TechSpot (July 2024; RTX 4090 at 1080p; 13 games): XMP or EXPO against the base JEDEC speed gained 12% on a Ryzen 7 7700X, 11% on a Core i7-12700K, and 4% on both the Ryzen 7 7800X3D and the Core i7-14700K.
- Either problem costs more than every memory tweak in this file combined, and software cannot fix it. Light Feather can find it and say so.

Detection, no admin needed.
- SMBIOS type 17 records through `GetSystemFirmwareTable('RSMB', 0, ...)`, kernel32.dll. Offsets verified on the dev machine (SMBIOS 3.3): Size at 0x0C, Device Locator string at 0x10, Bank Locator string at 0x11, Memory Type at 0x12 (0x1A DDR4, 0x22 DDR5, 0x1E LPDDR4, 0x23 LPDDR5), Speed at 0x15 (rated MT/s), Part Number string at 0x1A, Configured Memory Speed at 0x20. Code in the C# section.
- WMI `Win32_PhysicalMemory` (`Capacity`, `Speed`, `ConfiguredClockSpeed`, `DeviceLocator`, `SMBIOSMemoryType`) gives the same data but needs a reference to System.Management.dll, a framework assembly. The SMBIOS route stays P/Invoke only.

Heuristics.
- One populated module: likely single channel. Skip the warning for soldered LPDDR memory, which can report one device while running several channels.
- Two modules of different sizes: part of the memory runs single channel.
- Configured speed below rated speed: the memory runs below what the module supports. Causes include CPU or board limits and more than one module per channel (Supermicro's FAQ covers population rules), so phrase it as information, not a fault.
- XMP or EXPO off: SMBIOS `Speed` usually reports the JEDEC rating, not the XMP profile, so this cannot be detected reliably. Dell's knowledge base explains that XMP kits run at base speed until XMP is enabled in firmware. At most, say "running at the standard speed for this memory type; if your kit is rated higher, enable XMP or EXPO in firmware".
- Dev machine: two 8 GB DDR4-3200 modules at 3200. No warning.

Should. Diagnostic only, cached once per boot.

## 15. Memory pressure signals and a memory-list monitor

Signals Light Feather can read without admin.
- Free+Zero, standby per priority and the modified list: `NtQuerySystemInformation(80)` or PDH. The PDH mapping measured on the dev machine: Reserve = priorities 0 to 4, Normal Priority = 5, Core = 6 and 7.
- Repurposed pages per priority, cumulative since boot. Only class 80 has these; PDH has no equivalent. The delta across a game session shows how much cache the memory manager threw away, and at which priority.
- `\Memory\Pages Input/sec`: pages read from disk to resolve hard faults. Sustained high values while the game runs mean real paging.
- `\Memory\Long-Term Average Standby Cache Lifetime (s)`: Microsoft's cache troubleshooting guide treats values under 1,800 s as a sign of memory pressure. It is a long average. It read 14,400 s here while priority-5 pages churned at about 6 GB per hour, so use it as a trend, not a trigger.
- Available commit: `ullAvailPageFile` from `GlobalMemoryStatusEx`.

How to use them.
- Before launch: call it pressure when `dwMemoryLoad` passes the thresholds in section 1, or when Free+Zero plus priority 0 to 4 standby is smaller than the growth the per-game profile expects.
- During play, on the Guard's 2 s tick: sample class 80 and Pages Input/sec, log them, and apply the background profile to new non-needed processes. Take no other memory action mid-game.
- After the session: store the priority-5 repurpose delta and average Pages Input/sec in the per-game profile.

Measurement protocol for the test machine, never the dev machine. Run the same scene three times with and three times without the background profile, at the same desktop load. If the profile works, repurposing shifts from priority 5 to priorities 1 and 2 and Pages Input/sec drops. Pair it with frame-time capture from the CPU and frame-pacing research to see whether 1% lows follow. Keep the technique only if they do.

Must. Every memory action in this file depends on these numbers.

## 16. VRAM hogs and per-process GPU memory

Why it matters (Microsoft docs, paraphrased).
- DXGI 1.4: the video memory budget moves as background processes wake and sleep. An app that goes over budget can be frozen intermittently so other apps can run, or its allocations can fail.
- D3D12 residency: when memory is overcommitted, the video memory manager evicts allocations, and moving them to system memory is a last resort. Either way the game stutters.
- D3D12 memory management: available memory shifts with background activity such as a browser or a video.
- On this 6 GB card, desktop apps held 0.85 to 1.53 GB, 14% to 25% of VRAM. On 12 to 24 GB cards this rarely matters.

How to read it.
- PDH counters: `\GPU Process Memory(*)\Dedicated Usage`, plus `Shared Usage`, `Local Usage`, `Non Local Usage` and `Total Committed`. Instance names look like `pid_<pid>_luid_0x<high>_0x<low>_phys_<n>`. `\GPU Adapter Memory(*)\Dedicated Usage` gives the adapter total, instance `luid_..._phys_0`. All were present on the dev machine.
- They arrived with GPU monitoring in Task Manager (Windows 10 Fall Creators Update, 1709, per the DirectX blog) and need a WDDM 2.0 driver or newer. They are raw byte counts, so one `PdhCollectQueryData` call is enough. `PdhAddEnglishCounterW` keeps the paths working on non-English Windows.
- No process handle is opened, so there is no anti-cheat exposure.
- Pitfall: per-process numbers double count shared allocations. Microsoft's example, as summarized by comcomponent: a window's contents count for the app, for csrss.exe and for dwm.exe. Do not treat dwm.exe or csrss.exe as hogs, and do not sum per-process values.
- Mapping the LUID to a GPU: `CreateDXGIFactory1`, `IDXGIFactory1::EnumAdapters1` and `IDXGIAdapter1::GetDesc1` (dxgi.dll) return each adapter's name, `DedicatedVideoMemory`, LUID and flags. Format the LUID as `luid_0x{High:x8}_0x{Low:x8}` to match PDH, and compare case-insensitively: PDH returned the adapter instance with upper-case hex (`luid_0x00000000_0x000179AE_phys_0`) on the dev machine. Verified there: the RTX 3060 Laptop GPU is `luid_0x00000000_0x000179ae`, and the other LUID belongs to the Microsoft Basic Render Driver, which has the software flag (2). Skip software adapters.
- Total VRAM: DXGI's `DedicatedVideoMemory` (5,994 MB here). The registry gives the same: `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\<0000, 0001, ...>\HardwareInformation.qwMemorySize` (REG_QWORD), 6.00 GB here.
- `D3DKMTQueryStatistics` (gdi32.dll) returns the same data per process and segment, and System Informer's gpumon.c uses it. It needs adapter LUIDs, process handles and a large union struct. PDH is far simpler from C#.

Spill heuristic. If the game's dedicated usage reaches about 90% of the adapter's VRAM and its `Shared Usage` keeps climbing across samples, the game is spilling into system RAM over PCIe. Tell the user which non-needed apps hold VRAM and suggest a lower texture setting. The 90% threshold is a starting point to tune with data, not a measured value.

What to do.
- Show a GPU memory column on the Apps tab next to RAM.
- When the GPU has 8 GB or less, or adapter usage before launch is already high, close non-needed VRAM users first: wallpaper engines (section 17), browsers, Electron and WebView2 apps.
- For apps the game needs (Discord, Steam), suggest turning off hardware acceleration in their own settings. That trades VRAM for some CPU time.
- Should.

## 17. Wallpaper engines

- Light Feather keeps Wallpaper Engine and Wallpaper Alive today because their paths contain `\steamapps\`, which is in `Defaults.GamingPaths`. They are not games, and no game needs them.
- `VisualTweak.HideWallpaper` turns off the Windows desktop wallpaper through `IDesktopWallpaper`. That does nothing to an app that draws its own wallpaper window.
- Wallpaper Engine's help pages say it pauses by default when another application is fullscreen. A paused wallpaper keeps its memory, and the "Stop (free memory)" setting unloads it. Application rules can stop it for specific programs. Its webwallpaper64 process held 120 MB of VRAM on the dev machine.
- Recommendation: add an exception that overrides the path rule for wallpaper64.exe, wallpaper32.exe, webwallpaper64.exe, WallpaperAlive.exe and WallpaperAliveMenu.exe. Close them during a boost on GPUs with 8 GB or less, and reopen them on exit if the restore step can relaunch apps. Otherwise tell the user to set Wallpaper Engine's fullscreen behavior to "Stop (free memory)". Leave the Wallpaper Engine Service alone. It runs from System32, is 3 MB, holds no VRAM, and is Protected anyway.
- Should.

## 18. Memory Management registry values that do nothing

- `IoPageLockLimit`: ignored since Windows 2000 SP1. The kernel no longer contains the string (Jamie Hanrahan on the TweakTown forums, 2002; Ars OpenForum, 2002). The dev machine has it set to 128 MB.
- `SecondLevelDataCache`: used only when the HAL cannot detect the L2 cache (Microsoft docs).
- `LargeSystemCache`: a server-era bias toward the file cache. A 2010 registry survey (nyanp) says it is likely unused since Vista. Weak source.
- `DisablePagingExecutive`: keeps kernel and driver code resident. With 16 GB the kernel is not being paged out in practice, and no measurement shows a gaming effect. The dev machine has it set to 1.
- `ClearPageFileAtShutdown`: a security feature that slows shutdown.

Light Feather should write none of these. Diagnostics can list them as "left by another tweak tool, no effect" and offer to restore defaults with consent.

## 19. Hard working-set minimum on the game

`SetProcessWorkingSetSizeEx(game, min, max, QUOTA_LIMITS_HARDWS_MIN_ENABLE)` pins the game's pages at everyone else's expense. It needs `PROCESS_SET_QUOTA` on the game process, which exposes Light Feather to anti-cheat handle checks, and `SeIncreaseWorkingSetPrivilege` to raise the minimum. Microsoft's docs say working set sizes do not guarantee that memory stays resident. When RAM runs short, the system pages other processes harder instead. Avoid.

## 20. SeDebugPrivilege

Enabling SeDebugPrivilege is how admin tools get past the integrity and DACL checks that stop Light Feather from opening dwm, csrss and service hosts. Light Feather should not enable it. Those are exactly the processes it should neither trim nor deprioritize, so the privilege buys nothing for this topic. It would widen the damage any bug in Light Feather could do. A tool that holds debug rights near a running game may also look suspicious to anti-cheat software. I found no documented case of that, so treat it as a risk, not a fact. Treat a failed `OpenProcess` as "leave it alone". Avoid.

## 21. Per-game memory and VRAM profile

After each session, store for the game: peak private bytes (`PROCESS_MEMORY_COUNTERS_EX.PrivateUsage`), peak working set, peak dedicated and shared VRAM from PDH, the priority-5 repurpose delta, and average Pages Input/sec. Light Feather already reads `GetProcessMemoryInfo` with `PROCESS_QUERY_LIMITED_INFORMATION`, so this needs no new access to the game process. The next boost uses the profile to decide whether a pressure trim or a VRAM cleanup is worth doing. That is the "knows what this game needs" part for memory. Should.

## Proposed Smart Boost memory and IO flow

Inputs.
- RAM: `GlobalMemoryStatusEx` (`dwMemoryLoad`, `ullAvailPhys`, `ullTotalPageFile` as the commit limit, `ullAvailPageFile` as available commit), class 80 memory lists, PDH `\Memory\Pages Input/sec`.
- VRAM: DXGI adapters (name, LUID, dedicated size), PDH adapter and per-process dedicated and shared usage.
- Diagnostics, cached once per boot: SMBIOS RAM layout, SysMain start type and the Memory Compression process, page file and commit, game drive type and BypassIO state, leftover placebo registry values.
- The per-game profile from earlier sessions.

Order inside `GamingMode.Enter`.
1. Build the needed set: the game process tree, launcher, anti-cheat, overlay, voice chat, audio, GPU and peripheral software, capture tools, and anything the user keeps for this game.
2. Close apps (existing step). Wallpaper engines no longer get the `\steamapps\` exemption.
3. Background profile. Memory LOW (2) and IO Low (1) for user-session survivors outside the needed set and outside C:\Windows. Memory LOW only, IO left at Normal, for apps the user keeps on purpose to use during play. Memory VERY_LOW (1) and IO VeryLow (0) for apps that refused to close. Skip any process whose `OpenProcess` fails. Journal before each change.
4. Pressure check, then the selective trim from section 1 if needed. This replaces `MemoryTweak.Trim`. The `FreeMemory` setting keeps its name and now means "background profile, plus a trim only under pressure".
5. Optional purge, off by default, under the conditions in section 3.
6. VRAM check. If a non-needed process holds more than about 150 MB dedicated, or adapter usage before launch is above about 15% of VRAM, list the hogs. Closing goes through `AppCloser` like any other app. Needed apps get a hardware-acceleration tip.
7. Show diagnostics. Report only. Change nothing without consent.

During play (Guard tick). Apply the background profile to new non-needed processes. Sample class 80, Pages Input/sec, and the game's dedicated and shared VRAM. Flag a spill. Log everything for the profile.

On exit. Restore each journaled priority after checking `GetProcessTimes` creation time against the journal to rule out PID reuse, and only if the current value is still the one Light Feather set. Trims and purges have nothing to restore, because working sets and the cache refill by themselves. Update the per-game profile.

Journal (`active.json`). One record per changed process: `{Pid, CreatedFileTime, Name, OldMem, NewMem, OldIo, NewIo}`, written before the change.

## C# reference (P/Invoke, .NET Framework 4.8)

Light Feather builds AnyCPU with `Prefer32Bit` false, so it runs 64-bit on 64-bit Windows. Struct offsets below hold for x64 and, unless noted, x86.

Checked on the dev machine: all the snippets below compiled together with the .NET Framework 4.x C# compiler (x64), with a stub `Native` class. The read-only ones ran and returned the values in the facts table: `QueryMemoryLists`, `ReadCounterArray`, `ParseGpuInstance`, `Adapters`, `TotalVramBytes`, `MemoryModules`, `BypassIo.VolumeInfo` and `BypassIo.FileQuery`. `Lower`, `Restore`, `PurgeStandby` and `EnablePrivilege` compiled but were not run, because they change state. `Native.cs` already declares `OpenProcess`, `CloseHandle`, `GetCurrentProcess`, `OpenProcessToken`, `GetProcessTimes`, `K32EmptyWorkingSet`, `K32GetProcessMemoryInfo`, `GlobalMemoryStatusEx` and a pointer-based `NtQueryInformationProcess`. Reuse those and adjust the calls below to their exact signatures.

### Constants and declarations

```csharp
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;   // DataContract for the journal record
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static class MemNative
{
    // PROCESS_QUERY_LIMITED_INFORMATION (0x1000) and PROCESS_SET_QUOTA (0x0100) already exist in Native.cs.
    public const uint PROCESS_SET_INFORMATION = 0x0200;

    // Memory priority, Windows 8+. PROCESS_INFORMATION_CLASS.ProcessMemoryPriority = 0. Value is one ULONG.
    public const int ProcessMemoryPriority = 0;
    public const uint MEMORY_PRIORITY_VERY_LOW = 1, MEMORY_PRIORITY_LOW = 2, MEMORY_PRIORITY_MEDIUM = 3,
                      MEMORY_PRIORITY_BELOW_NORMAL = 4, MEMORY_PRIORITY_NORMAL = 5;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessInformation(IntPtr process, int infoClass, ref uint info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessInformation(IntPtr process, int infoClass, out uint info, uint size);

    // IO priority. PROCESSINFOCLASS.ProcessIoPriority = 33. Value is an IO_PRIORITY_HINT ULONG.
    // ProcessPagePriority = 39 reads the same thing as ProcessMemoryPriority (measured).
    public const int ProcessIoPriority = 33;
    public const int IoPriorityVeryLow = 0, IoPriorityLow = 1, IoPriorityNormal = 2;

    [DllImport("ntdll.dll")]
    public static extern int NtSetInformationProcess(IntPtr process, int infoClass, ref int info, int length);

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(IntPtr process, int infoClass, out int info, int length, out int returnLength);

    // Memory lists. SystemMemoryListInformation = 80. Query needs nothing; set needs SeProfileSingleProcessPrivilege.
    public const int SystemMemoryListInformation = 80;
    public const int MemoryPurgeStandbyList = 4, MemoryPurgeLowPriorityStandbyList = 5;
    public const int STATUS_PRIVILEGE_NOT_HELD = unchecked((int)0xC0000061);

    [DllImport("ntdll.dll")]
    public static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    // Privileges, through the documented route.
    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TOKEN_PRIVILEGES1 { public uint PrivilegeCount; public LUID Luid; public uint Attributes; }  // 16 bytes

    public const uint TOKEN_QUERY = 0x0008, TOKEN_ADJUST_PRIVILEGES = 0x0020, SE_PRIVILEGE_ENABLED = 0x0002;
    public const int ERROR_NOT_ALL_ASSIGNED = 1300;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
    public static extern bool LookupPrivilegeValue(string systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES1 newState,
        uint bufferLength, IntPtr previousState, IntPtr returnLength);
}
```

### Enabling a privilege

```csharp
// "SeIncreaseBasePriorityPrivilege" before any IO priority change (set and restore).
// "SeProfileSingleProcessPrivilege" only if the optional purge is on.
// Administrators hold both, disabled by default. Never enable SeDebugPrivilege.
static bool EnablePrivilege(string name)
{
    IntPtr token;
    if (!Native.OpenProcessToken(Native.GetCurrentProcess(), MemNative.TOKEN_ADJUST_PRIVILEGES | MemNative.TOKEN_QUERY, out token))
        return false;
    try
    {
        var tp = new MemNative.TOKEN_PRIVILEGES1 { PrivilegeCount = 1, Attributes = MemNative.SE_PRIVILEGE_ENABLED };
        if (!MemNative.LookupPrivilegeValue(null, name, out tp.Luid)) return false;
        if (!MemNative.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
        // AdjustTokenPrivileges returns true even when the token lacks the privilege.
        return Marshal.GetLastWin32Error() != MemNative.ERROR_NOT_ALL_ASSIGNED;
    }
    finally { Native.CloseHandle(token); }
}
```

### Background profile: lower and restore memory and IO priority

```csharp
[DataContract]   // System.Runtime.Serialization, like the existing Snapshot
internal sealed class PriorityRecord
{
    [DataMember] public uint Pid;
    [DataMember] public long Created;          // FILETIME from GetProcessTimes, guards against PID reuse
    [DataMember] public string Name;
    [DataMember] public int OldMem = -1, NewMem = -1;   // -1 = not changed
    [DataMember] public int OldIo = -1, NewIo = -1;
}

// Survivors:            Lower(pid, name, MEMORY_PRIORITY_LOW,      IoPriorityLow,     journal)
// Kept to use in play:  Lower(pid, name, MEMORY_PRIORITY_LOW,      -1,                journal)
// Refused to close:     Lower(pid, name, MEMORY_PRIORITY_VERY_LOW, IoPriorityVeryLow, journal)
// journal() must persist the record to active.json before it returns. The change happens after it.
// Call EnablePrivilege("SeIncreaseBasePriorityPrivilege") once before the first call.
static void Lower(uint pid, string name, uint memTarget, int ioTarget, Action<PriorityRecord> journal)
{
    // QUERY_LIMITED is enough for GetProcessInformation, ProcessIoPriority queries and GetProcessTimes (measured).
    IntPtr h = Native.OpenProcess(MemNative.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
    if (h == IntPtr.Zero) return;   // System integrity, protected, another user, or gone: leave it alone
    try
    {
        long created, exit, kernel, user;
        if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user)) return;
        var rec = new PriorityRecord { Pid = pid, Created = created, Name = name };

        uint mem; int io, len;
        if (MemNative.GetProcessInformation(h, MemNative.ProcessMemoryPriority, out mem, 4) && mem > memTarget)
        { rec.OldMem = (int)mem; rec.NewMem = (int)memTarget; }
        if (ioTarget >= 0 && MemNative.NtQueryInformationProcess(h, MemNative.ProcessIoPriority, out io, 4, out len) == 0 && io > ioTarget)
        { rec.OldIo = io; rec.NewIo = ioTarget; }
        if (rec.NewMem < 0 && rec.NewIo < 0) return;   // already at or below the target

        journal(rec);
        if (rec.NewMem >= 0) { uint v = (uint)rec.NewMem; MemNative.SetProcessInformation(h, MemNative.ProcessMemoryPriority, ref v, 4); }
        if (rec.NewIo >= 0) { int v = rec.NewIo; MemNative.NtSetInformationProcess(h, MemNative.ProcessIoPriority, ref v, 4); }
        // A nonzero NTSTATUS such as 0xC0000061 leaves the process unchanged; restoring it later is harmless.
    }
    finally { Native.CloseHandle(h); }
}

static void Restore(PriorityRecord r)
{
    IntPtr h = Native.OpenProcess(MemNative.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, r.Pid);
    if (h == IntPtr.Zero) return;   // exited: the setting died with it
    try
    {
        long created, exit, kernel, user;
        if (!Native.GetProcessTimes(h, out created, out exit, out kernel, out user) || created != r.Created) return;  // PID reused
        uint mem; int io, len;
        // Restore only values that are still the ones Light Feather set; the app may have changed them since.
        if (r.NewMem >= 0 && MemNative.GetProcessInformation(h, MemNative.ProcessMemoryPriority, out mem, 4) && mem == (uint)r.NewMem)
        { uint v = (uint)r.OldMem; MemNative.SetProcessInformation(h, MemNative.ProcessMemoryPriority, ref v, 4); }
        if (r.NewIo >= 0 && MemNative.NtQueryInformationProcess(h, MemNative.ProcessIoPriority, out io, 4, out len) == 0 && io == r.NewIo)
        { int v = r.OldIo; MemNative.NtSetInformationProcess(h, MemNative.ProcessIoPriority, ref v, 4); }
    }
    finally { Native.CloseHandle(h); }
}
```

### Memory lists (no admin)

```csharp
// SYSTEM_MEMORY_LIST_INFORMATION: 22 pointer-sized fields, 176 bytes on x64. Values are page counts.
//   [0] Zero  [1] Free  [2] Modified  [3] ModifiedNoWrite  [4] Bad
//   [5..12] PageCountByPriority[0..7]  [13..20] RepurposedPagesByPriority[0..7] (since boot)  [21] ModifiedPageCountPageFile
// Light Feather is a 64-bit process; do not rely on this layout from a 32-bit process on 64-bit Windows.
internal sealed class MemoryLists
{
    public long ZeroBytes, FreeBytes, ModifiedBytes;
    public long[] StandbyBytes = new long[8];      // by priority
    public long[] RepurposedBytes = new long[8];   // by priority, cumulative since boot
}

static MemoryLists QueryMemoryLists()
{
    int size = IntPtr.Size * 22;
    IntPtr buf = Marshal.AllocHGlobal(size);
    try
    {
        int ret;
        if (MemNative.NtQuerySystemInformation(MemNative.SystemMemoryListInformation, buf, size, out ret) != 0) return null;
        long page = Environment.SystemPageSize;
        Func<int, long> field = i => Marshal.ReadIntPtr(buf, i * IntPtr.Size).ToInt64() * page;
        var m = new MemoryLists { ZeroBytes = field(0), FreeBytes = field(1), ModifiedBytes = field(2) };
        for (int p = 0; p < 8; p++)
        {
            m.StandbyBytes[p] = field(5 + p);
            m.RepurposedBytes[p] = field(13 + p);
        }
        return m;
    }
    finally { Marshal.FreeHGlobal(buf); }
}
// Pressure input: ZeroBytes + FreeBytes + StandbyBytes[0..4] is what the next allocations can take
// without touching normal-priority cache. Session delta of RepurposedBytes[5] is the game-cache churn metric.
```

### Standby purge (optional, gated)

```csharp
// Returns the NTSTATUS: 0 success, 0xC0000061 privilege not held.
static int PurgeStandby(bool priorityZeroOnly)
{
    if (!EnablePrivilege("SeProfileSingleProcessPrivilege")) return MemNative.STATUS_PRIVILEGE_NOT_HELD;
    int cmd = priorityZeroOnly ? MemNative.MemoryPurgeLowPriorityStandbyList : MemNative.MemoryPurgeStandbyList;
    return MemNative.NtSetSystemInformation(MemNative.SystemMemoryListInformation, ref cmd, sizeof(int));
}
```

### PDH: per-process VRAM and memory counters

```csharp
internal static class Pdh
{
    public const uint PDH_FMT_LARGE = 0x00000400;
    public const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern int PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    public static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    public static extern int PdhCloseQuery(IntPtr query);
}

// Raw value per instance name. Paths:
//   @"\GPU Process Memory(*)\Dedicated Usage", @"\GPU Process Memory(*)\Shared Usage", @"\GPU Adapter Memory(*)\Dedicated Usage"
// PDH_FMT_COUNTERVALUE_ITEM_W = { LPWSTR szName; PDH_FMT_COUNTERVALUE FmtValue; }. FmtValue is 8-byte aligned,
// so on x86 and x64: CStatus at +8, value at +16, stride 24 bytes.
static Dictionary<string, long> ReadCounterArray(string counterPath)
{
    var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    IntPtr query, counter;
    if (Pdh.PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) return result;
    try
    {
        if (Pdh.PdhAddEnglishCounterW(query, counterPath, IntPtr.Zero, out counter) != 0) return result;  // missing before 1709
        if (Pdh.PdhCollectQueryData(query) != 0) return result;   // raw byte counts: one sample is enough
        uint size = 0, count;
        if (Pdh.PdhGetFormattedCounterArrayW(counter, Pdh.PDH_FMT_LARGE, ref size, out count, IntPtr.Zero) != Pdh.PDH_MORE_DATA) return result;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);   // instance names live after the items: keep the whole buffer
        try
        {
            if (Pdh.PdhGetFormattedCounterArrayW(counter, Pdh.PDH_FMT_LARGE, ref size, out count, buffer) != 0) return result;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * 24;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                uint status = (uint)Marshal.ReadInt32(item, 8);
                if (name == null || status > 1) continue;   // PDH_CSTATUS_VALID_DATA 0, PDH_CSTATUS_NEW_DATA 1
                long sum;
                result.TryGetValue(name, out sum);
                result[name] = sum + Marshal.ReadInt64(item, 16);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    finally { Pdh.PdhCloseQuery(query); }
    return result;
}

// "pid_1234_luid_0x00000000_0x000179ae_phys_0" -> pid 1234, luid "luid_0x00000000_0x000179ae"
static bool ParseGpuInstance(string name, out int pid, out string luid)
{
    pid = 0; luid = null;
    if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return false;
    int a = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
    int b = name.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
    if (a < 5 || b < a || !int.TryParse(name.Substring(4, a - 4), out pid)) return false;
    luid = name.Substring(a + 1, b - a - 1);
    return true;
}

// Per-process dedicated VRAM on one adapter: sum ReadCounterArray(@"\GPU Process Memory(*)\Dedicated Usage")
// over instances whose luid matches the discrete GPU from Adapters(), compared with OrdinalIgnoreCase.
// Skip dwm.exe and csrss.exe when ranking hogs.
// Single-instance memory counters (\Memory\Pages Input/sec and friends) use PdhGetFormattedCounterValue;
// rate counters need two PdhCollectQueryData calls with a delay between them.
```

### DXGI: adapter LUID, name and VRAM size

```csharp
// Vtable order matters. Unused slots are placeholders and are never called. Verified on the dev machine (x64).
[ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIFactory1
{
    void Unused0(); void Unused1(); void Unused2(); void Unused3();                   // IDXGIObject: SetPrivateData, SetPrivateDataInterface, GetPrivateData, GetParent
    void Unused4(); void Unused5(); void Unused6(); void Unused7(); void Unused8();   // IDXGIFactory: EnumAdapters, MakeWindowAssociation, GetWindowAssociation, CreateSwapChain, CreateSoftwareAdapter
    [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    [PreserveSig] int IsCurrent();
}

[ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIAdapter1
{
    void Unused0(); void Unused1(); void Unused2(); void Unused3();   // IDXGIObject
    void Unused4(); void Unused5(); void Unused6();                   // IDXGIAdapter: EnumOutputs, GetDesc, CheckInterfaceSupport
    [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
}

// 312 bytes on x64: DedicatedVideoMemory at 272, LUID at 296 (284 on x86).
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct DXGI_ADAPTER_DESC1
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    public uint VendorId, DeviceId, SubSysId, Revision;
    public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
    public uint LuidLowPart; public int LuidHighPart;
    public uint Flags;   // DXGI_ADAPTER_FLAG_SOFTWARE = 2 (Microsoft Basic Render Driver)
}

[DllImport("dxgi.dll")]
static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

internal sealed class GpuAdapter { public string Name, PdhLuid; public long DedicatedBytes; public bool Software; }

// Run once per boot and cache the result.
static List<GpuAdapter> Adapters()
{
    var list = new List<GpuAdapter>();
    Guid iid = typeof(IDXGIFactory1).GUID;
    IDXGIFactory1 factory;
    if (CreateDXGIFactory1(ref iid, out factory) != 0) return list;
    try
    {
        for (uint i = 0; ; i++)
        {
            IDXGIAdapter1 adapter;
            if (factory.EnumAdapters1(i, out adapter) != 0) break;   // DXGI_ERROR_NOT_FOUND 0x887A0002 ends the list
            try
            {
                DXGI_ADAPTER_DESC1 d;
                if (adapter.GetDesc1(out d) != 0) continue;
                list.Add(new GpuAdapter
                {
                    Name = d.Description,
                    DedicatedBytes = (long)d.DedicatedVideoMemory.ToUInt64(),
                    Software = (d.Flags & 2) != 0,
                    PdhLuid = string.Format("luid_0x{0:x8}_0x{1:x8}", d.LuidHighPart, d.LuidLowPart),   // compare with PDH names using OrdinalIgnoreCase
                });
            }
            finally { Marshal.ReleaseComObject(adapter); }
        }
    }
    finally { Marshal.ReleaseComObject(factory); }
    return list;
}
```

### Total VRAM from the registry (fallback)

```csharp
static long TotalVramBytes()
{
    long best = 0;
    using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
    {
        if (cls == null) return 0;
        foreach (string sub in cls.GetSubKeyNames())
        {
            if (sub.Length != 4) continue;   // 0000, 0001 ...; skips "Properties" and "Configuration"
            try
            {
                using (var key = cls.OpenSubKey(sub))
                {
                    object v = key == null ? null : key.GetValue("HardwareInformation.qwMemorySize");   // REG_QWORD
                    if (v is long) best = Math.Max(best, (long)v);
                }
            }
            catch { }   // some subkeys deny read access
        }
    }
    return best;
}
```

### RAM layout from SMBIOS (no admin)

```csharp
[DllImport("kernel32.dll", SetLastError = true)]
static extern uint GetSystemFirmwareTable(uint provider, uint tableId, IntPtr buffer, uint size);

internal sealed class MemoryModule { public string Locator, Part; public int SizeMB, RatedMTs, ConfiguredMTs, Type; }

// SMBIOS type 17 (Memory Device). Offsets verified on the dev machine (SMBIOS 3.3).
static List<MemoryModule> MemoryModules()
{
    var list = new List<MemoryModule>();
    const uint RSMB = 0x52534D42;   // 'RSMB'
    uint n = GetSystemFirmwareTable(RSMB, 0, IntPtr.Zero, 0);
    if (n == 0) return list;
    IntPtr buf = Marshal.AllocHGlobal((int)n);
    try
    {
        uint got = GetSystemFirmwareTable(RSMB, 0, buf, n);
        if (got == 0 || got > n) return list;
        var d = new byte[got];
        Marshal.Copy(buf, d, 0, (int)got);
        int end = Math.Min(d.Length, 8 + BitConverter.ToInt32(d, 4));   // RawSMBIOSData: 8-byte header, then the table
        for (int p = 8; p + 4 <= end; )
        {
            int type = d[p], len = d[p + 1];
            if (len < 4) break;
            int k = p + len;                                               // strings follow the formatted area
            while (k + 1 < end && !(d[k] == 0 && d[k + 1] == 0)) k++;     // and end with a double null
            if (type == 17 && len >= 0x13)
            {
                var strs = SmbiosStrings(d, p + len, k);
                int raw = BitConverter.ToUInt16(d, p + 0x0C);
                if (raw != 0 && raw != 0xFFFF)                             // 0 = empty slot, FFFF = unknown
                {
                    int sizeMB = raw == 0x7FFF && len >= 0x20 ? BitConverter.ToInt32(d, p + 0x1C) & 0x7FFFFFFF   // Extended Size
                               : (raw & 0x8000) != 0 ? (raw & 0x7FFF) / 1024                                          // KB units
                               : raw;
                    list.Add(new MemoryModule
                    {
                        SizeMB = sizeMB,
                        Locator = SmbiosString(strs, d[p + 0x10]),
                        Type = d[p + 0x12],                                                    // 0x1A DDR4, 0x22 DDR5, 0x1E LPDDR4, 0x23 LPDDR5
                        RatedMTs = len >= 0x17 ? BitConverter.ToUInt16(d, p + 0x15) : 0,        // Speed
                        ConfiguredMTs = len >= 0x22 ? BitConverter.ToUInt16(d, p + 0x20) : 0,   // Configured Memory Speed
                        Part = len > 0x1A ? SmbiosString(strs, d[p + 0x1A]) : "",
                    });
                }
            }
            if (type == 127) break;   // end-of-table
            p = k + 2;
        }
    }
    finally { Marshal.FreeHGlobal(buf); }
    return list;
}

static List<string> SmbiosStrings(byte[] d, int start, int end)
{
    var list = new List<string>();
    for (int s = start; s <= end; )
    {
        int z = s;
        while (z < d.Length && d[z] != 0) z++;
        if (z > s) list.Add(Encoding.ASCII.GetString(d, s, z - s).Trim());
        s = z + 1;
    }
    return list;
}

static string SmbiosString(List<string> strs, int index) { return index >= 1 && index <= strs.Count ? strs[index - 1] : ""; }

// Diagnostics:
//   single channel  = exactly one module, and Type is not LPDDR (0x1E, 0x23)
//   mixed sizes     = two or more modules with different SizeMB
//   below rated     = ConfiguredMTs > 0 && ConfiguredMTs < RatedMTs
// Dev machine: two modules, 8192 MB each, Type 0x1A, 3200/3200. No warning.
```

### BypassIO state (no admin)

```csharp
internal static class BypassIo
{
    const uint FSCTL_MANAGE_BYPASS_IO = 0x00090448;   // CTL_CODE(FILE_DEVICE_FILE_SYSTEM 9, 274, METHOD_BUFFERED, FILE_ANY_ACCESS)
    const int FS_BPIO_OP_QUERY = 3, FS_BPIO_OP_GET_INFO = 8;
    // FS_BPIO_OUTFLAGS (winioctl.h, SDK 10.0.26100): real bit values, not the sequential numbers on the docs page.
    public const int VOLUME_STACK_BYPASS_PAUSED = 0x1, STREAM_BYPASS_PAUSED = 0x2,
                     FILTER_ATTACH_BLOCKED = 0x4, COMPATIBLE_STORAGE_DRIVER = 0x8;
    const uint FILE_READ_ATTRIBUTES = 0x80, FILE_SHARE_ALL = 7, OPEN_EXISTING = 3;
    const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_NO_BUFFERING = 0x20000000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    // FS_BPIO_INPUT is 24 bytes: Operation at 0, InFlags at 4, two reserved ULONGLONGs.
    // FS_BPIO_OUTPUT is 352 bytes: Operation at 0, OutFlags at 4, reserved to 24, then the union at 24.
    static byte[] Call(SafeFileHandle h, int op)
    {
        var input = new byte[24];
        BitConverter.GetBytes(op).CopyTo(input, 0);
        var output = new byte[352];
        int returned;
        return DeviceIoControl(h, FSCTL_MANAGE_BYPASS_IO, input, input.Length, output, output.Length, out returned, IntPtr.Zero) ? output : null;
    }

    // The length fields may count characters or bytes; read the fixed-size field and cut at the first null.
    static string WStr(byte[] o, int offset, int maxChars)
    {
        string s = Encoding.Unicode.GetString(o, offset, maxChars * 2);
        int z = s.IndexOf('\0');
        return z >= 0 ? s.Substring(0, z) : s;
    }

    // root like @"D:\" with the trailing backslash. Returns the storage driver name (e.g. "stornvme.sys") or null.
    public static string VolumeInfo(string root, out int outFlags, out int activeStreams)
    {
        outFlags = 0; activeStreams = 0;
        using (var h = CreateFileW(root, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
        {
            if (h.IsInvalid) return null;
            byte[] o = Call(h, FS_BPIO_OP_GET_INFO);
            if (o == null) return null;
            outFlags = BitConverter.ToInt32(o, 4);
            activeStreams = BitConverter.ToInt32(o, 24);   // FS_BPIO_INFO.ActiveBypassIoCount
            return WStr(o, 30, 32);                        // StorageDriverNameLen (WORD) at 28, StorageDriverName[32] at 30
        }
    }

    // Open non-cached, or NTFS answers 0xC00004D5 (STATUS_NOT_SUPPORTED_WITH_CACHED_HANDLE).
    // Returns FS_BPIO_RESULTS.OpStatus: 0 = BypassIO possible; otherwise failingDriver and reason say why. -1 = call failed.
    public static int FileQuery(string path, out string failingDriver, out string reason)
    {
        failingDriver = reason = null;
        using (var h = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
        {
            if (h.IsInvalid) return -1;
            byte[] o = Call(h, FS_BPIO_OP_QUERY);
            if (o == null) return -1;
            failingDriver = WStr(o, 30, 32);   // FailingDriverNameLen (WORD) at 28, FailingDriverName[32] at 30
            reason = WStr(o, 96, 128);         // FailureReasonLen (WORD) at 94, FailureReason[128] at 96
            return BitConverter.ToInt32(o, 24);
        }
    }
}
```

### Game drive type (no admin)

```csharp
// A volume handle with zero access is enough for IOCTL_STORAGE_QUERY_PROPERTY (FILE_ANY_ACCESS).
//   CreateFileW(@"\\.\D:", 0, FILE_SHARE_READ | FILE_SHARE_WRITE (3), IntPtr.Zero, OPEN_EXISTING (3), 0, IntPtr.Zero)
//   DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400, ref query, sizeof(query), out desc, sizeof(desc), out returned, IntPtr.Zero)
[StructLayout(LayoutKind.Sequential)]
struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public int AdditionalParameters; }
// PropertyId: StorageDeviceProperty = 0, StorageDeviceSeekPenaltyProperty = 7. QueryType: PropertyStandardQuery = 0.

[StructLayout(LayoutKind.Sequential)]
struct DEVICE_SEEK_PENALTY_DESCRIPTOR { public uint Version; public uint Size; [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty; }
// IncursSeekPenalty = true means a rotating disk.
// STORAGE_DEVICE_DESCRIPTOR (PropertyId 0): BusType (STORAGE_BUS_TYPE) at byte offset 28.
//   BusTypeUsb = 7, BusTypeRAID = 8, BusTypeSata = 11, BusTypeSpaces = 16, BusTypeNvme = 17.
```

### Never-touch list for priority changes and trimming

dwm.exe, csrss.exe, audiodg.exe, lsass.exe, winlogon.exe, wininit.exe, services.exe, smss.exe, fontdrvhost.exe, ctfmon.exe, MsMpEng.exe and the other Defender processes, every process in session 0, every process under C:\Windows (which covers the shell: explorer, StartMenuExperienceHost, SearchHost, TextInputHost, ShellExperienceHost, sihost, RuntimeBroker), the game and its child processes, and every process in the game's needed set (launcher, anti-cheat, overlay, voice chat, GPU, audio, peripheral and capture software). Protected and System-integrity processes refuse the handle anyway. Treat a failed `OpenProcess` as "leave it alone", never as an error.

## Anti-cheat notes

- None of the recommended steps open the game or its anti-cheat with write access. Priorities apply only to processes outside the needed set. VRAM comes from PDH and DXGI enumeration, memory lists from a system query, RAM layout from SMBIOS, and BypassIO and drive type from file and volume handles. None of those touch the game process. Memory counters for the per-game profile use `PROCESS_QUERY_LIMITED_INFORMATION`, the same access Task Manager uses and the same access Light Feather's scanner already requests.
- The rejected game-side tweaks (IO High, hard working-set minimum) both need `PROCESS_SET_INFORMATION` or `PROCESS_SET_QUOTA` on the game. Kernel anti-cheats (EasyAntiCheat, BattlEye, Vanguard) filter handle access to protected games through ObRegisterCallbacks and may strip or log such requests.
- Do not enable SeDebugPrivilege and do not ship a kernel driver for MSR access or anything similar. Anti-cheats block known vulnerable drivers.

## Not verified in this pass

The web search budget ran out partway through this pass. I did not work around the limit. These items rest on reasoning or partial sources and should be checked before they drive code:
- What happens to an existing compression store when SysMain is stopped at runtime.
- Whether pages already resident change priority when a process's memory priority changes, or only pages added later.
- The exact memory and IO priorities that `PROCESS_MODE_BACKGROUND_BEGIN` applies.
- Whether the `SeIncreaseBasePriorityPrivilege` check on `ProcessIoPriority` covers every value or only raising above Normal.
- Whether Microsoft ever shipped a fix for the 2022 Defender performance-counter bug on Intel 8th to 11th gen.
- Handle access from an elevated process without SeDebugPrivilege. The test ran at medium integrity only.
- Whether the in-box classpnp.sys uses the same idle constants as the public sample (12 ms, 1 in flight, 500 ms).
- Whether the length fields in `FS_BPIO_INFO` and `FS_BPIO_RESULTS` count characters or bytes. The code avoids depending on it.
- Whether `\Memory\Long-Term Average Standby Cache Lifetime (s)` is capped. It read exactly 14,400 s (4 h) here.

## Sources

Working sets, trimming, RAM optimizers
- https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-emptyworkingset
- https://bitsum.com/?p=2933 (SmartTrim defaults, "Free RAM is not the goal")
- https://www.tweakhound.com/BadTweaks_pdfback/The%20Memory-Optimization%20Hoax%20_%20IT%20Pro.pdf (Russinovich, 2003)
- https://www.itprotoday.com/cloud-computing/memory-optimization-hoax
- https://www.howtogeek.com/171424/why-memory-optimizers-and-ram-boosters-are-worse-than-useless
- https://learn.microsoft.com/windows/win32/api/memoryapi/nf-memoryapi-setprocessworkingsetsizeex

Integrity levels and access rights
- https://learn.microsoft.com/en-us/windows/win32/secauthz/mandatory-integrity-control
- https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights

Memory priority, standby priorities, background mode
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
- https://learn.microsoft.com/en-us/windows/desktop/api/processthreadsapi/nf-processthreadsapi-getprocessinformation
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ns-processthreadsapi-memory_priority_information
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ne-processthreadsapi-process_information_class
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass (background mode, CPU priority alone is not enough)
- https://learn.microsoft.com/en-us/windows/win32/taskschd/tasksettings-priority (task priority 7 maps to BELOW_NORMAL)
- https://techcommunity.microsoft.com/blog/askperf/ws2008-memory-management-dynamic-kernel-addressing-memory-priorities-and-io-hand/372729
- https://empyreal96.github.io/nt-info-depot/Windows-Internals-PDFs/Windows%20System%20Internals%207e%20Part%201.pdf (Windows Internals 7th ed., part 1)
- https://github.com/winsiderss/phnt (ntpsapi.h: ProcessIoPriority 33, ProcessPagePriority 39; ntexapi.h: SYSTEM_MEMORY_LIST_INFORMATION)

Memory lists, purge, ISLC, pressure signals
- https://geoffchappell.com/studies/windows/km/ntoskrnl/api/ex/sysinfo/set.htm
- https://www.geoffchappell.com/studies/windows/km/ntoskrnl/api/ex/sysinfo/query.htm
- https://ntdoc.m417z.com/system_information_class
- https://ntdoc.m417z.com/system_memory_list_command
- https://learn.microsoft.com/en-us/windows/win32/sysinfo/ntsetsysteminformation
- https://processhacker.sourceforge.io/doc/memlists_8c_source.html
- https://learn.microsoft.com/en-us/sysinternals/downloads/rammap
- https://learn.microsoft.com/en-us/windows-server/administration/performance-tuning/subsystem/cache-memory-management/troubleshoot (standby cache lifetime under 1,800 s)
- https://www.wagnardsoft.com/forums/viewtopic.php?p=3515
- https://www.wagnardsoft.com/forums/viewtopic.php?p=3421
- https://www.softpedia.com/progChangelog/Intelligent-standby-list-cleaner-Changelog-259850.html
- https://www.majorgeeks.com/files/details/intelligent_standby_list_cleaner.html
- https://www.ghacks.net/2018/10/29/remove-stutter-in-windows-10-games-with-intelligent-standby-list-cleaner/
- https://www.makeuseof.com/islc-fixed-my-game-crashes
- https://www.addictivetips.com/windows-tips/empty-standby-memory-fix-game-stuttering-windows-10
- https://superuser.com/questions/1369696/why-did-clearing-my-windows-10-memory-cache-make-my-game-run-better
- https://www.tenforums.com/performance-maintenance/103778-superfetch-standby-memory-not-working-properly-2.html
- https://forums.ea.com/discussions/battlefield-v-en/game-randomly-freezes-for-up-to-a-second/6638911/replies/6638934
- https://us.forums.blizzard.com/en/overwatch/t/intermittent-freezing-for-a-second-regularly/356780/5
- https://community.bitsum.com/forum/index.php?topic=10202.0
- https://techcommunity.microsoft.com/discussions/windowsinsiderprogram/is-gaming-stutter-on-windows-11-25h2-a-common-issue-or-an-individual-case/4491730
- https://randomascii.wordpress.com/2020/10/04/windows-timer-resolution-the-great-rule-change/
- https://www.codeproject.com/Tips/858673/Empty-Standby-List-in-Windows
- https://github.com/fafalone/MemListMgr

Memory combining
- https://learn.microsoft.com/en-us/archive/blogs/clinth/memory-combining-in-windows-8-and-windows-server-2012
- https://forums.guru3d.com/threads/a-bit-detailed-info-about-memory-combining-in-win10.419262 (quotes Windows Internals 7th ed.)
- https://kaimi.io/en/2020/07/reading-another-process-memory-via-windows-10-page-combining-en
- https://ntdoc.m417z.com/memory_combine_information_ex
- https://docs.rs/ntapi/latest/ntapi/ntexapi/constant.SystemCombinePhysicalMemoryInformation.html
- https://github.com/zodiacon/WindowsInternals/blob/master/MemCombine/MemCombine.cpp
- https://noverse.dev/docs/win-config/system/page-combining

IO priority
- https://ntdoc.m417z.com/processinfoclass
- https://ntdoc.m417z.com/io_priority_hint
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/ne-wdm-_io_priority_hint
- https://atakua.org/p/books/M.%20Russinovich%20,%20D.%20Solomon%20,%20A.%20Ionescu%20%20-%20Windows%20Internals,%206th%20ed.,%20vol.%202.pdf (Windows Internals 6th ed., vol. 2, ch. 8)
- https://github.com/microsoft/Windows-driver-samples/tree/main/storage/class/classpnp/src (classp.h: ClasspIsIdleRequestSupported, CLASS_IDLE_INTERVAL, CLASS_STARVATION_INTERVAL; clntirp.c: ClasspInitializeIdleTimer)
- https://github.com/microsoft/Windows-driver-samples/tree/main/storage/miniports/storahci/src (common.c: hybrid cache priority only)
- https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_io_priority_hint_info
- https://bitsum.com/apps/process-lasso/docs/rules/priorities/ (Process Lasso's memory and IO priority rules)
- https://scottdorman.blog/2006/06/17/windows-vista-kernel-changes-io-io-its-off-to-work-i-go
- https://clightning.medium.com/i-o-prioritization-in-windows-os-6a0637874a52

SysMain and memory compression
- https://www.windowslatest.com/2026/10/26/everyone-says-disabling-sysmain-speeds-up-windows-11-so-i-benchmarked-it-on-two-pcs-k4l9/
- https://forums.guru3d.com/threads/a-bit-detailed-info-about-memory-compression-in-win10.419260 (quotes Windows Internals 7th ed. on the Store Manager)
- https://noverse.dev/docs/win-config/system/memory-compression
- https://www.tweaktown.com/guides/11644/i-turned-off-memory-compression-on-my-pc-and-the-numbers-told-a-different-story/index.html
- https://learn.microsoft.com/en-us/powershell/module/mmagent/enable-mmagent
- https://learn.microsoft.com/en-us/powershell/module/mmagent/get-mmagent
- https://www.go-euc.com/performance-value-of-memory-compression
- https://www.elevenforum.com/t/what-service-is-responsible-for-memory-compression.2953
- https://www.outsidethebox.ms/19318
- https://www.howtogeek.com/319933/what-is-memory-compression-in-windows-10

Windows Search
- https://blogs.windows.com/windows-insider/2019/11/15/announcing-windows-10-insider-preview-build-19025
- https://www.thurrott.com/windows/windows-10/222164/windows-search-gets-more-efficient-in-latest-windows-10-20h1-build
- https://devblogs.microsoft.com/windows-search-platform/configuration-and-settings
- https://www.bleepingcomputer.com/news/microsoft/windows-10-build-19025-with-throttled-search-indexer-out-for-insiders
- https://www.windowslatest.com/2020/03/26/windows-10s-search-will-stop-hogging-disk-or-cpu-resources
- https://learn.microsoft.com/en-us/troubleshoot/windows-client/shell-experience/windows-search-performance-issues

Defender
- https://me-en.kaspersky.com/blog/tests-gamers-antiviruses/20833/
- https://forum.linqpad.net/discussion/comment/7934 (cloud-delivered protection delaying first runs)
- http://www.dethguild.com/wp-content/uploads/files/daoc/Fixing_DAoC_Loading_Times.pdf (anecdotal load-time exclusions)
- https://learn.microsoft.com/en-us/defender-endpoint/microsoft-defender-antivirus-exclusions-overview
- https://learn.microsoft.com/en-us/defender-endpoint/common-exclusion-mistakes-microsoft-defender-antivirus
- https://learn.microsoft.com/en-us/defender-endpoint/microsoft-defender-endpoint-antivirus-performance-mode
- https://learn.microsoft.com/en-us/windows/dev-drive/
- https://blogs.windows.com/windowsdeveloper/2023/06/01/dev-drive-performance-security-and-control-for-developers
- https://www.xda-developers.com/windows-11s-dev-drive-isnt-just-for-developers-and-i-moved-my-game-library-onto-one
- https://windowsforum.com/windows-news.4/does-windows-11-dev-drive-boost-gaming-refs-speed-myths-explained.418444
- https://www.techpowerup.com/295877/windows-defender-can-significantly-impact-intel-cpu-performance-we-have-the-fix
- https://www.pcmag.com/news/intel-cpu-performance-takes-a-big-hit-due-to-windows-defender-bug
- https://www.extremetech.com/computing/337620-new-utility-fixes-windows-defender-hogging-cpu-time-on-intel-cpus
- https://www.pcworld.com/article/2438136/how-to-prevent-windows-defender-from-ruining-your-gaming-performance.html

Page file
- https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/how-to-determine-the-appropriate-page-file-size-for-64-bit-versions-of-windows
- https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/introduction-to-the-page-file

NTFS last access
- https://learn.microsoft.com/en-us/openspecs/Windows_protocols/ms-fsa/4e3695bd-7574-4f24-a223-b4679c065b63
- https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/fsutil-behavior
- https://dfir.ru/2018/12/08/the-last-access-updates-are-almost-back

DirectStorage, BypassIO, drives
- https://arstechnica.com/gadgets/2022/03/directstorage-speeds-up-load-times-in-pc-game-demo-but-hardware-matters-most
- https://www.digitalfoundry.net/articles/digitalfoundry-2023-forspoken-pc-tech-review
- https://devblogs.microsoft.com/directx/directstorage-1-1-now-available
- https://developer.nvidia.com/blog/accelerating-load-times-for-directx-games-and-apps-with-gdeflate-for-directstorage/
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/bypassio
- https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/bypassio
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ni-ntifs-fsctl_manage_bypass_io
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-fs_bpio_input
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-fs_bpio_output
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-fs_bpio_results
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ne-ntifs-fs_bpio_outflags (lists sequential values; the SDK header has the real bits)
- https://ntdoc.m417z.com/fsctl_manage_bypass_io
- Windows SDK 10.0.26100, um\winioctl.h (FSCTL_MANAGE_BYPASS_IO, FS_BPIO_* structs and flags, STORAGE_BUS_TYPE) and shared\ntstatus.h (0xC00004D5), read locally
- https://www.pcworld.com/article/2612388/the-truth-about-pc-gaming-on-ssd-vs-hdd-tested.html
- https://www.techspot.com/article/3023-ssd-gaming-comparison-load-times/
- https://www.techspot.com/review/2116-storage-speed-game-loading
- https://www.tomshardware.com/pc-components/gpus/we-tested-the-impact-of-ssd-speed-on-gaming-performance-in-11-titles-we-analyzed-from-sata-to-pcie-5-0-to-see-whether-upgrading-to-a-faster-nvme-ssd-would-have-an-impact

RAM configuration
- https://www.techspot.com/article/3066-single-stick-vs-dual-channel-ram/
- https://www.techspot.com/review/2866-ddr5-ram-stock-vs-xmp-expo/
- https://www.pcgamer.com/hardware/memory/single-channel-dram-is-bad-news-for-pc-gaming-but-depending-on-what-cpu-you-have-its-not-actually-as-awful-as-you-might-think/
- https://www.dell.com/support/kbdoc/en-pa/000216336/xmp-memory-speed-does-not-match-the-specifications-that-was-ordered
- https://supermicro.com/support/faqs/faq.cfm?faq=28430
- https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-getsystemfirmwaretable
- https://www.dmtf.org/standards/smbios (DSP0134, type 17 Memory Device; offsets verified on the dev machine)
- https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-physicalmemory

VRAM
- https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/dxgi-1-4-improvements
- https://learn.microsoft.com/en-us/windows/win32/direct3d12/memory-management-strategies
- https://learn.microsoft.com/en-us/windows/win32/direct3d12/residency
- https://learn.microsoft.com/en-us/windows-hardware/drivers/display/driver-residency-in-wddm-2-0
- https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/
- https://comcomponent.com/en/blog/task-manager-dedicated-shared-gpu-memory
- https://github.com/prometheus-community/windows_exporter/blob/master/docs/collector.gpu.md
- https://stackoverflow.com/questions/73476947/how-to-get-the-dedicated-gpu-memory-number-for-every-running-process-in-window
- https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtquerystatistics
- https://github.com/PKRoma/ProcessHacker/blob/master/plugins/ExtendedTools/gpumon.c
- https://learn.microsoft.com/en-us/windows/win32/api/pdh/nf-pdh-pdhgetformattedcounterarrayw
- https://learn.microsoft.com/en-us/windows/win32/api/pdh/ns-pdh-pdh_fmt_countervalue_item_w
- https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-createdxgifactory1
- https://learn.microsoft.com/en-us/windows/win32/api/dxgi/ns-dxgi-dxgi_adapter_desc1

Wallpaper engines
- https://help.wallpaperengine.io/en/performance/game.html
- https://help.wallpaperengine.io/en/functionality/applicationrules.html

Registry placebo
- https://www.tweaktownforum.com/forum/software-discussion/windows/1655-iopagelocklimit-really-is-gone-in-xp-and-a-few-other-corre
- https://arstechnica.com/civis/threads/iopagelocklimit-reg-tweak.857604
- https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-2000-server/cc976158(v=technet.10)
- https://nyanp.hatenablog.com/entry/20100923/p1
