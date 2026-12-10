# CPU, scheduler and power techniques for Smart Boost

Research notes for the Smart Boost update. Written 2026-12-05.

Scope: what an elevated .NET Framework 4.8 tool can do from outside a game on Windows 10 and 11 to raise average FPS, 1% and 0.1% lows, frame-time consistency and input latency. This covers CPU priority, Windows QoS (EcoQoS), CPU placement, power plans and timers. Memory and disk I/O priority are covered in `memory-storage-io.md`.

Evidence grades:

- **strong**: vendor documentation of the mechanism, plus independent measurements that agree.
- **moderate**: vendor documentation or credible measurements, but limited: one source, synthetic, or only in some situations.
- **weak**: a plausible mechanism, anecdotes, or one small test.
- **placebo**: documented to do nothing, or measured to do nothing.
- **harmful**: documented or measured to make things worse, or a risk far larger than any gain.

**Search note.** The web search budget for this turn ran out before every item could be cross-checked. This report uses what was gathered before that, plus read-only checks on this machine and the FrameBench results already in `notes/smart-boost/bench`. Anything not confirmed is listed under [Open questions](#14-open-questions). A follow-up turn can continue the searching.

---

## Bottom line

1. **The biggest CPU-side wins come from not fighting Windows' own placement logic. Priority tweaks matter less.**
   - **AMD Ryzen with two CCDs** (7900X3D, 7950X3D, 9900X3D, 9950X3D, and according to Gamers Nexus also the 9900X and 9950X). Windows parks the second CCD for games only when three things are true: the Balanced plan is active, Game Mode is on, and the AMD chipset driver is installed. Light Feather's current power step (a copy of Ultimate Performance plus the Best performance overlay) stops that parking, so Smart Boost must skip the plan change on these CPUs.
   - **Intel hybrid CPUs, and any laptop on Balanced.** Windows 11 lowers the QoS of windows that are unfocused, covered or minimised, which means lower clocks and E-cores. Opting the game process out of power throttling ("HighQoS") prevents this at no cost.
2. **Closing background apps, which Light Feather already does, beat every priority treatment in the local benchmark.** Killing the noise recovered 107–185% of the 1% low it cost.
3. **For background processes that stay open, copy Task Manager's Efficiency mode (Idle priority plus EcoQoS).** It is documented and reversible. On its own it recovered 20% of the lost 1% low. Combined with confining those processes to one core through CPU sets, it recovered 82–109%. Idle priority without EcoQoS made the lows worse in one run.
4. **Raise the game to AboveNormal, not High, and never Realtime.** AboveNormal gave the same 1% low gain as High (median 143.8 vs 142.4 fps, up from 109.9 with noise). Both made a normal-priority helper app wake later. That helper stands in for voice chat or an anti-cheat agent.
5. **Laptops: do not force High or Ultimate, a 100% minimum processor state, or EPP 0.** CPU and GPU share one power and heat budget: NVIDIA Dynamic Boost moves up to 15 W from the CPU to the GPU in GPU-bound games. Use Balanced with the Best performance overlay. On desktops, High or Ultimate gains are small and mixed.
6. **Keep Windows Game Mode on.** It holds back Windows Update driver installs and restart prompts. It switches on any Game Mode tuning the OEM provides, and AMD's dual-CCD parking depends on it.
7. **Do not ship these. They are placebo or harmful:**
   - MMCSS SystemProfile tweaks. Microsoft documents the values as clamped or unused.
   - Win32PrioritySeparation. The popular 0x26 is already the default.
   - bcdedit `useplatformclock`, `useplatformtick` and `disabledynamictick`. These are debug-only, need a reboot, and make QPC slower.
   - Disabling processor idle states.
   - Hard affinity on the game.
   - Realtime priority.
   - The `GlobalTimerResolutionRequests` registry value.
   - `PowerThrottlingOff` set system-wide.

---

## Facts read from this machine

Read-only checks on 2026-12-05, using CIM queries, registry reads, `powercfg /list` and `/getactivescheme`, GetSystemCpuSetInformation, GetLogicalProcessorInformationEx, GetProcessInformation and NtQueryTimerResolution. Nothing was changed.

| Item | Value | What it means for Smart Boost |
| --- | --- | --- |
| CPU | Intel Core i7-11800H, 8 cores / 16 threads | Not hybrid: all 16 CPU sets report EfficiencyClass 0. Hybrid and X3D logic cannot be tested on this machine |
| Last-level cache | One 24 MB L3 shared by all 16 logical processors (mask 0xffff) | One cache domain, so there is nothing to steer |
| Form factor | Battery present, chassis type 10 (notebook) | The laptop power policy applies |
| GPU | NVIDIA GeForce RTX 3060 Laptop GPU | RTX 30 laptops can use Dynamic Boost 2.0, depending on the OEM |
| OS | Windows 11 Enterprise, build 26300 | |
| Active plan | "High Performance - Codex Gaming" (`46cef210-…`), a custom copy made by another tool. Only Balanced and this plan exist | The High and Ultimate templates are not instantiated |
| Power mode overlays | AC: none (`00000000-…`). DC: Best performance (`ded574b5-…`) | Overlays are meant for the Balanced plan (see section 8) |
| `PowerThrottlingOff` | 1, under `HKLM\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling` | An earlier tweak turned power throttling off system-wide. Whether this also disables explicit EcoQoS is an open question |
| Win32PrioritySeparation | 0x26 | The client default |
| MMCSS | SystemResponsiveness 0, NetworkThrottlingIndex 0xFFFFFFFF. Tasks\Games: Priority 6, Scheduling Category High, GPU Priority 8, SFIO Priority High, Clock Rate 10000 | Tweaked by an earlier tool. Microsoft's documentation says these values are clamped or unused (section 11) |
| `GlobalTimerResolutionRequests` | Not set | Normal per-process timer behaviour |
| Game Mode | AutoGameModeEnabled 1, AllowAutoGameMode 1 | On |
| QueryPerformanceFrequency | 10,000,000 | QPC is TSC-backed, so `useplatformclock` is not set |
| Timer resolution | Coarsest 15.625 ms, finest 0.5 ms, current 1.0 ms | Some running process holds a 1 ms request |
| Vendor services | `esifsvc` (Intel Dynamic Tuning) running; NVIDIA containers; `XTU3SERVICE` | DTT manages the shared CPU/GPU power budget. Never stop it |
| Priority classes (128 processes) | 108 Normal, 8 Idle, 4 BelowNormal, 4 AboveNormal, 4 High | `ctfmon`, `TextInputHost` and `TabTip` run at High by design. NVIDIA Overlay runs at AboveNormal |
| Explicit QoS seen | Chromium-based processes (an Electron app, `msedgewebview2`): ControlMask 0x4, StateMask 0, meaning "always honour my timer requests". FrameBench noise processes: Idle plus EcoQoS | The control-only timer opt-out is used in shipping software |

---

## Local measurements (FrameBench on this machine)

`bench/` holds FrameBench, Light Feather's development benchmark. It runs a fake CPU-bound game: 7 worker threads plus a main thread, no vsync, no sleeps. It also starts background "noise" processes and applies treatments only to processes it started itself. The `typical` noise preset is 5 processes covering bursty, sustained and chatty-wakeup behaviour. A separate "helper" process also runs. It wakes every 10 ms at Normal priority to stand in for voice chat or an anti-cheat agent, and its lateness shows whether a treatment starves what the game needs. "Recovered" is the share of the 1% low lost to noise that a treatment wins back: 0% is no better than doing nothing, 100% equals the no-noise run.

**Lab 1** (`notes/smart-boost/bench/lab1-typical.txt`): complete run, 3 reps × 8 s, medians.

| Scenario | Avg FPS | 1% low | Recovered |
| --- | --- | --- | --- |
| clean | 199.8 | 127.9 | |
| noise | 177.1 | 106.2 | 0% |
| noise + effmode (Idle + EcoQoS) | 180.5 | 110.5 | 20% |
| noise + idle (Idle priority only) | 169.9 | 83.6 | **-104%** |
| noise + game-high | 182.0 | 140.4 | 157% |
| noise + effmode + game-high | 184.7 | 129.1 | 106% |
| noise + cpuset1 (noise confined to the last core, CPU sets) | 177.0 | 95.0 | **-52%** |
| noise + cpuset2 | 174.4 | 100.2 | **-28%** |
| noise + cpuset1 + effmode | 184.8 | 129.8 | 109% |
| noise + affinity1 (hard affinity, last core) | 186.8 | 127.9 | 100% |
| noise + jobcap (job CPU rate cap) | 187.0 | 110.1 | 18% |
| noise + suspend | 198.0 | 107.3 | 5% |
| noise + kill | 197.9 | 146.3 | 185% |
| noise + game-hiqos (game opted out of throttling) | 183.2 | 119.8 | 62% |

**Lab 2** (`notes/smart-boost/bench/lab2-typical.log`): still running when read at 16:30. These medians come from the 4–5 reps finished by then, at 10 s each.

| Scenario | Avg FPS | 1% low | Recovered | Helper wake p99 | Helper worst |
| --- | --- | --- | --- | --- | --- |
| clean | 204.0 | 156.7 | | 0.58 ms | 5.7 ms |
| noise | 179.7 | 109.9 | 0% | 2.43 ms | 7.4 ms |
| noise + game-above | 184.1 | 143.8 | 72% | 3.72 ms | **22.1 ms** |
| noise + game-high | 180.9 | 142.4 | 69% | 3.78 ms | 10.8 ms |
| noise + effmode + game-high | 183.3 | 139.1 | 62% | 2.99 ms | 11.8 ms |
| noise + cpuset1 + effmode | 193.5 | 148.3 | 82% | 0.78 ms | 7.0 ms |
| noise + cpuset1 + effmode + game-above | 195.2 | 151.1 | 88% | 0.88 ms | 8.9 ms |
| noise + kill | 203.1 | 160.1 | 107% | 0.61 ms | 3.2 ms |

What the runs show, read with caution because there are few reps and wide spreads:

- **Killing beats every treatment**, which supports Light Feather's existing approach.
- **Raising the game's priority recovers most of the lost 1% low.** AboveNormal does as well as High.
- **Raising the game's priority hurts the helper.** Its p99 wake time went from 2.4 ms to 3.7 ms, and one AboveNormal rep reached a 12 ms p99 and a 22 ms worst case. A voice app at Normal priority could crackle.
- **Confining the noise to one core helps only together with lowering its priority.** On its own it made things worse: the game still schedules threads on that core and now collides with all of the noise there.
- **Efficiency mode plus one-core confinement plus game AboveNormal** was the best treatment that keeps the background running. It recovered 88% of the 1% low, and the helper stayed near its clean latency (0.88 ms p99).
- **Idle priority alone looked harmful in lab 1** (3 reps, one outlier). That has to be reproduced before anyone relies on it either way.

Caveats:

- **The fake game has no window, so Windows treats it as a background process.** A real focused game already gets the foreground quantum stretch (Win32PrioritySeparation 0x26 gives it 3× quanta) and, at Normal class, a priority-class boost. These numbers therefore likely overstate what priority and QoS changes do for a focused game, and understate what they do for an unfocused one.
- **The machine has `PowerThrottlingOff=1`**, which may change how EcoQoS and HighQoS behave here.
- **The CPU is non-hybrid** and the test runs on a laptop with a single CCD.

---

## Verdict table

| # | Technique | Grade | Recommend | Admin | Anti-cheat risk |
| --- | --- | --- | --- | --- | --- |
| 1 | Game opted out of power throttling (HighQoS, honour timers) | moderate | must | no | low |
| 2 | Game priority AboveNormal (High optional) | moderate | should | no | low |
| 3 | Realtime priority for the game | harmful | avoid | yes | low |
| 4 | Efficiency mode (Idle + EcoQoS) for background processes that stay | moderate | should | yes | low |
| 5 | Confine background to 1–2 cores with CPU sets (only with #4) | weak | could | yes | low |
| 6 | IFEO PerfOptions fallback for protected or late-starting games | moderate | should | yes | low |
| 7 | Keep Windows Game Mode on (and Game Bar processes alive) | moderate | must | no | none |
| 8 | AMD dual-CCD: keep Balanced + Game Mode so the second CCD parks | strong | must | no | none |
| 9 | AMD dual-CCD fallbacks: amd3dvcache per-app preference, CPU sets on the V-cache CCD | weak | could | yes | low |
| 10 | Intel hybrid: leave Thread Director, APO and DTT alone | moderate | should | no | none |
| 11 | Hard affinity (SetProcessAffinityMask) | weak | avoid | no | medium |
| 12 | Desktop: High/Ultimate copy for the session | weak | could | yes | none |
| 13 | Laptop: Balanced + Best performance overlay, no forced 100% minimum | weak | should | yes | none |
| 14 | Idle states off, parking off on X3D/hybrid, heterogeneous policy overrides | harmful | avoid | yes | none |
| 15 | USB selective suspend and PCIe ASPM off for the session | weak | could | yes | none |
| 16 | Session timer request (0.5–1 ms) | weak | could | no | none |
| 17 | `GlobalTimerResolutionRequests` registry value | weak | avoid | yes | none |
| 18 | bcdedit `useplatformclock`, `useplatformtick`, `disabledynamictick` (detect and warn only) | harmful | avoid | yes | none |
| 19 | MMCSS SystemProfile tweaks | placebo | avoid | yes | none |
| 20 | Win32PrioritySeparation | placebo | avoid | yes | none |

---

## 1. Process QoS: EcoQoS and HighQoS

### API

```csharp
[StructLayout(LayoutKind.Sequential)]
struct PROCESS_POWER_THROTTLING_STATE { public uint Version; public uint ControlMask; public uint StateMask; } // 12 bytes

const int  ProcessPowerThrottling = 4;          // PROCESS_INFORMATION_CLASS
const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;   // valid flags = 0x5

[DllImport("kernel32.dll", SetLastError = true)]
static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, uint size);
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, uint size);
```

- PROCESS_INFORMATION_CLASS values: ProcessMemoryPriority 0, ProcessMemoryExhaustionInfo 1, ProcessAppMemoryInfo 2, ProcessInPrivateInfo 3, **ProcessPowerThrottling 4**, …, ProcessLeapSecondInfo 8, ProcessMachineTypeInfo 9 (MS Learn enum, mingw-w64 header).
- Setting the state needs `PROCESS_SET_INFORMATION` (0x0200). On this machine, reading it with GetProcessInformation needed only `PROCESS_QUERY_LIMITED_INFORMATION` (0x1000): 128 of 128 processes answered. That was Windows 11 26300; Windows 10 is not verified.

| State | ControlMask | StateMask | Meaning |
| --- | --- | --- | --- |
| EcoQoS | 0x1 | 0x1 | Always the most efficient frequency, and efficient cores on hybrid CPUs. Before Windows 11 this was called LowQoS |
| HighQoS | 0x1 | 0x0 | Never throttle execution speed, even when the window is unfocused, covered or minimised |
| System managed | 0x0 | 0x0 | Default: Windows decides from visibility, focus and audio |
| Honour timer requests | 0x4 | 0x0 | Windows 11 keeps this process's timer resolution request even when its window is covered or minimised |
| Game setting | 0x5 | 0x0 | HighQoS plus honour timers. FrameBench `game-hiqos` uses exactly this |

Microsoft's QoS levels (MS Learn "Quality of Service"):

- **High**: the window is focused, the process is playing audio, or the process was tagged HighQoS explicitly. Full performance.
- **Medium**: visible but not focused. The current page also says a foreground app can drop to Medium on battery after the user has been inactive. `DisableUserPresenceQos` (REG_DWORD under `HKLM\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling`) turns that off. It is not documented whether controller input counts as user presence.
- **Low**: neither visible nor audible. On battery this means the most efficient frequency and efficient cores.
- **Utility**: background services (Windows 11 22H2).
- **Eco**: always the most efficient frequency and efficient cores.
- **Media** and **Deadline**: for media and real-time-ish work.
- Heuristic: a lower thread priority implies a lower QoS.

What Task Manager's Efficiency mode does (Microsoft performance blog): it sets the process's base priority to Low (`IDLE_PRIORITY_CLASS`) **and** turns on EcoQoS. Microsoft measured a 14% to 76% improvement in UI responsiveness on a CPU-contended system. Task Manager greys the option out for core Windows processes, and the setting does not survive a reboot. Edge and Chrome apply it to their own background tabs.

### Technique 1: opt the game out (HighQoS)

- **Effect.** The game stays at High QoS, with full clocks and P-cores, while it is unfocused: alt-tabbed, focus on a second screen or overlay, minimised during a load, or caught by the user-presence rule on battery. In local lab 1 it recovered 62% of the lost 1% low, but the fake game had no window. A focused game that is already High QoS gains nothing, so the setting is insurance with no downside.
- **Hybrid evidence.** XMG and Agner Fog reported that on Windows 11 with the Balanced plan, apps that are minimised or out of focus are moved to E-cores. The workarounds they found were running elevated or using "Best performance". Intel's game developer guide tells developers they may disable power throttling for performance-critical work.
- **Timer opt-out.** Adding 0x4 to the control mask keeps the game's own `timeBeginPeriod` request in force when it is covered or minimised (Windows 11 rule, section 10).
- **Thread-level QoS.** `SetThreadInformation(hThread, ThreadPowerThrottling = 3, ref THREAD_POWER_THROTTLING_STATE{Version 1, ControlMask 0x1, StateMask …}, 12)` exists. THREAD_INFORMATION_CLASS values: ThreadMemoryPriority 0, ThreadAbsoluteCpuPriority 1, ThreadDynamicCodePolicy 2, ThreadPowerThrottling 3. From outside the game it would need `THREAD_SET_INFORMATION` on every thread, and threads come and go, so the process level is the right granularity for Light Feather.
- **Avoid PowerThrottlingOff=1 system-wide.** It removes throttling from background processes too, which is the opposite of what we want, and costs battery. Per-process HighQoS on the game gets the benefit without that.
- **Undo.** Write back the journaled masks. Usually that is 0/0 (system managed). Nothing persists after the game exits.

---

## 2. Priority classes

| Class | Constant | Base priority of a normal thread |
| --- | --- | --- |
| Idle ("Low" in Task Manager) | `IDLE_PRIORITY_CLASS` 0x40 | 4 |
| BelowNormal | `BELOW_NORMAL_PRIORITY_CLASS` 0x4000 | 6 |
| Normal | `NORMAL_PRIORITY_CLASS` 0x20 | 8 |
| AboveNormal | `ABOVE_NORMAL_PRIORITY_CLASS` 0x8000 | 10 |
| High | `HIGH_PRIORITY_CLASS` 0x80 | 13 |
| Realtime | `REALTIME_PRIORITY_CLASS` 0x100 | 24 |

```csharp
[DllImport("kernel32.dll", SetLastError = true)] static extern bool SetPriorityClass(IntPtr hProcess, uint priorityClass);
[DllImport("kernel32.dll", SetLastError = true)] static extern uint GetPriorityClass(IntPtr hProcess);   // 0 = failure
```

- **Access.** Setting needs `PROCESS_SET_INFORMATION`. Reading needs `PROCESS_QUERY_LIMITED_INFORMATION`.
- **Background mode.** `PROCESS_MODE_BACKGROUND_BEGIN` (0x00100000) and `_END` (0x00200000) work only on the calling process, so Light Feather cannot apply them to others.
- **Foreground boost (MS "Priority Boosts").** When a Normal-class process comes to the foreground, Windows raises its priority class to at least that of any background process. Dynamic boosts (input, wait completion, foreground) apply only to threads with base priority 0–15. `SetProcessPriorityBoost` can disable them; leave them on.
- **Microsoft's warnings (SetPriorityClass and Scheduling Priorities).** High-class threads preempt Normal and Idle work, and "a high-priority class application can use nearly all available CPU time". Realtime threads preempt operating system threads too: run for more than a moment and they can stop the disk cache from flushing and make the mouse unresponsive.
- **Realtime needs a privilege.** It requires `SeIncreaseBasePriorityPrivilege`; without it Windows quietly gives High instead. **Light Feather runs elevated and holds that privilege, so a Realtime request would really be granted.** Block it in code.

### Technique 2: AboveNormal for the game

- **Local data.** Under CPU noise, AboveNormal and High recovered about the same share of the lost 1% low (72% and 69%). Both made a Normal-priority helper wake later. AboveNormal carries less starvation risk, so it is the default. Offer High only as an opt-in.
- **Why gains in real games are small.** A focused game already gets the foreground boost, so the gain shows mostly under CPU contention or when the game is not the foreground window. PC Gamer's Discord test is an example: Discord runs 8 processes, one at AboveNormal and two at High, yet frame times were only about 1 ms worse with it open.
- **Protect the helpers.** If the game is raised, keep the apps it needs at Normal or above: voice, overlays, capture and anti-cheat agents. Never lower them. A better route is the lab 2 combination: background Efficiency mode plus confining the background to one core, which protected the helper.
- **Windows input processes run at High.** `ctfmon`, `TextInputHost` and `TabTip` do so by design. Never lower them.
- **Re-check the game every guard tick.** Some games and launchers reset their own priority.

### Technique 3: Realtime (avoid)

It is harmful: it can starve the mouse, keyboard and disk-flush threads. There is no credible evidence of any gain.

---

## 3. Background processes: an Efficiency mode equivalent

### Technique 4: Idle (or BelowNormal) plus EcoQoS

This applies to processes Light Feather keeps running that the game does not need: apps the user ticked, vendor agents, web-helper processes, and services it does not stop.

- **Calls.** `SetPriorityClass(h, IDLE_PRIORITY_CLASS)` and `SetProcessInformation(h, 4, {1, 0x1, 0x1}, 12)`.
- **Idle or BelowNormal.** Use Idle plus EcoQoS for clearly non-essential processes such as updaters, indexers and web helpers. Use BelowNormal plus EcoQoS for apps the user kept on purpose, such as music. **Do not use Idle without EcoQoS**: it was worse than doing nothing in lab 1. That result is unexplained and has to be reproduced.
- **Never touch these:**
  - Anything in `Defaults.NeverTouch` or `Defaults.GamingNames`: launchers, voice, anti-cheat, overlays, capture, controllers and audio routing.
  - Windows input and UI processes: `ctfmon`, `TextInputHost`, `TabTip`, `dwm`, `csrss`, `audiodg`.
  - Any process that is playing audio.
  - Protected processes. OpenProcess fails on them; skip them.
  - Processes in other sessions.
  - Processes already in EcoQoS. Edge and Chrome set it themselves; read the state first.
- **Effect.** It helps only when background processes actually use CPU: browser video, a launcher compiling shaders, an update or a scan. When the background is idle it does nothing.
- **Grade.** Moderate: Microsoft measured UI responsiveness, and the local lab measured a 20% recovery alone and 82–109% with CPU-set confinement. Nobody has measured frame rates in real games.
- **Undo.** Restore the journaled class and masks. Both reset when the process exits.

### Technique 5: confine the background with CPU sets (only together with technique 4)

- **What.** `SetProcessDefaultCpuSets(h, ids, n)` points background processes at the last one or two physical cores.
  - On hybrid Intel, EcoQoS already sends them to E-cores, so this is not needed.
  - On AMD dual-CCD, the frequency CCD is parked during play. According to the CPU set documentation, threads whose CPU sets are all parked move to other processors, so confining the background there gains nothing while parking is active.
- **Local data.** Alone it was harmful (-52% and -28%). With Efficiency mode it recovered 82–109%. With Efficiency mode and the game at AboveNormal it recovered 88% while keeping the helper's latency low. The spread between reps is large (82–159 fps). **Grade: weak. Recommend: could, after more lab runs.**

---

## 4. IFEO PerfOptions: priority applied at process creation

### Technique 6

```
HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<game.exe>\PerfOptions
  CpuPriorityClass  REG_DWORD  1 Idle, 2 Normal, 3 High, 5 BelowNormal, 6 AboveNormal (4 Realtime is reported to be ignored)
  IoPriority        REG_DWORD  0 VeryLow, 1 Low, 2 Normal (High cannot be set)
  PagePriority      REG_DWORD  1 VeryLow … 5 Normal
```

- **How it applies.** Windows reads these values when it creates a matching process. mygreenpaste confirmed this with Process Monitor on Vista: values 1, 3, 5 and 6 worked. Process Lasso builds its persistent "priority by name" on it, and Bitsum says it works on processes protected by anti-cheat and is "not known to cause any alerts".
- **When to use it.** As a fallback when OpenProcess or SetPriorityClass on the game is denied (anti-cheat stripping handle rights), or for a game the launcher has not started yet.
- **Matching.** It matches the file name only: every exe with that name, case-insensitive. Optional `UseFilter` and `FilterFullPath` subkeys narrow it to one path.
- **Persistence hazard.** It survives crashes and reboots. Journal it in `active.json` **before** writing, and delete it on exit. Create or delete only the `PerfOptions` subkey. Remove the `<exe>` key only if Light Feather created it, because other software keeps `Debugger`, `MitigationOptions` and `GlobalFlag` values under the same key.
- **Registry view.** Light Feather is AnyCPU with `Prefer32Bit=false`, so it already writes the 64-bit view. Opening the key with `RegistryView.Registry64` makes that explicit.
- **What it cannot do.** IFEO cannot set affinity, CPU sets or QoS.
- **Leave out WorkingSetLimitInKB.** It is a hard memory limit and dangerous.

---

## 5. Reading the CPU topology (CPU sets and caches)

On this machine both calls returned the expected data when compiled for .NET Framework through `Add-Type`. The scratch probe is `cpusets.ps1`.

```csharp
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetSystemCpuSetInformation(IntPtr info, uint length, out uint returned, IntPtr process, uint flags);
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);  // RelationCache = 2
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool SetProcessDefaultCpuSets(IntPtr hProcess, uint[] cpuSetIds, uint count);           // null, 0 clears
[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetProcessDefaultCpuSets(IntPtr hProcess, uint[] cpuSetIds, uint count, out uint required);
```

`SYSTEM_CPU_SET_INFORMATION` is 32 bytes per entry. Walk the buffer by its `Size` field.

| Offset | Field |
| --- | --- |
| 0 | Size (DWORD) |
| 4 | Type (DWORD, 0 = CpuSetInformation) |
| 8 | Id (DWORD), the value passed to SetProcessDefaultCpuSets |
| 12 | Group (WORD) |
| 14 | LogicalProcessorIndex (BYTE) |
| 15 | CoreIndex (BYTE) |
| 16 | LastLevelCacheIndex (BYTE) |
| 17 | NumaNodeIndex (BYTE) |
| 18 | EfficiencyClass (BYTE): higher means faster; P-cores have the highest class |
| 19 | AllFlags (BYTE): bit 0 Parked, bit 1 Allocated, bit 2 AllocatedToTargetProcess, bit 3 RealTime |
| 20 | Reserved / SchedulingClass (DWORD) |
| 24 | AllocationTag (DWORD64) |

The cache relationship entry (`SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX`, RelationCache = 2):

| Offset | Field |
| --- | --- |
| 0 | Relationship |
| 4 | Size |
| 8 | Level |
| 9 | Associativity |
| 10 | LineSize |
| 12 | CacheSize |
| 16 | Type |
| 20 | Reserved[18] |
| 38 | GroupCount |
| 40 | GroupMask[] (16 bytes each: Mask 8 bytes at +0, Group WORD at +8) |

What to detect from this:

- **Hybrid Intel.** More than one EfficiencyClass value across the CPU sets.
- **AMD X3D with two CCDs.** Two L3 entries of different sizes, such as 96 MB and 32 MB. The larger L3's GroupMask gives the V-cache CCD.
- **AMD non-X3D with two CCDs.** Two equal L3 entries, with an AMD CPU vendor.
- **Parking working.** After the game starts, the Parked bit is set on the frequency CCD's CPU sets.
- **CPU sets are soft.** They work with power management and parking. A hard affinity mask set by the game or its anti-cheat takes precedence over them. CPU sets allocated exclusively to another process are skipped.
- **Access.** `SetProcessDefaultCpuSets` needs `PROCESS_SET_LIMITED_INFORMATION` (0x2000).

---

## 6. AMD Ryzen with two CCDs (X3D and Zen 5 dual-CCD)

### Technique 8: keep the parking mechanism working (must)

**How it works.** Two AMD drivers are involved: the 3D V-Cache Performance Optimizer (service `amd3dvcache`, with the user-side service `amd3dvcacheSvc`) and the AMD PPM Provisioning File Driver. When Windows Game Mode is active for a process that Xbox Game Bar recognises as a game, Windows' Game Mode processor profile parks the lower-ranked CCD, so the game's threads land on the V-cache CCD. In Game Bar the user can force recognition with "Remember this is a game". The Linux driver for the same hardware (`amd_x3d_vcache`) exposes the same "frequency" or "cache" preference.

**Requirements:**

- The AMD chipset driver is installed.
- The **Balanced** plan is active. Gamers Nexus: "Balanced is required"; High Performance stops the parking.
- Game Mode is on.
- Game Bar is installed and recognises the game.
- In the BIOS, "CPPC Dynamic Preferred Cores" is set to Auto or Driver.

**Evidence:**

- ASCII.jp: with the driver active, the load sits on CCD0 (the V-cache die) and FPS is highest. "Frequency" mode is lower. With Game Mode off, the load spreads across both CCDs and FPS is lowest.
- PCWorld: about 20% higher FPS in Shadow of the Tomb Raider on the V-cache cores.
- Hardware Busters describes the parking problem and its fixes.
- Gamers Nexus says the same Balanced requirement applies to the 9900X and 9950X.
- **Grade: strong.**

**Conflict with Light Feather today.** `PowerTweak` switches to FeatherScheme (a copy of Ultimate) and sets the Best performance overlay. On these CPUs that very likely disables parking, spreads the game across both CCDs and lowers FPS. Smart Boost should:

1. Detect a dual-CCD AMD CPU (section 5).
2. Leave the user's Balanced plan active and skip the plan step. If the user is on another plan, switch to Balanced and journal it.
3. Keep Game Mode on.
4. Never stop `amd3dvcache` or `amd3dvcacheSvc`, the AMD PPM service, or Game Bar processes. `gamebar.exe`, `gamebarftserver.exe` and `gamebarpresencewriter.exe` are already in `Defaults.GamingNames`.
5. About 10 s after the game starts, read the CPU sets. If the frequency CCD is not parked, use a fallback (technique 9).

**Untested.** Whether the Best performance overlay on Balanced changes parking on these CPUs. Leave the overlay as the user had it.

### Technique 9: fallbacks when parking does not engage (could)

1. **amd3dvcache preference in the registry.** This comes from the open-source vcache-tray project (`src/registry.c`, `registry.h`); AMD does not document it.
   ```
   HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences
     DefaultType  REG_DWORD   0 = prefer frequency, 1 = prefer cache
   HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences\App\<Name>
     EndsWith     REG_SZ      suffix of the exe path, e.g. "game.exe"
     Type         REG_DWORD   0 = frequency, 1 = cache
   ```
   The service polls the registry, so a change can take minutes to apply. Restarting the service is risky. This works only with CPPC Dynamic Preferred Cores set to Auto or Driver. Journal the `App\<Name>` key and delete it on exit.
2. **CPU sets on the game.** Call `SetProcessDefaultCpuSets(game, V-cache CCD ids)`. It is soft, so threads the game pins itself are not moved. Risks: a game with more than 16 threads loses cores, and a game that prefers frequency loses clocks. Undo with `SetProcessDefaultCpuSets(game, null, 0)`.

---

## 7. Intel hybrid CPUs (12th gen and later, Core Ultra)

### Technique 10: leave Thread Director, APO and DTT alone (should)

- **Thread Director needs Windows 11** to guide the scheduler. Intel's game developer guide says:
  - Lowering a background thread's priority moves it to E-cores.
  - Developers should avoid hard affinities.
  - CPU sets are soft.
  - Developers may disable power throttling (EcoQoS) for performance-critical work.
- **Disabling E-cores changes little.** Intel, quoted by Tom's Hardware, says P-cores only versus P- plus E-cores differs by about 1% in gaming. So do not disable or park E-cores, and do not pin games to P-cores by default.
- **Intel APO (Application Optimization)** is a policy inside the Intel Dynamic Tuning Technology (DTT) driver:
  - It is on by default on supported systems: verified for 14th-gen i5, i7 and i9 and for Core Ultra 200. Other 12th-gen and later chips are covered through Advanced Mode with DTT ≥ 11405. CPUs with fewer than 6 P-cores are not supported.
  - Per game, it may give the game fewer cores; it does not change frequencies.
  - Tom's Hardware reports up to 14% gains in selected titles.
  - It shows in Device Manager as "Intel Innovation Platform Framework" or DTT.
  - Light Feather must never stop `esifsvc` or the IPF services, and must not set CPU sets on games APO covers.
- **What Smart Boost does on hybrid:** HighQoS for the game (technique 1) plus EcoQoS for the background (technique 4), which also moves it to E-cores. Offer P-core CPU sets only as a manual per-game option: for Windows 10 on a hybrid CPU, or for a title that stutters when Windows moves its threads.

### Technique 11: hard affinity (avoid)

- **What.** `SetProcessAffinityMask` overrides the scheduler, core parking, Thread Director and APO.
- **Risks.** Some games size their thread pools from the affinity mask. Child processes inherit it. Anti-cheat may notice changes to the game's affinity.
- **Local data.** Hard affinity on the noise (not the game) worked in lab 1, recovering 100%, but varied widely between reps. CPU sets plus Efficiency mode do the same job, and both are softer.
- **Undo.** Restore the mask saved from `GetProcessAffinityMask`.

---

## 8. Power plans and processor power settings

### Schemes and overlays

| Name | GUID |
| --- | --- |
| Balanced | `381b4222-f694-41f0-9685-ff5bb260df2e` |
| High performance | `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` |
| Ultimate Performance (template) | `e9a42b02-d5df-448d-aa00-03f14749eb61` |
| Power saver | `a1841308-3541-4fab-bc81-f71556f20b4a` |
| Overlay: Best performance ("Max Performance Overlay") | `ded574b5-45a0-4f42-8737-46345c09c238` |
| Overlay: Better battery | `961cc777-2547-4f9d-8174-7d86181b8a7a` |
| Overlay: "High Performance Overlay" | `3af9b8d9-7c97-431d-ad78-34a8bfea439f` |
| Overlay: Balanced / none | `00000000-0000-0000-0000-000000000000` |

The power mode slider (overlay) is a Balanced-plan feature. Settings offers it only while Balanced is active. **Not re-checked this session:** whether Windows ignores an overlay set while another plan is active. PowerTweak sets both FeatherScheme and the Best performance overlay, so the overlay part may do nothing while FeatherScheme is active.

### Desktop vs laptop

**Technique 12: High or Ultimate on desktops (could).**

- XDA compared Ultimate and High on one unnamed system, as average / 1% low FPS:

  | Game | High | Ultimate |
  | --- | --- | --- |
  | Fortnite | 101 / 72.3 | 108 / 83.4 |
  | Cyberpunk 2077 | 102 / 89 | 100.6 / 87 |
  | Forza | 118 / 96.8 | 114 / 91 |
  | Black Myth: Wukong | 95 / 78 | 95 / 78 |

  The author's verdict: not worth it on desktops except perhaps for competitive titles, and not on laptops.
- Guides put Balanced vs High on desktops at about 0–2 FPS.
- Microsoft described Ultimate as building on High Performance to remove the micro-latencies of fine-grained power management (2018 Insider announcement, from memory, not re-checked).
- **Grade: weak.** Keep the existing FeatherScheme behaviour only for desktops that are not dual-CCD AMD.

**Technique 13: laptops use Balanced plus Best performance (should).**

- NVIDIA Max-Q Dynamic Boost shifts "up to 15W of power from the CPU to the GPU during GPU-bound workloads". NVIDIA claims up to 10% more performance.
- Dynamic Boost 2.0 (RTX 30 laptops) balances CPU, GPU and GPU memory power every frame, in both directions. PCWorld measured CPU power falling in GPU-heavy scenes.
- Intel DTT manages the same shared budget on Intel laptops.
- High, Ultimate and FeatherScheme set the minimum processor state to 100%, EPP to 0 and boost to Aggressive. That raises CPU power at partial load and leaves less budget and cooling for the GPU.
- OEM Game Mode processor profiles are written for Balanced. Microsoft's example sets MinPerformance 100 under `SchemeAlias="Balanced"`. A duplicated custom scheme probably does not get them (inference).
- No rigorous public test was found showing a 100% minimum state taking budget from the GPU. Anecdotal guides report that turning turbo off (maximum state 99%) costs about 1.5–5% FPS and drops temperatures by 10–15 °C.
- **Grade: weak**, but the change costs little. Offer "turbo off for a cooler laptop" (PROCTHROTTLEMAX 99) only as an opt-in.
- Detect a laptop with `Win32_Battery` present, chassis type, or `GetSystemPowerStatus` BatteryFlag ≠ 128.

### Processor setting GUIDs

All are in the processor subgroup `54533251-82be-4824-96c1-47b60b740d00`. The "class 1" variants apply to the second efficiency class (hybrid).

| Alias | GUID | Values / notes |
| --- | --- | --- |
| PROCTHROTTLEMIN | `893dee8e-2bef-41e0-89c6-b55d0929964c` (class 1 `…964d`, class 2 `…964e`) | Minimum processor state, % |
| PROCTHROTTLEMAX | `bc5038f7-23e0-4960-96da-33abaf5935ec` (`…35ed`, `…35ee`) | Maximum processor state, %. 99 turns turbo off on most systems |
| PERFBOOSTMODE | `be337238-0d82-4146-a960-4f3749d470c7` | 0 Disabled, 1 Enabled, 2 Aggressive, 3 Efficient Enabled, 4 Efficient Aggressive. With autonomous CPPC/HWP, 2 is the same as 1 |
| PERFBOOSTPOL | `45bcc044-d885-43e2-8605-ee0ec6e96b59` | Boost policy, % |
| PERFEPP | `36687f9e-e3a5-4dbf-b1dc-15eb381c6863` (class 1 `…6864`, class 2 `…6865`) | Energy performance preference 0–100. 0 = performance; the hardware EPP is value × 255 / 100. Only matters with autonomous CPPC (HWP) |
| PERFAUTONOMOUS | `8baa4a8a-14c6-4451-8e8b-14bdbd197537` | Autonomous mode on or off |
| CPMINCORES | `0cc5b647-c1df-4637-891a-dec35c318583` (class 1 `…8584`) | Core parking minimum cores, %. 100 = no parking |
| CPMAXCORES | `ea062031-0e34-4ff1-9b6d-eb1059334028` (`…4029`) | Core parking maximum cores |
| CPCONCURRENCY | `2430ab6f-a520-44a2-9601-f7f23b5134b1` | Parking concurrency threshold |
| SCHEDPOLICY | `93b8b6dc-0698-4d1c-9ee4-0644e900c85d` | Heterogeneous policy, long-running threads: 0 All, 1 Performant, 2 Prefer performant, 3 Efficient, 4 Prefer efficient, 5 Automatic |
| SHORTSCHEDPOLICY | `bae08b81-2d5e-4688-ad6a-13243356654b` | The same, for short-running threads |
| HETEROPOLICY | `7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5` | Heterogeneous policy in effect |
| HETEROCLASS1INITIALPERF | `1facfc65-a930-4bc5-9f38-504ec097bbc0` | |
| HETEROCLASS0FLOORPERF | `fddc842b-8364-4edc-94cf-c17f60de1c80` | |
| IDLEDISABLE | `5d76a2ca-e8c0-402f-a133-2158492d58ad` | 1 = idle states off. Do not use |
| LATENCYHINTPERF | `619b7505-003b-4e82-b7a6-4dd29c300971` | Raises performance on mouse-button-up, touch and Enter-key events |
| LATENCYHINTUNPARK | `616cdaa5-695e-4545-97ad-97dc2d1bdd88` | Unparks cores on the same events |
| LATENCYHINTEPP | `4b70f900-cdd9-4e66-aa26-ae8417f98173` | |
| PERFINCTHRESHOLD / PERFDECTHRESHOLD | `06cadf0e-64ed-448a-8927-ce7bf90eb35d` / `12a0ab44-fe28-4fa9-b3bd-4b64f44960a6` | Ramp thresholds |
| PERFCHECK | `4d2b0152-7d5c-498b-88e2-34345392a2c5` | Performance check interval |
| PROCFREQMAX | `75b0ae3f-bce0-45a7-8c89-c9611c25e100` | Frequency cap, MHz |
| SYSCOOLPOL | `94d3a615-a899-4ac5-ae2b-e4d8f634367f` | Cooling policy |
| THROTTLING | `3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb` | Allow throttle states |
| PCIe ASPM | subgroup `501a4d13-42af-4429-9fd1-a8218c268e20`, setting `ee12f906-d277-404b-b6da-e5fa1a576df5` | 0 Off, 1 Moderate, 2 Maximum |
| USB selective suspend | subgroup `2a737441-1930-4402-8d77-b2bebba308a3`, setting `48e6b7a6-50f5-4782-a5d4-53bb8f07e226` | 0 Disabled, 1 Enabled. USB3 link power management: `d4e98f31-5ffe-4ce1-be31-1b38b384c009` |

To change a setting, call `PowerWriteACValueIndex` / `PowerWriteDCValueIndex` (powrprof) on **Light Feather's own scheme**, then `PowerSetActiveScheme`, because changes to the active scheme apply only after that call. Never write into the user's Balanced scheme. If that ever becomes necessary, journal each value with `PowerReadACValueIndex` first. Hidden settings can be written through the API without being unhidden.

### Technique 14: idle states, parking and heterogeneous overrides (avoid)

- **IDLEDISABLE = 1.** All cores stay awake, which means more heat and power and less turbo headroom, because modern boost relies on idle cores. No measured benefit was found.
- **Core parking off (CPMINCORES 100) on dual-CCD AMD.** This is the switch that defeats CCD steering. Strong evidence against it, per section 6. High Performance already sets parking off, which is fine on homogeneous desktops.
- **SCHEDPOLICY and SHORTSCHEDPOLICY changes on hybrid.** These override Thread Director for every process; leave them at Automatic. No evidence of a gain.

### Technique 15: USB selective suspend and PCIe ASPM for the session (could)

- In Light Feather's own scheme, set USB selective suspend to 0 and PCIe ASPM to Off, on AC only. High and Ultimate already set ASPM Off; Balanced uses Moderate.
- This avoids wake latency and dropouts on USB peripherals and the exit latency of PCIe link power states.
- No FPS or latency benchmark was found. **Grade: weak.** The risk is low on AC.
- The scheme copy is thrown away on exit, so there is nothing to undo per setting.

---

## 9. What Windows Game Mode does

### Technique 7: keep it on (must)

- **Documented by Xbox support.** It stops Windows Update from installing drivers and sending restart notifications during play, and aims for a more stable frame rate.
- **The 2017 design.** It reserved CPU cores for the game (exclusive CPU sets) and prioritised the game on the GPU. The `expandedresources` API (`HasExpandedResources`, `GetExpandedResourceExclusiveCpuCount`, `ReleaseExclusiveCpuSets`) is now under "previous versions" on MS Learn. Current builds do not document whether cores are still reserved.
- **It activates the GameMode processor profile.** OEMs opt in, mostly on laptops, since 19H1. Microsoft's example raises MinPerformance under Balanced.
- **It is the trigger for AMD's dual-CCD parking.** Game Bar's game list lives in `HKCU\System\GameConfigStore\Children`.
- **Measured results are mixed:**
  - PC Gamer (2017): better minimum FPS on a busy system, worse multitasking.
  - Ryzen 5 5600, reported via windowsnews.ai: off was better in two CPU-heavy games, for example 007 First Light 1% low 42.3 → 47.9 with Game Mode off; Warzone was slightly better with it on.
  - i7-13700H laptop (iGeeksBlog): results varied by game; CS2 1% low 142.3 with Game Mode off vs 154.6 with it on.
- **Light Feather already sets `AutoGameModeEnabled=1` and `AllowAutoGameMode=1`** (`VisualTweak.cs`) and keeps Game Bar processes alive. Keep both. **Grade: moderate.**

---

## 10. Timer resolution

- **`timeBeginPeriod` documentation.** Since Windows 10 2004 the call no longer affects global timer resolution. For processes that call it, Windows uses the lowest value (highest resolution) requested by any process. Processes that never call it get no guarantee better than the default. Since Windows 11, a window-owning process that is fully covered, minimised, or otherwise invisible or inaudible gets no guarantee either. Higher resolution costs power and scheduler overhead, and does not change QPC.
- **Bruce Dawson (2020).** The timer interrupt is still set globally by the lowest request, but `Sleep(1)` in a process that made no request no longer wakes more often.
- **`GlobalTimerResolutionRequests`** (REG_DWORD 1 under `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\kernel`). On Windows 11 and Server 2022 or later it brings back the old global behaviour after a reboot. The valleyofdoom TimerResolution project describes it as being for debugging. **Technique 17: avoid.** It raises power use for every process.

```csharp
[DllImport("ntdll.dll")] static extern int NtSetTimerResolution(uint desired100ns, [MarshalAs(UnmanagedType.U1)] bool set, out uint current100ns);
[DllImport("ntdll.dll")] static extern int NtQueryTimerResolution(out uint coarsest100ns, out uint finest100ns, out uint current100ns);
```

### Technique 16: hold a session timer request (could)

- Hold 0.5 ms (5000) or 1 ms (10000) while the session runs, and release it with `set = false` on exit. Windows also releases it if Light Feather exits.
- It helps only games that call `timeBeginPeriod` themselves, such as sleep-based frame limiters, and the game's own request is enough in most cases. This machine already runs at 1.0 ms.
- Skip it on battery. **Grade: weak.**
- The more useful piece is the timer opt-out in technique 1 (control 0x4, state 0), which keeps the game's own request when its window is covered.

---

## 11. Placebo and harmful tweaks found in "gaming optimisers"

### Technique 19: MMCSS SystemProfile (placebo)

`HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile`. Microsoft's MMCSS documentation says:

- **SystemResponsiveness.** Values not divisible by 10 are rounded down. Values below 10 or above 100 are clamped to 20, so the popular 0 behaves like the default 20. 100 disables MMCSS.
- **Tasks\Games\GPU Priority** is "not yet used".
- **SFIO Priority** is not used.
- **Priority** (1–8) is always treated as 2 for tasks whose Scheduling Category is High.
- **Clock Rate.** The guaranteed timer rate was removed in Windows 7.
- **Only threads that call `AvSetMmThreadCharacteristics("Games")` are affected.** Few games do. Categories map to priority bands: High 23–26, Medium 16–22, Low 8–15, exhausted 1–7.

This machine has SystemResponsiveness 0, Priority 6, Category High and SFIO High from an earlier tool. All of these are no-ops or clamped according to the documentation. Light Feather should not write them. It may mention them in a report, but should not "fix" them either.

### Technique 20: Win32PrioritySeparation (placebo)

`HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl\Win32PrioritySeparation` (REG_DWORD, applies immediately). It holds three 2-bit fields:

- **Bits 4–5:** quantum length.
- **Bits 2–3:** fixed or variable quantum.
- **Bits 0–1:** foreground boost, 1:1, 2:1 or 3:1.

The client default value 2 behaves like 0x26: short, variable quanta with a 3:1 foreground stretch. The popular "gaming" value 0x26 is therefore the default, and this machine has 0x26. Other values change only quantum lengths and ratios, and no controlled game benchmark was found. Avoid.

### Technique 18: bcdedit timer switches (harmful; detect and warn)

- **`useplatformclock`, `useplatformtick`, `disabledynamictick`, `tscsyncpolicy`.** Microsoft's `bcdedit /set` documentation says these should only be used for debugging. Any change needs a restart, and changing boot settings can require suspending BitLocker.
- **Why `useplatformclock` hurts.** Forcing the platform clock (HPET or the ACPI PM timer) makes every QPC call a system call costing about 0.8–1.0 µs, against tens of cycles for the TSC path (MS "Acquiring high-resolution time stamps").
- **Measurements:**
  - WindowSmash PR #31 measured QPC at about 1 µs with HPET forced, against 10–20 ns normally, and about 40% of its main thread spent in QPC.
  - TweakHound (2014) found no gains; `useplatformclock` lowered PCMark from 3589 to 3538 and Passmark from 3720.8 to 3590.0.
- **Detection without admin.** `QueryPerformanceFrequency` is 10,000,000 on TSC-backed systems, as on this machine. Other values suggest a forced platform clock: HPET is usually 14,318,180 Hz and the PM timer 3,579,545 Hz. Those two figures are from memory, and some chipsets use a 24 MHz HPET. An elevated `bcdedit /enum {current}` confirms it.
- **Recommendation.** Show a warning with the undo command (`bcdedit /deletevalue useplatformclock`, then restart). Light Feather should never write boot settings.

### Others to avoid

- Realtime priority (section 2).
- `PowerThrottlingOff` set system-wide (section 1).
- `IDLEDISABLE` (section 8).
- Core parking off on dual-CCD AMD (section 6).
- Hard affinity on the game (section 7).

---

## 12. Anti-cheat considerations

- **Open the game with the minimum rights:** `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION | PROCESS_SET_LIMITED_INFORMATION`. Never use `PROCESS_ALL_ACCESS` or any `PROCESS_VM_*` right, never open thread handles in the game, and close the handle straight away.
- **Kernel anti-cheats** (EAC, BattlEye, Vanguard) strip rights from handles to protected games. OpenProcess may succeed while SetPriorityClass or SetProcessInformation fails with access denied. Check every return value. Fall back to IFEO PerfOptions for priority. QoS and CPU sets have no fallback; skip them.
- **Never touch anti-cheat processes or services.** `Defaults.GamingNames` already keeps them, and the background treatment must use the same exclusions.
- **Risk levels.** Priority and QoS changes are what Task Manager and Process Lasso do every day. Bitsum reports no known alerts from IFEO priority. Hard affinity on the game is the riskiest item here.

---

## 13. Suggested Smart Boost flow

**Enter:**

1. **Detect** the CPU topology (hybrid, dual-CCD, X3D), laptop vs desktop, AC vs battery, the Windows build, and running vendor services (`esifsvc` / IPF, `amd3dvcache*`, NVIDIA). Read `PowerThrottlingOff`, the MMCSS values and the QPF value to report existing tweaks.
2. **Choose the power policy:**
   - dual-CCD AMD: keep Balanced, no overlay change;
   - laptop: Balanced plus the Best performance overlay (journal AC and DC overlays);
   - desktop: FeatherScheme as today.
   Journal, then apply. Do this **before** the game starts, because AMD's parking decision happens when Game Mode activates.
3. **Game Mode on** (already a step).
4. **Close apps and stop services** (existing steps). Never stop `esifsvc`, IPF, `amd3dvcache*`, the AMD PPM service or NVIDIA containers, and keep Game Bar processes.
5. **When the game process appears** (guard tick):
   - journal its PID, creation time (`GetProcessTimes`), priority class, QoS masks and default CPU sets;
   - set HighQoS plus the timer opt-out (control 0x5, state 0);
   - set AboveNormal;
   - if access is denied, write IFEO PerfOptions for the next launch and tell the user.
6. **Treat the background:** apply Efficiency mode (technique 4) to the processes still running, with the exclusions. Optionally confine them with CPU sets (technique 5). Re-apply to new processes on guard ticks.
7. **Dual-CCD check:** about 10 s after the game starts, confirm the frequency CCD is parked; if not, use a technique 9 fallback.
8. Optionally hold a timer request (technique 16).

**Exit (reverse order):** release the timer request; restore background priority, QoS and CPU sets, but only where the PID still has the journaled creation time; restore the game's state if it is still running; delete the IFEO and amd3dvcache keys Light Feather created; restore the power plan and overlays.

**Journal format (`active.json`):** one record per process change holding the image name, PID, creation time (FILETIME), old priority class, old ControlMask/StateMask (or "unknown" if GetProcessInformation failed), and old CPU set ids. Keep one record per registry key created and one for the power scheme and overlays.

---

## 14. Open questions

1. Does `PowerThrottlingOff=1` (set on this machine) also disable explicit EcoQoS set through SetProcessInformation? Microsoft Q&A threads link Efficiency mode to power throttling but leave this unresolved. It affects how to read the local bench results.
2. Exactly which settings Ultimate changes on top of High: the template is not instantiated here.
3. Does the Best performance overlay change parking on dual-CCD AMD? Does Windows ignore overlays while a non-Balanced plan is active?
4. Does controller input count as user presence for the battery QoS rule (`DisableUserPresenceQos`)?
5. Does a 100% minimum processor state measurably lower GPU clocks or power on Dynamic Boost laptops? Test with a GPU-bound game plus a power log.
6. Lab 1's Idle-only regression: re-run with more reps, and add `eco` alone and `below` + `eco`.
7. The HPET and PM-timer QPF values are from memory.
8. Does GetProcessInformation(ProcessPowerThrottling) work on Windows 10? It is verified only on Windows 11 26300.
9. The amd3dvcache registry layout comes from a third-party project. Verify it on a 7950X3D or 9950X3D.
10. Whether current Game Mode still reserves CPU for the game (the 2017 design).

**What to measure next with FrameBench** (it only touches its own processes, so it is safe on the dev machine):

- a fake game with a focused foreground window, to remove the background-process caveat;
- `eco` alone, `below` + `eco`, and `effmode` + `game-above`;
- AC vs battery;
- runs on a hybrid Intel machine and a dual-CCD AMD machine.

Power plan effects need a GPU-bound load, which FrameBench does not have.

---

## Sources

**Microsoft documentation**

- SetProcessInformation (EcoQoS, HighQoS and timer examples): https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
- PROCESS_POWER_THROTTLING_STATE: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ns-processthreadsapi-process_power_throttling_state
- PROCESS_INFORMATION_CLASS: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ne-processthreadsapi-process_information_class
- THREAD_INFORMATION_CLASS: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/ne-processthreadsapi-thread_information_class
- Quality of Service levels: https://learn.microsoft.com/en-us/windows/win32/procthread/quality-of-service
- Task Manager Efficiency mode (Idle + EcoQoS, 14–76%): https://devblogs.microsoft.com/performance-diagnostics/reduce-process-interference-with-task-manager-efficiency-mode/
- Introducing EcoQoS: https://devblogs.microsoft.com/sustainable-software/introducing-ecoqos/
- Efficiency mode and power throttling (Q&A): https://learn.microsoft.com/en-us/answers/a/2001686
- Scheduling priorities: https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities
- SetPriorityClass: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass
- Priority boosts: https://learn.microsoft.com/en-us/windows/win32/procthread/priority-boosts
- SetProcessDefaultCpuSets: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessdefaultcpusets
- CPU sets: https://learn.microsoft.com/en-us/windows/win32/procthread/cpu-sets
- SYSTEM_CPU_SET_INFORMATION: https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_cpu_set_information
- Processor power management options and PPM profiles (GameMode profile): https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/configure-processor-power-management-options
- Heterogeneous scheduling policy: https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/configuration-for-hetero-power-scheduling-schedulingpolicy
- PERFBOOSTMODE: https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-perfboostmode
- PERFEPP: https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-perfenergypreference
- Minimum performance: https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-minperformance
- Latency hint: https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-perflatencyhint
- Game Mode API (previous versions): https://learn.microsoft.com/en-us/previous-versions/windows/desktop/gamemode
- Xbox support, Game Mode: https://support.xbox.com/en-US/help/games-apps/game-setup-and-play/use-game-mode-gaming-on-pc
- MMCSS: https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service
- Master your quantum (Win32PrioritySeparation): https://learn.microsoft.com/en-us/archive/blogs/embedded/master-your-quantum
- timeBeginPeriod: https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod
- Acquiring high-resolution time stamps: https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps
- bcdedit /set: https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/bcdedit--set
- Header constants: https://raw.githubusercontent.com/mingw-w64/mingw-w64/master/mingw-w64-headers/include/processthreadsapi.h

**Timers**

- Bruce Dawson, the great rule change: https://randomascii.wordpress.com/2020/10/04/windows-timer-resolution-the-great-rule-change/
- valleyofdoom TimerResolution (GlobalTimerResolutionRequests): https://github.com/valleyofdoom/TimerResolution
- WindowSmash PR #31 (QPC cost with HPET forced): https://github.com/OpenSmash-Ultimate/WindowSmash/pull/31
- TweakHound, timer tweaks benchmarked: https://www.tweakhound.com/2014/01/30/timer-tweaks-benchmarked/

**IFEO PerfOptions**

- Value list: https://gist.github.com/HelderMagalhaes/899766e74da8cd3923fd47c41c07b320
- Process Monitor test: https://mygreenpaste.blogspot.com/2008/01/set-priority-of-process-by-name.html
- Bitsum, Process Lasso priorities: https://bitsum.com/apps/process-lasso/docs/rules/priorities/

**AMD dual-CCD**

- vcache-tray (amd3dvcache registry, `src/registry.h`, `src/registry.c`): https://github.com/cocafe/vcache-tray
- ASCII.jp driver and Game Mode test: https://ascii.jp/elem/000/004/126/4126513/3/
- PCWorld, Ryzen 7000 V-cache on Windows: https://www.pcworld.com/article/1524857/how-to-use-amds-ryzen-7000-v-cache-on-windows.html
- Gamers Nexus, 9950X review (Balanced required): https://gamersnexus.net/cpus/amd-ryzen-9-9950x-cpu-review-benchmarks-vs-7950x-9700x-14900k-more
- Hardware Busters, 7950X3D core parking: https://hwbusters.com/cpu/amd-ryzen-9-7950x3d-core-parking-problem-solution/
- Phoronix, 9950X3D optimizer: https://www.phoronix.com/review/amd-3d-vcache-optimizer-9950x3d/4
- Linux ABI, amd_x3d_vcache: https://kernel.org/doc/Documentation/ABI/testing/sysfs-bus-platform-drivers-amd_x3d_vcache

**Intel hybrid and APO**

- 12th gen game developer guide: https://www.intel.com/content/www/us/en/developer/articles/guide/12th-gen-intel-core-processor-gamedev-guide.html
- APO support: http://www.intel.com/content/www/us/en/support/articles/000095419/processors.html and https://www.intel.com/content/www/us/en/support/articles/000098266.html
- Tom's Hardware, APO up to 14%: https://www.tomshardware.com/pc-components/cpus/intel-apo-update-boosts-gaming-performance-by-up-to-14-percent-in-select-titles-15-new-games-added-to-the-support-list
- Tom's Hardware, Intel VP on hybrid gaming: https://www.tomshardware.com/pc-components/cpus/intel-vp-claims-up-to-30-percent-of-cpu-performance-is-untapped-by-modern-games-software-optimization-is-critical-to-unlocking-full-potential-of-hybrid-cpus
- XMG, E-cores and out-of-focus apps (Agner Fog quote): https://www.xmg.gg/en/news-tips-and-tricks-rendering-e-cores/
- AnandTech 12900K review, hybrid complexity (site offline; seen via a search summary only): https://www.anandtech.com/show/17047/the-intel-12th-gen-core-i912900k-review-hybrid-performance-brings-hybrid-complexity/3

**Laptop power budget**

- NVIDIA Dynamic Boost (up to 15 W CPU → GPU): https://www.nvidia.com/en-us/geforce/news/geforce-rtx-super-laptops/
- NVIDIA RTX 30 laptops (Dynamic Boost 2.0): https://www.nvidia.com/en-gb/geforce/news/rtx-30-series-laptops
- PCWorld, Dynamic Boost up close: https://www.pcworld.com/article/393737/up-close-with-nvidias-dynamic-boost-feature-for-gaming-laptops.html
- Turbo off on laptops (anecdotal, weak): https://www.downelink.com/the-complete-guide-to-disabling-turbo-boost-for-better-gaming-performance/

**Power plans, Game Mode and priority in practice**

- XDA, Ultimate vs High: https://www.xda-developers.com/this-hidden-windows-11-power-plan-improved-my-games-performance/
- PC Gamer, Discord process priorities tested: https://www.pcgamer.com/hardware/some-users-are-claiming-discords-default-process-priorities-are-causing-performance-problems-in-esports-games-so-ive-tested-it-myself-to-see-whats-going-on/
- PC Gamer, Game Mode tested (2017): https://www.pcgamer.com/windows-10-game-mode-tested-good-for-minimum-fps-bad-for-multitasking/
- Game Mode in CPU-heavy games: https://windowsnews.ai/article/windows-11-game-mode-can-hurt-performance-in-cpu-heavy-games-tests-show-try-this-alternative.441277
- iGeeksBlog, Game Mode on a laptop: https://www.igeeksblog.com/turning-off-windows-game-mode-improved-gaming-performance/

**Local**

- `bench/README.md`, `bench/Runner.cs` (FrameBench)
- `notes/smart-boost/bench/lab1-typical.txt`, `lab1-typical.log`, `lab2-typical.log`
- `src/Tweaks/PowerTweak.cs`, `src/Tweaks/VisualTweak.cs`, `src/Tweaks/ServiceTweak.cs`, `src/Core/Defaults.cs`
