# Measuring game performance for Smart Boost

Research key: `measure`.

Scope: how Light Feather can measure what a boost does to a real game and to a synthetic test game, which system numbers explain the result, and what to show the user after a session. Light Feather is C#, .NET Framework 4.8, P/Invoke only, and runs elevated, so everything here avoids NuGet packages, drivers and injected DLLs.

How the facts were checked. Struct layouts and constants come from small C probes compiled against Windows SDK 10.0.26100 on the dev machine, as both x64 and x86, printing `sizeof` and `offsetof`. DXGI and D3D9 event templates come from this machine's registered manifests (`Get-WinEvent -ListProvider`). PresentMon behavior comes from its source. Everything else cites a page in the source list. The web search budget for this task ran out partway through. I did not work around it. A few points therefore rest on documentation fetched directly by URL or on my own knowledge, and the text marks those.

## Bottom line

1. Measure frames the way PresentMon does. A real-time ETW session that enables only the DXGI and Direct3D 9 runtime providers, filtered to six event IDs, sees every `Present()` call of every D3D9 to D3D12 game with a QPC timestamp. No driver, no injection, nothing an anti-cheat can object to, and Light Feather already has the elevation it needs. I estimate 500 to 700 lines of C#. Build this first.
2. Headline the 1% low as 1000 divided by the 99th-percentile frame time, next to average FPS computed as frames divided by time. Tools disagree about "1% low". There are at least three definitions (percentile, average of the worst 1%, CapFrameX's time-weighted integral). State the definition in the UI and do not compare with Afterburner or CapFrameX numbers.
3. Display-side numbers (was the frame shown and for how long, present mode, Vulkan and OpenGL games) need DxgKrnl, Win32k and DWM events plus a state machine the size of PresentMon's consumer. That is phase 2, and only if users ask for it.
4. One boosted session against one unboosted session proves nothing. Two sessions of the same game differ in map, scene and heat far more than a background cleanup changes FPS. A claim of improvement needs the synthetic benchmark (randomized blocks, an A/A noise floor, paired statistics) or a built-in game benchmark run several times each way.
5. The synthetic benchmark is a separate dev tool. A fake game runs deterministic work on a main thread and a worker pool with an optional D3D11 GPU load. Noise processes imitate browsers, updaters, indexers, disk and memory hogs and timer-happy apps. Everything runs inside one named job object, the boost under test may touch only processes in that job, and a canary process outside the job proves it did. On the dev machine nothing else is safe, because a real boost would close claude.exe.
6. System metrics explain the frame numbers. One `NtQuerySystemInformation(SystemProcessInformation)` call per second gives exact per-process CPU cycles, hard faults and per-thread context switches without opening a single process. PDH adds DPC and interrupt time, memory, per-process GPU utilization and VRAM, CPU frequency limits and RAPL package power. NVML adds NVIDIA clocks, temperature, power and throttle reasons. On this machine one full sample costs about 3 ms of CPU.
7. After a session, show average FPS, the 1% low and a stutter count with a frame-time graph. Then show what Light Feather did, then plain findings such as "GPU-bound, closing apps will not raise FPS here" or "video memory was full and the game spilled into system RAM". Do not present "RAM freed" as a benefit.

## Facts from the dev machine (read-only checks)

| Item | Observed |
|---|---|
| Elevation | This session was not elevated. `logman query -ets` listed nothing without elevation, so I could not see which ETW sessions were running. |
| QPC | `QueryPerformanceFrequency` = 10,000,000, so one tick is 100 ns. |
| Timer resolution | `NtQueryTimerResolution`: coarsest 15.625 ms, finest 0.5 ms, current 1.0 ms. Some running process has asked for 1 ms. |
| Display | 1920x1080 at 165 Hz. One refresh is 6.06 ms. |
| GPU | RTX 3060 Laptop, 6 GB, driver 32.0.16.2124. Hardware-accelerated GPU scheduling on (`HwSchMode` = 2). The GPU counters list two adapters, `luid_0x00000000_0x000179AE` with 845 to 885 MB dedicated in use and `luid_0x00000000_0x0001A372` with 0 MB. |
| GPU counter instances | `GPU Engine` had 317 instances named `pid_<pid>_luid_0x<high>_0x<low>_phys_0_eng_<n>_engtype_<3D, Copy, VideoDecode, ...>`. `GPU Process Memory` had 30. Largest dedicated users: dwm 717 MB, claude 213 MB, explorer 67 MB, NVIDIA overlay 58 + 50 MB, msedgewebview2 41 MB. |
| DXGI manifest | `Present_Start` (42) on this build carries `pIDXGISwapChain` Pointer, `Flags` UInt32, `SyncInterval` UInt32, `DirtyRects` UInt32, `ScrollRects` UInt32. `PresentMultiplaneOverlay_Start` (55) carries `pIDXGISwapChain`, `Flags`, `SyncInterval`, `NumPlanes`, `LayerMask`. The stop events carry `Result` UInt32. |
| CPU | i7-11800H, 8 cores, 16 threads, base 2,304 MHz. `% Processor Performance` about 182%, `Actual Frequency` 4,159 to 4,190 MHz, `% Performance Limit` 100, `Performance Limit Flags` 0. No limit was active. |
| CPU percent depends on the counter | In one 2-second sample `% Processor Time` read 25.6% and `% Processor Utility` read 54.0%. Utility scales by frequency above base. Pick one and say which. |
| Interrupts, DPCs, switches | Interrupts 35.6k/s, later 60.4k/s. `Clock Interrupts/sec` 2.2k. DPCs about 1.5k/s. `% DPC Time` 0.1 to 0.2%, `% Interrupt Time` 0.1%. Context switches 53.5k/s, later 96k/s while the developer worked. |
| Memory | Available 4.7 to 4.9 GB of 15.8 GB. Page reads 6.4/s. The sibling report saw only 1.0 to 1.6 GB available earlier the same day. |
| RAPL power | `Energy Meter` counters work. Package power 54.6 to 81.6 W. I checked units by sampling `Energy` twice. 75,952,608,055 pWh over 5,010 ms is 54.6 W, which matches `Power` = 54,576.8 mW. |
| Temperatures | `Thermal Zone Information` returned no samples. There is no CPU temperature without a kernel driver. |
| DLLs | `nvml.dll` and `d3dcompiler_47.dll` exist in System32. |
| Snapshot cost | `NtQuerySystemInformation(5)` returned 530 KB for 281 processes and 4,313 threads and took 2.53 ms per call, averaged over 20 calls. One PDH collect of `GPU Engine(*)`, `GPU Process Memory(*)` and `Processor Information(*)\% DPC Time` took 0.5 ms. Formatting the 317 GPU engine values took 0.16 ms. |
| Power | On AC. Power plan "High Performance - Codex Gaming". |
| Windows Sandbox | Not installed. Windows 11 Enterprise supports it. |

## Verdict table

| # | Technique | Evidence grade | Recommendation |
|---|---|---|---|
| 1 | ETW capture of DXGI and D3D9 present events, the PresentMon method | strong | must |
| 2 | Check the capture against the fake game's own QPC log and against PresentMon | strong | must |
| 3 | Headline 1% low = 1000 / P99 frame time, average FPS = frames / time | strong, well defined | must |
| 4 | Time-integral 1% low and worst-1% average | moderate, tool-specific | could, details and CSV only |
| 5 | Stutter count from frames above 2.5x the local median | moderate, a heuristic | should |
| 6 | Time spent in `Present()` as the CPU-bound or GPU-bound signal | weak | avoid as the only signal |
| 7 | The game's GPU engine utilization from PDH as the bound signal | moderate | should |
| 8 | Display-side tracking with DxgKrnl, Win32k and DWM | strong in PresentMon, very costly to port | could, phase 2 |
| 9 | Synthetic benchmark inside a job object, with a canary and a dry run | strong method | must, dev tool only |
| 10 | Randomized blocks, A/A noise floor, paired confidence intervals | strong (Georges 2007, Mytkowicz 2009) | must |
| 11 | One boosted against one unboosted real session | placebo-grade evidence | avoid |
| 12 | Opt-in randomized "experiment mode" across real sessions | moderate, detects only large effects | could |
| 13 | Built-in game benchmarks for A/B checks | strong | should, recommend to users |
| 14 | Background CPU from `NtQuerySystemInformation` cycle counts | strong | must |
| 15 | PDH DPC, interrupt, context-switch and memory counters | moderate, tick-sampled and coarse | should |
| 16 | Per-process VRAM and spill detection through PDH and DXGI | moderate | should |
| 17 | NVML clocks, power, temperature, throttle reasons | strong, NVIDIA only | should |
| 18 | RAPL package power from `Energy Meter` | moderate | could |
| 19 | Kernel context-switch and DPC tracing for ready time and DPC latency | strong, heavy | could, diagnostic mode |
| 20 | "RAM freed" or "CPU freed" as the success metric | placebo | avoid |

## 1. What to measure

A game's experience is a sequence of frame times. Average FPS hides the long frames that people feel as stutter, and background work mostly hurts through those long frames. A background thread that takes a core for 20 ms at the wrong moment delays one frame and barely moves the average. So the core output is per-frame timing, and the headline needs a tail metric.

Which pair of timestamps defines a frame matters.

- From one `Present()` call to the next is the app's frame cadence. PresentMon 1.x calls it `MsBetweenPresents`, and CapFrameX uses it by default. It needs only runtime events. Phase 1 measures this.
- From one `Present()` return to the next is PresentMon 2's CPU frame time, `MsBetweenAppStart`. PresentMon's `CalculateCPUStart` sets a frame's CPU start to the previous present's start time plus its time in `Present()`, and `MsBetweenAppStart` equals `MsCPUBusy` + `MsCPUWait`. This also needs only runtime events, so phase 1 can report it.
- From one display change to the next, `MsBetweenDisplayChange`, is what the screen showed. It needs kernel and compositor events. That is phase 2.

With tearing allowed and no frame cap the three series usually track each other. With V-Sync, a cap, or the compositor in the path they diverge, and the display series is the truth about smoothness.

## 2. Phase 1: present events over ETW

### 2.1 Providers and events

| Provider | GUID | Events | Payload, in order |
|---|---|---|---|
| Microsoft-Windows-DXGI | `{CA11C036-0102-4A2D-A6AD-F03CFED5D3C9}` | 42 `Present_Start` (task 9, opcode 1), 43 `Present_Stop`, 55 `PresentMultiplaneOverlay_Start` (task 14), 56 `PresentMultiplaneOverlay_Stop` | 42: `pIDXGISwapChain` Pointer, `Flags` UInt32, `SyncInterval` UInt32, `DirtyRects` UInt32, `ScrollRects` UInt32. 55: `pIDXGISwapChain`, `Flags`, `SyncInterval`, `NumPlanes`, `LayerMask`. 43 and 56: `Result` UInt32. |
| Microsoft-Windows-Direct3D9 | `{783ACA0A-790E-4D7F-8451-AA850511C6B9}` | 1 `Present_Start`, 2 `Present_Stop` | 1: `pSwapchain` Pointer, `Flags` UInt32. 2: `Result` UInt32. |

All six events are version 0 and level 0, with keyword 0x8000000000000002. That is the Events keyword 0x2 plus the provider's analytic channel bit. PresentMon reads only the first three DXGI fields and treats `SyncInterval` as a signed int.

Pointer fields are 4 bytes when the game is a 32-bit process, and the header says so through `EVENT_HEADER_FLAG_32_BIT_HEADER` (0x20). In a 64-bit game `Flags` sits at payload offset 8 and `SyncInterval` at 12. In a 32-bit game they sit at 4 and 8.

DXGI also has `SwapChain_Start` (ID 10, keyword 0x8000000000000001, with width, height, swap effect and hybrid present mode) and `ResizeBuffers_Start` (45). PresentMon enables them only for hybrid-present tracking. Phase 1 does not need them.

Coverage. D3D9 and D3D9Ex come through the Direct3D9 provider. D3D10, D3D11 and D3D12 come through DXGI. Vulkan and OpenGL games that present straight through the driver emit no DXGI events. NVIDIA's control panel has a "Vulkan/OpenGL present method" option that can layer them on a DXGI swap chain, and then the events appear (from my own knowledge, not re-checked here). PresentMon catches the rest through DxgKrnl as runtime "Other", which is phase 2. When a known game produces no present events for 10 seconds while it owns the foreground window, say "frame timing is not available for this game" instead of showing zeros.

### 2.2 How PresentMon sets up its session

From `PresentData/PresentMonTraceSession.cpp`:

- `StartTraceW` gets `Wnode.BufferSize` = the size of the properties struct plus a name buffer, `Wnode.ClientContext` = the timestamp type (QPC by default), `Wnode.Flags` = `WNODE_FLAG_TRACED_GUID`, `LogFileMode` = `EVENT_TRACE_REAL_TIME_MODE`, `BufferSize` = 64 KB, `MinimumBuffers` = 32, `MaximumBuffers` = 1024. `FlushTimer` stays 0. It leaves `Wnode.Guid` empty and reads back the GUID that ETW generated.
- `OpenTraceW` gets `PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_RAW_TIMESTAMP | PROCESS_TRACE_MODE_REAL_TIME` and `LoggerName` = the session name.
- Each provider gets an `EVENT_FILTER_EVENT_ID` filter with `FilterIn` = TRUE and the wanted IDs, inside `ENABLE_TRACE_PARAMETERS` version 2 with `EnableProperty` = `EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0` and `SourceId` = the session GUID. Level is the highest level among the listed events, MatchAnyKeyword the OR of their keywords and MatchAllKeyword the AND. A code comment warns that `EnableTraceEx2` fails unless the filter `Size` agrees with `Count`. The ID filter is used on Windows 8.1 and later.
- After `OpenTraceW`, the timestamp type comes from `LogfileHeader.ReservedFlags`. For QPC the frequency is `LogfileHeader.PerfFreq`, with 10,000,000 as the fallback if it reads 0. For real-time sessions it anchors QPC to wall time by averaging two QPC reads taken around `GetSystemTimeAsFileTime`.
- Stop disables every provider (`EnableTraceEx2` with `EVENT_CONTROL_CODE_DISABLE_PROVIDER`), calls `ControlTraceW(QUERY)` to read `EventsLost` and buffer losses, calls `ControlTraceW(STOP)`, then `CloseTrace`.
- The console app's default session name is "PresentMon". `--stop_existing_session` stops a running session of that name first. `--terminate_existing_session` stops it and exits.

From `PresentData/PresentMonTraceConsumer.cpp`:

- `RuntimePresentStart` returns early when `Flags & DXGI_PRESENT_TEST`. The comment says PRESENT_TEST does not present and is only used to check whether the app is still full screen.
- `RuntimePresentStop` finds the present by thread ID. The comment says "Present_Start and Present_Stop happen on the same thread". `TimeInPresent` = stop timestamp minus start timestamp. A failed HRESULT sets `PresentFailed`. For DXGI, `DXGI_STATUS_OCCLUDED`, `DXGI_STATUS_MODE_CHANGE_IN_PROGRESS` and `DXGI_STATUS_NO_DESKTOP_ACCESS` mark the present Discarded. For D3D9, `S_PRESENT_OCCLUDED` does. With display tracking off, the remaining presents complete as Presented.
- The D3D9 handler translates D3D9 flags into DXGI meanings (`D3DPRESENT_DONOTFLIP` becomes DO_NOT_SEQUENCE, `D3DPRESENT_DONOTWAIT` becomes DO_NOT_WAIT, `D3DPRESENT_FLIPRESTART` becomes RESTART) and reads `D3DPRESENT_FORCEIMMEDIATE` as sync interval 0. This matters because `D3DPRESENT_DONOTWAIT` is 0x1, the same bit as `DXGI_PRESENT_TEST`. Apply the TEST check to DXGI events only.

### 2.3 Light Feather's session

| Setting | Value | Reason |
|---|---|---|
| Session name | `LightFeather-FrameCapture`, fixed | The StartTraceW page asks for a descriptive, fixed name with no random digits, and asks components to clean up their own orphaned session instead of starting a second one. |
| Lifetime | Start when Smart Boost detects a game. Stop when the game exits or when Light Feather restores. | The same page calls cross-process sessions "a limited system resource" and asks controllers to run them only while needed. |
| `Wnode.ClientContext` | 1, QPC | Frame math wants QPC ticks. The WNODE_HEADER page recommends QPC when a consumer merges events from different buffers. |
| `LogFileMode` | `EVENT_TRACE_REAL_TIME_MODE` (0x100) | No file on disk. |
| `BufferSize` | 64 KB | Same as PresentMon. |
| `MinimumBuffers` | 0 | ETW raises it to 2 per logical processor, 32 buffers here. |
| `MaximumBuffers` | 128 | Caps the session at 8 MB. Read `EventsLost` at stop and raise the cap only if it is ever non-zero. |
| `FlushTimer` | 1 s while a live readout is on screen, otherwise 5 s | Real-time sessions treat 0 as 1 s. Microsoft suggests 5 to 10 s to cut overhead. |
| Optional | `EVENT_TRACE_USE_PAGED_MEMORY` (0x01000000, value checked in the SDK) | Keeps the buffers out of nonpaged pool. Only user-mode providers can log to such a session, so drop it in phase 2 when DxgKrnl joins. The behavior is from my knowledge of the logging-mode constants page, not re-checked in this session. |
| Providers | DXGI with IDs {42, 43, 55, 56}, D3D9 with IDs {1, 2} | |
| `EnableTraceEx2` | Level 5, MatchAny 0x8000000000000002, MatchAll 0, Timeout 0, the ID filter, `IGNORE_KEYWORD_0` | Level-0 events pass any level filter, so 5 is safe. Timeout 0 returns without waiting for provider callbacks. |
| Process filter | Optional `EVENT_FILTER_TYPE_PID` (0x80000004), at most 8 PIDs, once the game is known | Drops events from browsers and other apps that present. I did not test it. Keep the PID check in the callback anyway. A new `EnableTraceEx2` call replaces the provider's whole filter set, so pass the ID filter and the PID filter together. |
| Journal | Write the session name into `active.json` before `StartTraceW` | A real-time session survives the process that started it, and the EnableTraceEx2 page says a provider stays enabled if the controller exits without disabling it. Restore must stop it. |

Who may run this. The ETW pages say administrators, members of Performance Log Users, and services running as LocalSystem, LocalService or NetworkService can start sessions, enable providers on them and consume events in real time. Light Feather runs elevated and qualifies.

Start sequence:

1. `ControlTraceW(0, "LightFeather-FrameCapture", props, EVENT_TRACE_CONTROL_STOP)`. `ERROR_WMI_INSTANCE_NOT_FOUND` (4201) means there was no orphan. Success means an earlier run crashed, so log it. Only one Light Feather instance may run, or this step kills the other instance's capture.
2. `StartTraceW`. On `ERROR_ALREADY_EXISTS` (183) repeat step 1 once and retry. On `ERROR_ACCESS_DENIED` (5) disable frame capture. On `ERROR_NO_SYSTEM_RESOURCES` (1450) tell the user that the system is out of trace sessions. Most systems allow 64 loggers. The limit is the `EtwMaxLoggers` value under `HKLM\SYSTEM\CurrentControlSet\Control\WMI`, and the StartTraceW page says a program or driver must not change it.
3. Read the generated session GUID from `Wnode.Guid` at offset 24.
4. `EnableTraceEx2` for DXGI, then for D3D9. `ERROR_NO_SYSTEM_RESOURCES` here means eight sessions already have the provider enabled, which is the documented limit for manifest providers. Several frame tools running at once (PresentMon, CapFrameX, FrameView, overlays) can reach it. Report "another frame-capture tool is running" and continue without frame data.
5. `OpenTraceW`. Check for `INVALID_PROCESSTRACE_HANDLE` (all ones on x64). Read `ReservedFlags`, expect 1, and `PerfFreq`.
6. Start a background thread that calls `ProcessTrace`, which blocks until the session ends.

Stop sequence: disable both providers, `ControlTraceW(QUERY)` and read `EventsLost` (offset 88) and `RealTimeBuffersLost` (offset 100), `ControlTraceW(STOP)`, `CloseTrace(traceHandle)`, then join the `ProcessTrace` thread with a timeout. `CloseTrace` returns `ERROR_CTX_CLOSE_PENDING` (7007) while `ProcessTrace` is still running. The CloseTrace page calls that success, and `ProcessTrace` returns after delivering the events already queued. Remove the session from the journal last.

### 2.4 Struct layouts

Byte offsets from the SDK probes. Light Feather builds AnyCPU with `Prefer32Bit` false, so it runs as a 64-bit process on 64-bit Windows. On 32-bit Windows 10 either turn frame capture off or use the x86 column.

`EVENT_TRACE_PROPERTIES`, 120 bytes on both. The session name and log file name go after it in the same allocation.

| Field | x64 | x86 |
|---|---|---|
| `Wnode.BufferSize` | 0 | 0 |
| `Wnode.Guid` | 24 | 24 |
| `Wnode.ClientContext` | 40 | 40 |
| `Wnode.Flags` | 44 | 44 |
| `BufferSize` | 48 | 48 |
| `MinimumBuffers` | 52 | 52 |
| `MaximumBuffers` | 56 | 56 |
| `LogFileMode` | 64 | 64 |
| `FlushTimer` | 68 | 68 |
| `EventsLost` | 88 | 88 |
| `RealTimeBuffersLost` | 100 | 100 |
| `LoggerThreadId` | 104 | 104 |
| `LogFileNameOffset` | 112 | 108 |
| `LoggerNameOffset` | 116 | 112 |

`EVENT_TRACE_LOGFILEW`, 448 bytes on x64 and 416 on x86. `LogfileHeader` is a `TRACE_LOGFILE_HEADER` of 280 bytes on x64 and 272 on x86.

| Field | x64 | x86 |
|---|---|---|
| `LogFileName` | 0 | 0 |
| `LoggerName` | 8 | 4 |
| `ProcessTraceMode` | 28 | 20 |
| `CurrentEvent` | 32 | 24 |
| `LogfileHeader` | 120 | 112 |
| `LogfileHeader.PointerSize` | 164 | 156 |
| `LogfileHeader.PerfFreq` | 376 | 360 |
| `LogfileHeader.StartTime` | 384 | 368 |
| `LogfileHeader.ReservedFlags` | 392 | 376 |
| `BufferCallback` | 400 | 384 |
| `EventsLost` | 416 | 396 |
| `EventRecordCallback` | 424 | 400 |
| `IsKernelTrace` | 432 | 404 |
| `Context` | 440 | 408 |

Inside `TRACE_LOGFILE_HEADER`: `TimerResolution` 24, `PointerSize` 44, `CpuSpeedInMHz` 52, `BootTime` 248 (x86 240), `PerfFreq` 256 (248), `StartTime` 264 (256), `ReservedFlags` 272 (264), `BuffersLost` 276 (268).

`EVENT_RECORD`, 112 bytes on x64 and 104 on x86. It starts with the 80-byte `EVENT_HEADER`.

| Field | x64 | x86 |
|---|---|---|
| `EventHeader.Size` | 0 | 0 |
| `EventHeader.Flags` | 4 | 4 |
| `EventHeader.ThreadId` | 8 | 8 |
| `EventHeader.ProcessId` | 12 | 12 |
| `EventHeader.TimeStamp` | 16 | 16 |
| `EventHeader.ProviderId` | 24 | 24 |
| `EventDescriptor.Id` | 40 | 40 |
| `EventDescriptor.Version` | 42 | 42 |
| `EventDescriptor.Channel`, `Level`, `Opcode` | 43, 44, 45 | same |
| `EventDescriptor.Task` | 46 | 46 |
| `EventDescriptor.Keyword` | 48 | 48 |
| `EventHeader.ActivityId` | 64 | 64 |
| `BufferContext` (4 bytes) | 80 | 80 |
| `ExtendedDataCount` | 84 | 84 |
| `UserDataLength` | 86 | 86 |
| `ExtendedData` | 88 | 88 |
| `UserData` | 96 | 92 |
| `UserContext` | 104 | 96 |

`ENABLE_TRACE_PARAMETERS`, 48 bytes on x64 and 36 on x86: `Version` 0, `EnableProperty` 4, `ControlFlags` 8, `SourceId` 12, `EnableFilterDesc` 32 (x86 28), `FilterDescCount` 40 (x86 32).

`EVENT_FILTER_DESCRIPTOR`, 16 bytes on both: `Ptr` 0 as a ULONGLONG, `Size` 8, `Type` 12.

`EVENT_FILTER_EVENT_ID`: `FilterIn` BOOLEAN 0, `Reserved` 1, `Count` USHORT 2, `Events[]` USHORT from 4. Its size is 4 + 2 x count.

Constants:

| Name | Value |
|---|---|
| `WNODE_FLAG_TRACED_GUID` | 0x00020000 |
| `EVENT_TRACE_REAL_TIME_MODE` | 0x00000100 |
| `EVENT_TRACE_NO_PER_PROCESSOR_BUFFERING` | 0x10000000 |
| `EVENT_TRACE_SYSTEM_LOGGER_MODE` | 0x02000000 |
| `PROCESS_TRACE_MODE_REAL_TIME` | 0x00000100 |
| `PROCESS_TRACE_MODE_RAW_TIMESTAMP` | 0x00001000 |
| `PROCESS_TRACE_MODE_EVENT_RECORD` | 0x10000000 |
| `EVENT_TRACE_CONTROL_QUERY`, `STOP`, `UPDATE`, `FLUSH` | 0, 1, 2, 3 |
| `EVENT_CONTROL_CODE_DISABLE_PROVIDER`, `ENABLE_PROVIDER`, `CAPTURE_STATE` | 0, 1, 2 |
| `TRACE_LEVEL_INFORMATION`, `TRACE_LEVEL_VERBOSE` | 4, 5 |
| `ENABLE_TRACE_PARAMETERS_VERSION_2` | 2 |
| `EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0` | 0x10 |
| `EVENT_FILTER_TYPE_EVENT_ID` | 0x80000200 |
| `EVENT_FILTER_TYPE_PID` | 0x80000004 |
| `EVENT_FILTER_TYPE_EXECUTABLE_NAME` | 0x80000008 |
| `MAX_EVENT_FILTER_PID_COUNT`, `MAX_EVENT_FILTER_EVENT_ID_COUNT` | 8, 64 |
| `EVENT_HEADER_FLAG_EXTENDED_INFO`, `32_BIT_HEADER`, `64_BIT_HEADER`, `PROCESSOR_INDEX` | 0x1, 0x20, 0x40, 0x200 |
| `INVALID_PROCESSTRACE_HANDLE` | 0xFFFFFFFFFFFFFFFF on x64, 0x00000000FFFFFFFF on x86 |
| `ERROR_ACCESS_DENIED`, `ERROR_ALREADY_EXISTS`, `ERROR_CANCELLED`, `ERROR_NO_SYSTEM_RESOURCES`, `ERROR_WMI_INSTANCE_NOT_FOUND`, `ERROR_CTX_CLOSE_PENDING` | 5, 183, 1223, 1450, 4201, 7007 |
| `DXGI_PRESENT_TEST`, `DO_NOT_SEQUENCE`, `RESTART`, `DO_NOT_WAIT`, `ALLOW_TEARING` | 0x1, 0x2, 0x4, 0x8, 0x200 |
| `DXGI_STATUS_OCCLUDED`, `NO_DESKTOP_ACCESS`, `MODE_CHANGE_IN_PROGRESS` | 0x087A0001, 0x087A0005, 0x087A0008 |
| `S_PRESENT_OCCLUDED` (D3D9) | 0x08760868 |

### 2.5 C# implementation sketch

This is the x64 path. It uses raw buffers with `Marshal.Read*` and `Marshal.Write*` at the offsets above, which avoids unions and nested-struct marshaling. At startup assert `IntPtr.Size == 8` and turn the feature off otherwise.

```csharp
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class FrameCapture
{
    const string SessionName = "LightFeather-FrameCapture";
    static readonly Guid DxgiGuid = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    static readonly Guid D3d9Guid = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    // advapi32 forwards these to sechost.dll on Windows 8.1 and later.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint ControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint EnableTraceEx2(ulong sessionHandle, ref Guid providerId, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeoutMs, IntPtr enableParameters);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern ulong OpenTraceW(IntPtr logfile);                  // 448-byte EVENT_TRACE_LOGFILEW

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint ProcessTrace([In] ulong[] handles, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint CloseTrace(ulong traceHandle);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void EventRecordCallback(IntPtr eventRecord);

    // A static field keeps the delegate alive while native code holds its pointer.
    static readonly EventRecordCallback s_callback = OnEvent;

    const int PropsSize = 120, NameChars = 1024, FileChars = 260;
    const int PropsTotal = PropsSize + (NameChars + FileChars) * 2;

    static ulong s_session, s_trace;
    static IntPtr s_logfile, s_loggerName;
    static long s_qpcFrequency;
    static int s_eventsLost, s_realTimeBuffersLost, s_callbackErrors;
    static Thread s_thread;

    static IntPtr NewProps(bool forStart)
    {
        IntPtr p = Marshal.AllocHGlobal(PropsTotal);
        Marshal.Copy(new byte[PropsTotal], 0, p, PropsTotal);        // zero the buffer
        Marshal.WriteInt32(p, 0, PropsTotal);                        // Wnode.BufferSize
        Marshal.WriteInt32(p, 40, 1);                                // Wnode.ClientContext = QPC
        Marshal.WriteInt32(p, 44, 0x00020000);                       // Wnode.Flags = WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 116, PropsSize);                       // LoggerNameOffset
        if (forStart)
        {
            Marshal.WriteInt32(p, 48, 64);                           // BufferSize, KB
            Marshal.WriteInt32(p, 52, 0);                            // MinimumBuffers, ETW uses 2 per CPU
            Marshal.WriteInt32(p, 56, 128);                          // MaximumBuffers, 8 MB cap
            Marshal.WriteInt32(p, 64, 0x00000100);                   // LogFileMode = EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);                            // FlushTimer, seconds
            // LogFileNameOffset (112) stays 0: no log file
        }
        else
        {
            Marshal.WriteInt32(p, 112, PropsSize + NameChars * 2);   // room for a returned file name
        }
        return p;
    }

    // ENABLE_TRACE_PARAMETERS (48 bytes) + one EVENT_FILTER_DESCRIPTOR (16) + EVENT_FILTER_EVENT_ID.
    static IntPtr NewEnableParams(Guid sessionGuid, ushort[] ids)
    {
        int filterSize = 4 + 2 * ids.Length;                         // Size must agree with Count
        int total = 48 + 16 + filterSize;
        IntPtr p = Marshal.AllocHGlobal(total);
        Marshal.Copy(new byte[total], 0, p, total);
        IntPtr desc = p + 48, filter = p + 64;
        Marshal.WriteByte(filter, 0, 1);                             // FilterIn = TRUE
        Marshal.WriteInt16(filter, 2, (short)ids.Length);            // Count
        for (int i = 0; i < ids.Length; i++) Marshal.WriteInt16(filter, 4 + 2 * i, (short)ids[i]);
        Marshal.WriteInt64(desc, 0, filter.ToInt64());               // Ptr
        Marshal.WriteInt32(desc, 8, filterSize);                     // Size
        Marshal.WriteInt32(desc, 12, unchecked((int)0x80000200));    // EVENT_FILTER_TYPE_EVENT_ID
        Marshal.WriteInt32(p, 0, 2);                                 // ENABLE_TRACE_PARAMETERS_VERSION_2
        Marshal.WriteInt32(p, 4, 0x10);                              // EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0
        Marshal.Copy(sessionGuid.ToByteArray(), 0, p + 12, 16);      // SourceId
        Marshal.WriteIntPtr(p, 32, desc);                            // EnableFilterDesc
        Marshal.WriteInt32(p, 40, 1);                                // FilterDescCount
        return p;
    }

    public static bool Start()
    {
        if (IntPtr.Size != 8) return false;
        StopNamedSession();                                          // clean up an orphan from a crash
        IntPtr props = NewProps(true);
        try
        {
            uint rc = StartTraceW(out s_session, SessionName, props);
            if (rc == 183) { StopNamedSession(); rc = StartTraceW(out s_session, SessionName, props); }
            if (rc != 0) return Fail("StartTraceW", rc);             // 5, 1450: turn the feature off

            var g = new byte[16];
            Marshal.Copy(props + 24, g, 0, 16);                      // Wnode.Guid written by ETW
            var sessionGuid = new Guid(g);

            Guid dxgi = DxgiGuid, d3d9 = D3d9Guid;
            IntPtr dxgiParams = NewEnableParams(sessionGuid, new ushort[] { 42, 43, 55, 56 });
            IntPtr d3d9Params = NewEnableParams(sessionGuid, new ushort[] { 1, 2 });
            rc = EnableTraceEx2(s_session, ref dxgi, 1, 5, 0x8000000000000002UL, 0, 0, dxgiParams);
            uint rc9 = EnableTraceEx2(s_session, ref d3d9, 1, 5, 0x8000000000000002UL, 0, 0, d3d9Params);
            Marshal.FreeHGlobal(dxgiParams);                         // ETW copies the filter
            Marshal.FreeHGlobal(d3d9Params);
            if (rc != 0) { Stop(); return Fail("EnableTraceEx2 DXGI", rc); }   // 1450: eight sessions already
            if (rc9 != 0) Log("D3D9 provider not enabled", rc9);      // not fatal

            s_logfile = Marshal.AllocHGlobal(448);
            Marshal.Copy(new byte[448], 0, s_logfile, 448);
            s_loggerName = Marshal.StringToHGlobalUni(SessionName);
            Marshal.WriteIntPtr(s_logfile, 8, s_loggerName);                          // LoggerName
            Marshal.WriteInt32(s_logfile, 28, 0x00000100 | 0x00001000 | 0x10000000); // REAL_TIME | RAW_TIMESTAMP | EVENT_RECORD
            Marshal.WriteIntPtr(s_logfile, 424, Marshal.GetFunctionPointerForDelegate(s_callback));
            s_trace = OpenTraceW(s_logfile);
            if (s_trace == ulong.MaxValue) { int e = Marshal.GetLastWin32Error(); Stop(); return Fail("OpenTraceW", (uint)e); }

            int clock = Marshal.ReadInt32(s_logfile, 392);           // LogfileHeader.ReservedFlags
            long freq = Marshal.ReadInt64(s_logfile, 376);           // LogfileHeader.PerfFreq
            if (clock != 1) { Stop(); return Fail("clock is not QPC", (uint)clock); }
            s_qpcFrequency = freq > 0 ? freq : Stopwatch.Frequency;

            s_thread = new Thread(() => ProcessTrace(new[] { s_trace }, 1, IntPtr.Zero, IntPtr.Zero))
            { IsBackground = true, Name = "LF frame capture", Priority = ThreadPriority.AboveNormal };
            s_thread.Start();
            return true;
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    public static void Stop()
    {
        if (s_session != 0)
        {
            Guid dxgi = DxgiGuid, d3d9 = D3d9Guid;
            EnableTraceEx2(s_session, ref dxgi, 0, 0, 0, 0, 0, IntPtr.Zero);   // disable
            EnableTraceEx2(s_session, ref d3d9, 0, 0, 0, 0, 0, IntPtr.Zero);
            IntPtr props = NewProps(false);
            if (ControlTraceW(s_session, null, props, 0) == 0)                 // QUERY
            {
                s_eventsLost = Marshal.ReadInt32(props, 88);
                s_realTimeBuffersLost = Marshal.ReadInt32(props, 100);
            }
            ControlTraceW(s_session, null, props, 1);                          // STOP
            Marshal.FreeHGlobal(props);
            s_session = 0;
        }
        if (s_trace != 0 && s_trace != ulong.MaxValue)
        {
            CloseTrace(s_trace);                                               // 7007 means "closing", fine
            s_trace = 0;
        }
        if (s_thread != null && !s_thread.Join(5000)) Log("ProcessTrace did not return", 0);
        // Free s_logfile and s_loggerName only after the thread has returned.
    }

    static void StopNamedSession()
    {
        IntPtr props = NewProps(false);
        ControlTraceW(0, SessionName, props, 1);                               // 4201: nothing to stop
        Marshal.FreeHGlobal(props);
    }

    static readonly long DxgiLo = BitConverter.ToInt64(DxgiGuid.ToByteArray(), 0);
    static readonly long DxgiHi = BitConverter.ToInt64(DxgiGuid.ToByteArray(), 8);
    static readonly long D3d9Lo = BitConverter.ToInt64(D3d9Guid.ToByteArray(), 0);
    static readonly long D3d9Hi = BitConverter.ToInt64(D3d9Guid.ToByteArray(), 8);

    // Runs on the ProcessTrace thread. No allocation, no locks, no exception may escape.
    static void OnEvent(IntPtr rec)
    {
        try
        {
            long g0 = Marshal.ReadInt64(rec, 24), g1 = Marshal.ReadInt64(rec, 32);   // ProviderId
            bool dxgi = g0 == DxgiLo && g1 == DxgiHi;
            if (!dxgi && !(g0 == D3d9Lo && g1 == D3d9Hi)) return;

            int id = (ushort)Marshal.ReadInt16(rec, 40);
            int tid = Marshal.ReadInt32(rec, 8);
            int pid = Marshal.ReadInt32(rec, 12);
            long ts = Marshal.ReadInt64(rec, 16);                    // raw QPC ticks
            bool is32 = (Marshal.ReadInt16(rec, 4) & 0x20) != 0;     // EVENT_HEADER_FLAG_32_BIT_HEADER
            int len = (ushort)Marshal.ReadInt16(rec, 86);            // UserDataLength
            IntPtr d = Marshal.ReadIntPtr(rec, 96);                  // UserData
            int ptr = is32 ? 4 : 8;

            if (dxgi ? (id == 42 || id == 55) : id == 1)
            {
                if (len < ptr + 4) return;
                long swap = is32 ? (uint)Marshal.ReadInt32(d, 0) : Marshal.ReadInt64(d, 0);
                uint flags = (uint)Marshal.ReadInt32(d, ptr);
                int sync = dxgi && len >= ptr + 8 ? Marshal.ReadInt32(d, ptr + 4) : -1;
                Frames.OnPresentStart(pid, tid, ts, swap, flags, sync, dxgi);
            }
            else if (dxgi ? (id == 43 || id == 56) : id == 2)
            {
                if (len < 4) return;
                Frames.OnPresentStop(tid, ts, (uint)Marshal.ReadInt32(d, 0), dxgi);
            }
        }
        catch (Exception) { Interlocked.Increment(ref s_callbackErrors); }
    }
}
```

`Fail` and `Log` stand for Light Feather's own logging. Pairing starts with stops and pushes completed presents into a single-producer ring that an analysis thread drains every 250 ms:

```csharp
internal struct PresentRecord
{
    public int Pid, Tid; public long Start, Stop, SwapChain;
    public uint Flags, Result; public int SyncInterval; public bool Dxgi; public byte Status;  // 0 ok, 1 discarded, 2 failed
}

internal static class Frames
{
    const int Slots = 1024;                                   // direct-mapped on thread ID
    static readonly int[] s_tid = new int[Slots];
    static readonly PresentRecord[] s_open = new PresentRecord[Slots];

    public const int RingSize = 1 << 16;                      // 65,536 presents, 3.6 min at 300 FPS
    public static readonly PresentRecord[] Ring = new PresentRecord[RingSize];
    public static long Written, Read, Dropped, Collisions;    // Written: producer only. Read: consumer only.

    static int Slot(int tid) { return (tid >> 2) & (Slots - 1); }   // thread IDs are multiples of 4

    public static void OnPresentStart(int pid, int tid, long ts, long swap, uint flags, int sync, bool dxgi)
    {
        int i = Slot(tid);
        if (dxgi && (flags & 0x1) != 0) { if (s_tid[i] == tid) s_tid[i] = 0; return; }  // DXGI_PRESENT_TEST
        if (s_tid[i] != 0 && s_tid[i] != tid) Collisions++;
        s_tid[i] = tid;
        s_open[i] = new PresentRecord { Pid = pid, Tid = tid, Start = ts, SwapChain = swap, Flags = flags, SyncInterval = sync, Dxgi = dxgi };
    }

    public static void OnPresentStop(int tid, long ts, uint result, bool dxgi)
    {
        int i = Slot(tid);
        if (s_tid[i] != tid) return;                          // stop without a start
        s_tid[i] = 0;
        PresentRecord r = s_open[i];
        r.Stop = ts; r.Result = result;
        bool occluded = dxgi ? (result == 0x087A0001 || result == 0x087A0005 || result == 0x087A0008)
                             : result == 0x08760868;
        r.Status = (byte)((int)result < 0 ? 2 : occluded ? 1 : 0);
        long w = Written;
        if (w - Volatile.Read(ref Read) >= RingSize) { Dropped++; return; }
        Ring[w & (RingSize - 1)] = r;
        Volatile.Write(ref Written, w + 1);
    }
}
```

### 2.6 From presents to frames

The analysis thread does the rest, off the ETW thread.

- Streams. Group presents by (PID, swap chain address). The game stream is the game PID's stream with the most presents. If Smart Boost has no game PID, take the stream whose process owned the foreground window for the most time.
- Order. The ProcessTrace page says it "attempts to deliver events in order based on the event's timestamp" and lists cases where it does not, such as equal timestamps on different CPUs. Keep a 2-second reorder window. Sort each 250 ms batch by start time together with the held-back tail, release records older than the newest start minus 2 s, and count anything that arrives older than the last released record as late. Late records are counted, not used.
- Frame time. `ft = (Start[i] - Start[i-1]) * 1000.0 / qpcFrequency`, in ms. The CPU frame time is the same with `Stop` in place of `Start`. Time in `Present()` is `(Stop - Start)` of the same record.
- Exclusions. Drop TEST presents entirely, as above. Drop failed presents. When a present is Discarded because the window is occluded, end the current included span. Track foreground with `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` or a 250 ms `GetForegroundWindow` poll, stamped with QPC, and exclude intervals while the game is not in front. Intervals over 1 s are "pauses" (loading screens, alt-tab, mode changes, or real freezes). Count and list them but keep them out of the percentiles.
- Storage. Append each included frame time as a float to chunks of 16,384 values. A chunk is 64 KB, which stays below the 85 KB large-object-heap threshold. Three hours at 300 FPS is 3.2 million frames and 13 MB. Also keep 250 ms buckets (frame count, sum, max) for the graph.
- Export. Stream released records to a CSV with PresentMon 1.x column names that phase 1 can fill: `Application`, `ProcessID`, `SwapChainAddress`, `Runtime`, `SyncInterval`, `PresentFlags`, `TimeInSeconds`, `MsBetweenPresents`, `MsInPresentAPI`. Check with a sample file that CapFrameX imports it before promising that.

### 2.7 Validation

1. The fake game logs its own QPC right before `Present()` and right after it returns. Each ETW `Present_Start` should land a few microseconds after the pre-call stamp, and the two frame-time series should agree within about 0.05 ms per frame. Count frames missing on either side.
2. On a test machine, run Intel's PresentMon console app next to Light Feather on the same game, for example `PresentMon.exe --process_name <game>.exe --v1_metrics --no_track_display`. Average FPS and P99 should agree within 0.5%. Two sessions can enable DXGI at once because the limit is eight. Downloading PresentMon is the developer's call, so I did not do it here.
3. Leave the capture running through a game's alt-tab, resolution change and full-screen toggle, and check that pauses and occluded spans are excluded, not counted as frames.

## 3. Frame statistics

| Metric | Definition | Notes |
|---|---|---|
| Average FPS | 1000 x frame count / sum of frame times in ms, over included time | Not the mean of 1000/ft per frame, which overweights fast frames. |
| Percentile Pq | Nearest rank on sorted frame times: `sorted[ceil(q * n) - 1]` | CapFrameX interpolates between neighbors. Its blog says tools can differ by about 0.5 FPS on the same data. |
| 1% low, headline | 1000 / P99 | In FPS form CapFrameX calls this P1. |
| 0.1% low | 1000 / P99.9 | Show only with at least 10,000 frames. |
| Worst-1% average | 1000 / mean of the longest 1% of frames | CapFrameX's "1% low average", added in 1.7.0. Frame-count based and sensitive to outliers. |
| 1% low, integral | Sort frames longest first and add up their times until the sum reaches 1% of the total time. 1000 / the frame time at that point. | CapFrameX's time-based method, which it has used since 1.5.3 and which its blog describes as similar to MSI Afterburner. Long frames weigh by duration, so one 2-second freeze can dominate it. |
| Stutter | Frame time > 2.5 x the median of the previous 64 frames and > that median + 8 ms | CapFrameX's stuttering time uses 2.5 x the session average by default. The rolling median and the 8 ms floor are my choices, so tune them against user reports. |
| Hitch | Frame time of at least 50 ms | Always noticeable. |
| Low-FPS time | Time spent in frames slower than 25 FPS, 40 ms | CapFrameX default threshold. |
| CPU frame time | `Present()` return to `Present()` return | Equals PresentMon 2's `MsBetweenAppStart`. |
| Time in `Present()` | `Present_Stop` - `Present_Start` | Large values mean the runtime blocked, usually because the GPU or the display queue was full. A D3D12 game that waits on a frame-latency waitable object before rendering spends little time in `Present()` even when GPU-bound, which is why this is a weak signal. |

Code for the end of a session, where allocation no longer matters:

```csharp
static Summary Compute(float[] ft, int n)                     // included frame times in ms
{
    double total = 0; for (int i = 0; i < n; i++) total += ft[i];
    var s = new Summary { Frames = n, Seconds = total / 1000, AvgFps = 1000.0 * n / total };
    var sorted = new float[n]; Array.Copy(ft, sorted, n); Array.Sort(sorted);
    Func<double, double> pct = q => sorted[Math.Max(0, (int)Math.Ceiling(q * n) - 1)];
    s.P50 = pct(0.50); s.P95 = pct(0.95); s.P99 = pct(0.99);
    s.Low1 = 1000 / s.P99;
    s.Low01 = n >= 10000 ? 1000 / pct(0.999) : double.NaN;
    int k = Math.Max(1, (int)Math.Ceiling(0.01 * n)); double worst = 0;
    for (int i = n - k; i < n; i++) worst += sorted[i];
    s.Worst1Avg = 1000.0 * k / worst;
    double acc = 0, budget = 0.01 * total;
    for (int i = n - 1; i >= 0; i--) { acc += sorted[i]; if (acc >= budget) { s.Low1Integral = 1000 / sorted[i]; break; } }
    return s;
}
```

Frame caps. If the 5th to 95th percentile frame times lie within 3% of the median and the median matches the refresh rate or a round cap (30, 60, 120, 141, 144, 165, 240), label the session "capped at N FPS" and lead with lows and stutters, because a boost cannot raise a capped average. `SyncInterval` of 1 or more means the app asked for V-Sync, and `DXGI_PRESENT_ALLOW_TEARING` (0x200) in `Flags` means it allows tearing, which is what VRR and uncapped play use. Driver settings can override both, so show them as "requested by the game".

Sample size. P99 rests on the slowest 1% of frames. At 165 FPS a 60-second run has 9,900 frames, about 99 in the tail for P99 and 10 for P99.9. Frame times are autocorrelated (stutters come in clusters), so the effective sample is smaller still. Show P99.9 only above 10,000 frames and call it indicative.

Explain the units in the UI. CapFrameX's blog points out that overlays average FPS over a polling window of around 500 ms, while a 1% low converted from a single frame time reflects one frame. Users will see lows below anything their overlay showed. The same blog's author would rather show frame times than FPS for this reason. I suggest showing the 1% low in FPS (people expect it) with the frame time in the tooltip.

## 4. Phase 2: display-side tracking

What it adds: whether each frame reached the screen and for how long, the present mode (hardware independent flip, composed flip and so on), display latency, `MsBetweenDisplayChange`, Vulkan and OpenGL games through runtime "Other", and GPU busy time with GPU tracking on.

Events PresentMon enables for this:

| Provider | GUID | Events |
|---|---|---|
| Microsoft-Windows-DxgKrnl | `{802EC45A-1E99-4B83-9920-87C98277BA9D}` | `PresentHistory_Start` 171 (always). With display tracking: `Blit_Info` 166, `BlitCancel_Info` 501, `Flip_Info` 168, `IndependentFlip_Info` 266, `FlipMultiPlaneOverlay_Info` 252, `HSyncDPCMultiPlane_Info` 382, `VSyncDPCMultiPlane_Info` 273, `MMIOFlip_Info` 116, `MMIOFlipMultiPlaneOverlay_Info` 259, `Present_Info` 184, `PresentHistory_Info` 172, `PresentHistoryDetailed_Start` 215, `QueuePacket_Start` 178, `QueuePacket_Start_2` 244, `QueuePacket_Stop` 180, `VSyncDPC_Info` 17. GPU tracking adds Context, Device, HwQueue and `DmaPacket_Info` 177. Frame type adds `MMIOFlipMultiPlaneOverlay3_Info` 386. Video adds `NodeMetadata_Info` 250. All on the performance channel. Keywords: Base 0x1, Present 0x8000000. |
| Microsoft-Windows-Win32k | `{8C416C79-D49B-4F01-A467-E56D3AA8234C}` | `TokenCompositionSurfaceObject_Info` 201, `TokenStateChanged_Info` 301 with states Created 0, Pending 1, Completed 2, InFrame 3, Confirmed 4, Retired 5, Discarded 6. Input tracking: `InputDeviceRead_Stop` 73, `RetrieveInputMessage_Info` 63, `OnInputXformUpdate_Info` 225. |
| Microsoft-Windows-Dwm-Core | `{9E9BBA3C-2E38-40CB-99F4-9E8281425164}` | `SCHEDULE_PRESENT_Start` 15, `GetPresentHistory_Info` 64, `FlipChain_Pending` 69, `FlipChain_Complete` 70, `FlipChain_Dirty` 101, `SCHEDULE_SURFACEUPDATE_Info` 196 |
| Microsoft-Windows-Kernel-Process | `{22FB2CD6-0E7B-422B-A0C7-2FAD1FD0E716}` | `ProcessStart` 1, `ProcessStop` 2, plus rundown with `EVENT_CONTROL_CODE_CAPTURE_STATE` |

PresentMon also patches keywords by Windows version (some DxgKrnl events lose the Present keyword before Windows 11) and has a code comment saying "Never filter DxgKrnl events using the Performance keyword". Its consumer correlates these events per present mode across Windows versions in about 3,000 lines of C++. The event volume is far higher than phase 1, with a VSync DPC per refresh per display and queue packets per GPU submission.

My recommendation: skip it for Smart Boost v1. If display metrics become important, porting PresentMon's consumer is weeks of work plus upkeep as Windows changes event versions. PresentMon 2 also ships as a service with an API DLL for its capture application, but bundling that means a service install and several MB, which does not fit Light Feather.

## 5. Synthetic benchmark

### 5.1 Purpose and limits

Deciding which Smart Boost techniques work needs repeatable numbers. A synthetic game gives a fixed workload, ground truth from its own QPC log, and the freedom to run dozens of trials overnight. Its results transfer only partly to real games, so a winner still needs confirmation in at least one game with a built-in benchmark before it ships as a default.

### 5.2 Layout and safety

A separate project, `LightFeather.Bench.exe`, that never ships. One exe with modes:

- `--harness <plan.json>` runs an experiment and writes results.
- `--game <params>` is the fake game.
- `--noise <profile> <params>` is one noise process.
- `--canary` runs outside the job and checks that nothing touched it.

Job object. The harness creates `Local\LightFeatherBench` with `CreateJobObjectW` and sets `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` (0x2000) through `SetInformationJobObject(JobObjectExtendedLimitInformation = 9)`. `JOBOBJECT_EXTENDED_LIMIT_INFORMATION` is 144 bytes on x64 and `LimitFlags` is at offset 16. It starts every game and noise process with `CREATE_SUSPENDED` (4), calls `AssignProcessToJobObject`, then `ResumeThread`. Grandchildren inherit the job. If the harness crashes, its job handle closes and Windows kills everything in the job.

Scoped boost. Light Feather gets a hidden bench switch, for example `--bench-scope "Local\LightFeatherBench" --bench-game-pid <pid>`. It opens the job by name with `OpenJobObjectW(JOB_OBJECT_QUERY)` and routes every process action through one check: `IsProcessInJob(hProcess, hJob, out inJob)` is true and the PID is not the game. Put this check where each Win32 call happens (terminate, priority class, affinity or CPU sets, EcoQoS, memory priority, IO priority, working-set trim, suspend), not in the planner, so a planner bug cannot reach outside the job. In bench mode turn off every global action: power plan, timer resolution requests, services, registry, explorer restart, standby purge, Defender, GPU settings. Enable a global action only on a test machine and only when the plan names it.

Canary. Copy the bench exe to `%TEMP%\LightFeatherBench\bin\LFBenchCanary.exe` and start it outside the job with a light browser-like load. Every 100 ms it records its priority class, affinity, working set, power-throttling state (`GetProcessInformation(ProcessPowerThrottling)`) and memory priority, and writes a heartbeat to a shared memory section. If any value changes, the process dies, or the heartbeat stalls for more than 500 ms, the harness aborts the experiment and flags the build.

Dry run first. Run Light Feather with `--dry-run` plus the bench scope and check that the plan log names only job members. Then run for real.

Names. Noise processes run as copies named `LFBenchNoise-<profile>.exe`, never as real app names. If a technique depends on name rules, add the bench names to the rule set in bench mode.

Where it may run. On the dev machine only scoped boosts, with global actions off, after the dry run passes. Unscoped boosts and global actions belong on a spare machine or a VM. Windows Sandbox is fine for checking that an unscoped boost restores cleanly, but its virtual GPU and timer behavior make its performance numbers meaningless. It is not installed here, and enabling it is the developer's decision.

Measurement in every scenario. Light Feather's ETW capture and sampler run in all scenarios, including the clean and noise-only ones, so their overhead is the same everywhere. In scenarios without a boost Light Feather runs in observe-only mode.

### 5.3 The fake game

Threads, modeled on a job-system engine:

- The main thread pumps window messages, runs a serial simulation step, releases the workers, waits at the barrier, runs a serial "render submit" step, then presents. In CPU mode, "present" is a timestamp. In GPU mode it is a real `Present()`.
- W worker threads, W = physical cores - 1 (7 here). Each frame each worker runs an equal slice of the parallel work and arrives at a barrier that spins for 50 µs and then blocks on an event, as game job systems tend to. The frame waits for the slowest worker, so a background thread that preempts one worker delays the whole frame. In my reading this straggler effect is the main way background CPU load turns into long frames, and the fake game has to reproduce it.
- Optionally a separate render thread for engines that have one.

Work kernels, deterministic and seeded:

- ALU work: integer hashing and float math over small arrays that stay in L1 and L2.
- Memory work: a pointer chase through a random cyclic permutation over K MB. K = 16 fits the 24 MB L3 of the i7-11800H. K = 48 spills to DRAM. This makes the game sensitive to cache pollution from other processes, which priority changes cannot fix but closing processes can.

Calibration. Before the first block, with no noise, time one unit of each kernel and choose unit counts so a clean frame takes the target, for example 2 ms serial plus 5 ms parallel. Keep the counts fixed for the whole experiment and save them with the results. Recalibrating per scenario would erase the effect under test.

Pacing modes:

- Uncapped. Measures throughput and tails.
- Capped, for example at 120 FPS. Wait on a high-resolution waitable timer until 0.5 ms before the deadline, then spin on QPC. `CreateWaitableTimerExW(NULL, NULL, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (0x2), TIMER_ALL_ACCESS (0x1F0003))` needs Windows 10 1803 or later. Measure deadline misses (frames later than 1.5x the target) and the 1% low. Many players cap FPS, and there boost effects show only in the tail.
- Never pace with `Thread.Sleep`. Its precision depends on whatever timer resolution some other process requested.

Window and scheduling class:

- Create a real top-level window, borderless at 1280x720 or full screen, and keep it in front and visible. The QoS page says Windows classes processes that own windows by state: in focus is High, visible but not focused is Medium, minimized or fully occluded is Low. The timeBeginPeriod page adds that on Windows 11 a minimized or occluded window owner may lose its timer resolution request. A fake game without a focused window would run under the wrong policy.
- Do not call `SetProcessInformation(ProcessPowerThrottling)` by default. Leave QoS to Windows, as a game that never calls the API would. An explicit HighQoS request (`Version` 1, `ControlMask` 0x1, `StateMask` 0) would hide the effect of any technique that changes QoS. Offer it as an experiment option.
- Run on AC power. On battery Windows may drop a foreground app to Medium QoS after a period with no input, and the QoS page warns that automated tests can trigger this. The documented switch (`HKLM\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling\DisableUserPresenceQos` = 1) is a system change, so it is not an option on the dev machine.

Managed-code hygiene:

- No allocation in the frame loop. Preallocate everything, use struct arrays, no LINQ, no boxing, no string formatting, no per-frame delegates. Read `GC.CollectionCount(0)` before and after each run. Any collection invalidates the run.
- Set `GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency` as a second guard.
- Warm up for 10 s so JIT, caches and clocks settle.
- Do not pin threads to cores. Real games mostly do not, and pinning hides the scheduler effects a boost might change.

Per-frame record, preallocated and written to CSV after the run: QPC at frame start, simulation end, barrier release, present call and present return; main-thread cycles for the frame from `QueryThreadCycleTime(GetCurrentThread())`, compared only between frames since Microsoft says not to convert cycles to time; the latest worker's arrival minus the earliest; and how many workers had to block instead of spin.

GPU mode, optional. D3D11 through raw COM vtables, no wrapper library. Indices and IIDs below were printed from the SDK headers.

1. `CreateDXGIFactory2(0, IID_IDXGIFactory6, out factory)`. `IID_IDXGIFactory6` = `{C1B6694F-FF09-44A9-B03C-77900A0A1D17}`.
2. `IDXGIFactory6::EnumAdapterByGpuPreference` (vtable 29) with index 0, `DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE` (2) and `IID_IDXGIAdapter1` = `{29038F61-3839-4626-91FD-086879011A05}`. On this Optimus laptop that picks the RTX GPU. Native games do this by exporting `NvOptimusEnablement`, which a .NET exe cannot do.
3. `D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN (0), IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT (0x20), {D3D_FEATURE_LEVEL_11_0 (0xB000)}, 1, D3D11_SDK_VERSION (7), out device, out level, out context)`. The driver type must be UNKNOWN when an adapter is passed.
4. `IDXGIFactory2::CreateSwapChainForHwnd` (15) with a 48-byte `DXGI_SWAP_CHAIN_DESC1`: Width 0, Height 4, Format 8 = 87 (B8G8R8A8_UNORM), Stereo 12 = 0, SampleDesc 16 = {1, 0}, BufferUsage 24 = 0x20, BufferCount 28 = 3, Scaling 32 = 0 (STRETCH), SwapEffect 36 = 4 (FLIP_DISCARD), AlphaMode 40 = 0, Flags 44 = 0x800 (ALLOW_TEARING; retry with 0 if creation fails). `IDXGIFactory::MakeWindowAssociation` (8) with `DXGI_MWA_NO_ALT_ENTER` (2).
5. `IDXGISwapChain::GetBuffer` (9) with `IID_ID3D11Texture2D` = `{6F15AAF2-D208-4E89-9AB4-489535D34F9C}`, then `ID3D11Device::CreateRenderTargetView` (9).
6. `D3DCompile` from System32's `d3dcompiler_47.dll` for a full-screen-triangle vertex shader (positions from `SV_VertexID`) and a pixel shader that loops L times over some math, with `D3DCOMPILE_OPTIMIZATION_LEVEL3` (0x8000). Read the bytecode through `ID3D10Blob::GetBufferPointer` (3) and `GetBufferSize` (4), then `CreateVertexShader` (12) and `CreatePixelShader` (15).
7. A constant buffer for L and time: `CreateBuffer` (3) with a 24-byte `D3D11_BUFFER_DESC` (BindFlags at 8 = `D3D11_BIND_CONSTANT_BUFFER` 4, Usage `DEFAULT` 0), updated by `UpdateSubresource` (48) and bound by `PSSetConstantBuffers` (16).
8. Each frame: `OMSetRenderTargets` (33), `RSSetViewports` (44, a 24-byte `D3D11_VIEWPORT`), `IASetPrimitiveTopology` (24, TRIANGLELIST = 4), `VSSetShader` (11), `PSSetShader` (9), `Draw` (13) with 3 vertices, then `IDXGISwapChain::Present` (8) with (0, `DXGI_PRESENT_ALLOW_TEARING` 0x200) uncapped or (1, 0) for V-Sync.
9. GPU time per frame: `CreateQuery` (24) with `D3D11_QUERY_TIMESTAMP_DISJOINT` (3) and `D3D11_QUERY_TIMESTAMP` (2), `Begin` (27), `End` (28), and `GetData` (29) two or three frames later. `D3D11_QUERY_DATA_TIMESTAMP_DISJOINT` is 16 bytes, `Frequency` then `Disjoint` at 8.
10. VRAM pressure knob: N textures of 64 MB from `ID3D11Device::CreateTexture2D` (5), each with a view from `CreateShaderResourceView` (7), bound with `ID3D11DeviceContext::PSSetShaderResources` (8) and sampled every frame so they stay resident. A compute pass (`CSSetShader` 69, `CSSetUnorderedAccessViews` 68, `Dispatch` 41) that reads the buffers works too.

Read each function pointer once with `Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size)`, wrap it with `Marshal.GetDelegateForFunctionPointer`, and cache the delegate. Calls with blittable arguments do not allocate. GPU mode makes the fake game emit real DXGI present events, which is how the ETW capture gets checked end to end.

### 5.4 Noise profiles

| Profile | Imitates | Implementation | Default load |
|---|---|---|---|
| browser | Tabs with timers, video, ads | 4 threads. Each waits on a high-resolution waitable timer for an exponential interval with a 16 ms mean, then runs a CPU burst drawn from a log-normal with a 1 ms median and sigma 1.0. 2% of bursts are 30 to 80 ms long tasks. Calls `timeBeginPeriod(1)`. | 0.5 to 1 core, spiky |
| updater | Launcher patching, compiling, unpacking | 2 to 4 threads of hashing and memcpy over 64 MB buffers at normal priority | 2 to 4 cores, steady |
| indexer | Search indexing, antivirus scans | 2 threads at idle priority in background mode (`SetPriorityClass(PROCESS_MODE_BACKGROUND_BEGIN = 0x00100000)`), reading files and hashing them | low CPU, steady IO |
| disk | Downloads, shader caches, cloud sync | One sequential writer and one 4 KB random reader with `FILE_FLAG_NO_BUFFERING` (0x20000000), `FILE_FLAG_WRITE_THROUGH` (0x80000000) and `FILE_FLAG_DELETE_ON_CLOSE` (0x04000000), sector-aligned buffers from `VirtualAlloc`, files under `%TEMP%\LightFeatherBench`, 1 GB cap, 100 MB/s rate limit | IO bound |
| memory | A browser with hundreds of tabs | Allocate and touch 64 MB chunks until `Available MBytes` reaches a floor, hold, and re-touch 10% per second | Off by default. On the dev machine the floor must stay at 3 GB or more. |
| wakeups | Peripheral and RGB utilities, chat apps | 32 to 64 threads that each wait 1 ms on a high-resolution timer and then do about 20 µs of work | 32k to 64k wakeups/s |
| gpu | Video playback, animated wallpaper | A second D3D11 window rendering a shader load at 60 FPS, plus an optional VRAM allocation | GPU and VRAM |

Notes on timers. Since Windows 10 2004 a `timeBeginPeriod` call no longer guarantees higher resolution for other processes, but Bruce Dawson measured that it still raises the global timer interrupt rate. On Windows 11 a window owner that is minimized or occluded may have its request ignored, so the browser profile has no window and keeps its request. The dev machine already runs at 1.0 ms because some process asked for it. Record `NtQueryTimerResolution` at the start of every run.

Notes on scale. This machine showed 53k to 96k context switches per second and 35k to 60k interrupts per second during normal desktop work. The wakeups profile adds load of the same order, which is realistic, not extreme.

### 5.5 Scenarios

| ID | Game | Noise | Boost | Question |
|---|---|---|---|---|
| S0 | yes | none | none | Baseline. On the dev machine this is "as is", with the developer's own apps still running. |
| S1 | yes | profile mix | none | How much does the noise hurt? |
| S2.x | yes | same mix | technique x only | How much of the damage does x remove? One variant per technique. |
| S2.all | yes | same mix | full Smart Boost | The combined effect |
| S3.x | yes | none | technique x only | Does x hurt a clean system? |
| A/A | yes | same mix | none, run twice | The noise floor of the method |

### 5.6 Protocol

- Thermal soak. Run S1 for 3 minutes before the first block so the laptop reaches steady temperature. Log CPU package power, CPU frequency and GPU temperature throughout.
- Blocks. One block runs every scenario once in a seeded random order. Record the seed and the order. Use 8 to 10 blocks.
- One run: start the noise and wait 15 s for steady state; start the game; Light Feather detects it and applies the boost (S2, S3); warm up 10 s; measure 60 s; stop the game; Light Feather restores; stop the noise; wait 5 s. Processes the boost closed stay closed until the next run starts fresh ones.
- Environment held fixed for the whole experiment: AC power, power plan, the vendor thermal mode (Alienware Command Center or similar), display mode and refresh rate, game window focused, no user input. Overnight runs avoid the developer's own activity, which otherwise adds drift.
- Validity rules, fixed before the experiment: a run is invalid if the game lost focus, the canary tripped, ETW lost events, the game had a GC collection, or Windows maintenance processes (Defender scan, Windows Update, `TiWorker.exe`) used more than one core-second during the measured minute. Invalid runs are repeated at the end of their block, never silently dropped.

### 5.7 Statistics

- Per run, compute average FPS, P99 frame time, stutters per minute, and deadline misses in capped mode.
- Pair within each block. For technique x, `d_b = ln(m[S2.x, b] / m[S1, b])`. The log ratio turns effects into symmetric percentages: 100 x d is close to the percent change for small effects.
- Estimate with the Hodges-Lehmann estimator (the median of all pairwise averages of the d values) or the plain median. For a 95% interval, bootstrap over blocks with 10,000 resamples, or use the exact Wilcoxon signed-rank interval.
- Test with the Wilcoxon signed-rank test. With n blocks the smallest possible two-sided p is 2 / 2^n: 0.0625 for 5 blocks, which can never reach 0.05, 0.031 for 6, and 0.0078 for 8.
- A/A first. Running S1 against S1 in the same design gives the spread of d when nothing changed, sigma_d. The smallest effect the experiment can detect at 80% power and alpha 0.05 is about (1.96 + 0.84) x sigma_d / sqrt(n). Solving for n gives n = ((1.96 + 0.84) x sigma_d / delta)^2. With sigma_d = delta = 3% that is 7.8, so 8 blocks.
- Practical significance. Decide the bar before running, for example "P99 improves by at least 3% or stutters per minute fall by at least 20%", and ship a technique only if the lower end of its interval clears the bar and S3.x shows no harm (the upper end of the harm interval stays under 1%).
- Recovery fraction. For a metric where lower is better, such as P99, `R = (m[S1] - m[S2.x]) / (m[S1] - m[S0])` is the share of the noise damage that x removes. Bootstrap its interval over blocks. Report it only when S1 is clearly worse than S0, because the ratio blows up when the denominator is small.
- Many techniques mean many tests. Apply Holm-Bonferroni across the techniques in one experiment, or treat the first experiment as exploratory and confirm the winners in a fresh run with new seeds and a new block order.
- Never bootstrap single frames. Frames within a run are autocorrelated and a frame-level bootstrap makes intervals far too narrow. Resample runs. For P99.9, pool frames across a scenario's runs for the point estimate, and still resample blocks for the interval.
- Background: Georges, Buytaert and Eeckhout show that common benchmarking methods (best run, single runs, no intervals) "can be misleading, and can even lead to incorrect conclusions", and argue for confidence intervals over repeated runs. Mytkowicz and colleagues show that innocuous setup details bias results and recommend setup randomization and causal analysis. Randomized block order and fresh seeds are this design's answer to both.

### 5.8 What the benchmark can and cannot say

It can rank techniques against the same controlled noise, find harmful ones, and measure mechanisms in isolation (core contention, cache pollution, timer storms, IO, memory pressure, VRAM pressure). It cannot say how much a real game gains on a user's PC, since that depends on the game's threading and on what the user runs. For that, use built-in game benchmarks, section 7.5.

## 6. System metrics during a session

### 6.1 Sampler

One background thread at normal priority wakes once per second and takes:

1. `NtQuerySystemInformation(SystemProcessInformation = 5)` into a reusable 1 MB buffer. On `STATUS_INFO_LENGTH_MISMATCH` (0xC0000004) grow it to the returned length plus 64 KB. It needs no process handles, so protected processes are included.
2. `QueryIdleProcessorCycleTime(ref uint bufferLength, ulong[] idleCycles)` for per-CPU idle cycles.
3. One `PdhCollectQueryData` on a query built with `PdhAddEnglishCounterW`, so counter paths work on any Windows language. Rate counters need two collects before they give a value. Read wildcard counters with the two-call `PdhGetFormattedCounterArrayW` pattern (the first call returns `PDH_MORE_DATA`, 0x800007D2, with the needed size) and skip items whose `CStatus` is not 0 (valid) or 1 (new data). `PDH_FMT_COUNTERVALUE_ITEM_W` is 24 bytes on x64: name pointer at 0, `CStatus` at 8, the double at 16 (with `PDH_FMT_DOUBLE` 0x200, plus `PDH_FMT_NOCAP100` 0x8000 for counters that can exceed 100). I expect wildcard counters to pick up processes that start mid-session on the next collect, but I did not test it. Check with a game started after the query.
4. NVML on NVIDIA systems.

Measured cost on this machine: 2.53 ms for step 1, 0.5 ms for a heavy PDH collect, 0.16 ms to format the GPU engine array. About 3 ms of CPU per second, or 0.02% of the 16 logical CPUs. Run the sampler in every scenario so its cost is the same everywhere.

### 6.2 Background CPU

`SYSTEM_PROCESS_INFORMATION` is 256 bytes on x64. Offsets were checked against winternl.h, field names follow phnt's `ntexapi.h`.

| Field | Offset |
|---|---|
| `NextEntryOffset` | 0 |
| `NumberOfThreads` | 4 |
| `WorkingSetPrivateSize` | 8 |
| `HardFaultCount` | 16 |
| `NumberOfThreadsHighWatermark` | 20 |
| `CycleTime` | 24 |
| `CreateTime` | 32 |
| `UserTime` | 40 |
| `KernelTime` | 48 |
| `ImageName` (`UNICODE_STRING`: Length 56, Buffer 64) | 56 |
| `BasePriority` | 72 |
| `UniqueProcessId` | 80 |
| `InheritedFromUniqueProcessId` | 88 |
| `HandleCount` | 96 |
| `SessionId` | 100 |
| `PeakVirtualSize` | 112 |
| `WorkingSetSize` | 144 |
| `PagefileUsage` (private commit) | 184 |
| `PrivatePageCount` | 200 |
| IO counters | 208 to 255 |

`SYSTEM_THREAD_INFORMATION` entries, 80 bytes each, follow at offset 256: `KernelTime` 0, `UserTime` 8, `CreateTime` 16, `WaitTime` 24, `StartAddress` 32, `ClientId` 40 (process then thread), `Priority` 56, `BasePriority` 60, `ContextSwitches` 64, `ThreadState` 68, `WaitReason` 72.

Formula over each 1-second interval:

```
cycles(p)  = delta CycleTime of process p, skipping PID 0
idle       = sum over CPUs of delta idle cycles (QueryIdleProcessorCycleTime)
total      = sum of cycles(p) + idle
background = sum of cycles(p) for p outside {game process tree, Light Feather, harness} / total
game       = sum of cycles(p) for the game process tree / total
```

`CycleTime` counts every cycle a thread ran. `UserTime` and `KernelTime` are charged at clock ticks and miss short runs. Microsoft says not to convert cycle counts to time, so use cycle shares. As a cross-check, compute the time-based share from user plus kernel time divided by interval times logical CPUs.

Key processes by (PID, `CreateTime`), because PIDs get reused. Read `ImageName` only when a new key appears, so the steady state allocates nothing. Rank the top background processes by cycles for the session and for the seconds that contained stutters.

Light Feather can also show the game's own share. A game using 1.5 cores of 16 is not CPU-bound overall, but its main thread may be. Per-thread `ContextSwitches` and cycle deltas find the busiest game thread.

### 6.3 Context switches, interrupts, DPCs

- System context switches: `\System\Context Switches/sec`. Per process, sum the per-thread `ContextSwitches` deltas from the snapshot, keyed by thread ID. Wakeup-heavy processes stand out at tens of thousands per second.
- `\Processor Information(*)\% DPC Time`, `% Interrupt Time`, `DPCs Queued/sec`, `Interrupts/sec`, `Clock Interrupts/sec`. Per-core instances are named `0,0` to `0,15` here. One core with high DPC time while the rest are quiet points at a driver. These counters are tick-sampled, so they show sustained load, not single long DPCs.
- The same per-CPU data is in `NtQuerySystemInformation(SystemProcessorPerformanceInformation = 8)`: 48 bytes per CPU with IdleTime 0, KernelTime 8 (includes idle), UserTime 16, DpcTime 24, InterruptTime 32, InterruptCount 40.

### 6.4 Memory

- `GlobalMemoryStatusEx` (already in `Native.cs`) or `\Memory\Available MBytes`, plus `\Memory\% Committed Bytes In Use` and `\Memory\Committed Bytes` against `\Memory\Commit Limit`.
- `\Memory\Page Reads/sec` system-wide and `HardFaultCount` per process. Hard faults also come from memory-mapped files, and some engines map their asset archives. A hard-fault rate on its own does not prove a RAM shortage. Pair it with low available memory.
- The sibling report (`memory-storage-io.md`) covers what to do about memory.

### 6.5 GPU utilization and VRAM

- `\GPU Engine(*)\Utilization Percentage` is a rate counter. Parse instance names of the form `pid_<pid>_luid_0x<high>_0x<low>_phys_<n>_eng_<e>_engtype_<type>` and compare names case-insensitively, since PowerShell showed them in lower case and the path list in mixed case. Follow Task Manager, as Microsoft's DirectX blog describes it: a process's GPU percentage is its busiest engine, and an adapter's percentage is its busiest engine. Sum per (adapter, engine) across processes and clamp to 100.
- `\GPU Process Memory(*)\Dedicated Usage` and `Shared Usage` per process, `\GPU Adapter Memory(*)\Dedicated Usage` per adapter, all in bytes. Match adapters by LUID with DXGI: `IDXGIAdapter1::GetDesc1` (vtable 10) fills a 312-byte `DXGI_ADAPTER_DESC1` with `VendorId` at 256 (0x10DE NVIDIA, 0x8086 Intel, 0x1002 AMD), `DedicatedVideoMemory` at 272 and `AdapterLuid` at 296.
- `IDXGIAdapter3::QueryVideoMemoryInfo` (vtable 14; `IID_IDXGIAdapter3` = `{645967A4-1392-4310-A798-8053CE3E93FD}`) with node 0 and `DXGI_MEMORY_SEGMENT_GROUP_LOCAL` (0) returns a 32-byte struct: Budget, CurrentUsage, AvailableForReservation, CurrentReservation. These numbers belong to the calling process, Light Feather, not the game. Use `DedicatedVideoMemory` as capacity and the budget only as a sanity check.
- Spill detection: adapter dedicated usage at 95% or more of `DedicatedVideoMemory` while the game's `Shared Usage` grows by more than 256 MB.
- dwm's dedicated usage includes surfaces shared with other apps (see the sibling report). Never count it as memory that closing apps would free.

### 6.6 Clocks, throttling, power

- CPU: `\Processor Information(_Total)\% Processor Performance` (times base MHz gives effective MHz), `Actual Frequency` (present on this build, check before relying on it elsewhere), `% Performance Limit` and `Performance Limit Flags`. A limit below 100 or non-zero flags for more than 10% of the session means the CPU was held back by power or heat.
- CPU temperature: not available. The `Thermal Zone Information` counters return no samples on this machine, and reading the CPU's own sensors needs a kernel driver. Do not ship one.
- Package power: `\Energy Meter(*)\Power` in mW and `Energy` in pWh, from RAPL. Both read correctly here.
- NVIDIA GPU: load `nvml.dll` from System32 only. Put `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` on the imports, which .NET 4.8 supports, because an elevated app must not pick up a planted DLL from its own folder. Functions: `nvmlInit_v2`, `nvmlDeviceGetCount_v2`, `nvmlDeviceGetHandleByIndex_v2`, `nvmlDeviceGetTemperature` (sensor 0 = GPU), `nvmlDeviceGetClockInfo` (0 graphics, 1 SM, 2 memory), `nvmlDeviceGetPowerUsage` (milliwatts), `nvmlDeviceGetUtilizationRates` (two uints, gpu and memory), `nvmlDeviceGetMemoryInfo` (three ulongs, total, free, used), `nvmlDeviceGetCurrentClocksEventReasons` with `nvmlDeviceGetCurrentClocksThrottleReasons` as the fallback on older drivers, and `nvmlShutdown`. All return 0 on success. Reason bits from nvml.h: GpuIdle 0x1, ApplicationsClocksSetting 0x2 (deprecated), SwPowerCap 0x4, HwSlowdown 0x8, SyncBoost 0x10, SwThermalSlowdown 0x20, HwThermalSlowdown 0x40, HwPowerBrakeSlowdown 0x80, DisplayClockSetting 0x100. SwPowerCap is normal on a laptop at full load. Report the thermal, HwSlowdown and power-brake bits. The NVIDIA docs page returned 404 when I fetched it, so the function list and the milliwatt unit come from my own knowledge, and the bit values from nvml.h.
- Poll NVML only while a game runs. On Optimus laptops a query can wake the dGPU from its low-power state (my own knowledge, worth checking with the GPU's power state here).

### 6.7 Optional deep diagnostics

A short kernel trace answers questions the 1-second samples cannot, such as how long the game's main thread sat ready but not running, and which driver's DPC ran long. Use the NT Kernel Logger with `EVENT_TRACE_FLAG_CSWITCH` (0x10), `EVENT_TRACE_FLAG_DISPATCHER` (0x800), `EVENT_TRACE_FLAG_DPC` (0x20) and `EVENT_TRACE_FLAG_INTERRUPT` (0x40). The StartTraceW page says only administrators and LocalSystem services can control it. At this machine's 50k to 100k context switches per second it produces megabytes per second, and the classic kernel event layouts are more parsing work. Offer it later as a 10-second "deep diagnostics" button, not as a default.

## 7. What to show the user after a session

### 7.1 Headline

One card: "Average 142 FPS, 1% low 97 FPS, 3 stutters". Each value gets a tooltip with its definition, for example "1% low: 99% of frames were faster than this (frame time 10.3 ms)". If the session was capped, say "Capped at 141 FPS. Compare the 1% low and stutters, not the average."

### 7.2 Graph

A frame-time graph over the session, built from the 250 ms buckets, showing the maximum frame time per bucket so spikes stay visible. Mark stutters, draw a line at the refresh interval (6.06 ms at 165 Hz), and shade excluded spans (alt-tab, pauses over 1 s). Frame time on the y axis, not FPS, since the graph is there to show spikes.

### 7.3 What Light Feather did

The list of actions (closed 6 apps, lowered priority of 4), each app's VRAM and CPU from the last sample before the action, and background CPU before and during play: "Background apps used 9% of your CPU before the game started and 2% while you played." These are observations. They are not FPS claims. Do not headline "freed 1.6 GB of RAM". Available memory rises when apps close whether or not the game needed it.

### 7.4 Findings

Each finding states its evidence and one action. With 1-second samples, a background spike that lines up with a stutter is a coincidence worth showing, not proof of cause, and the wording should say "while".

| Finding | Rule | Example message |
|---|---|---|
| GPU-bound | The game's busiest GPU engine at 90% or more for 70% of the included time, not capped | "Your GPU was the limit (95% busy). Closing apps will not raise FPS here. Lower resolution or settings will." |
| CPU-side limit | The game's GPU engine under 70% while uncapped | "Your GPU was waiting on the CPU. Background apps and CPU-heavy settings matter here." |
| Background interference | Stutters while a background process used more than half a core | "3 of 5 stutters happened while OneDrive was busy." |
| Capped | Cap detection, section 3 | "FPS was capped at 141." |
| CPU throttling | `% Performance Limit` < 100 or non-zero limit flags for more than 10% of the time | "Your CPU slowed down for power or heat for 4 minutes." |
| GPU throttling | NVML thermal, HwSlowdown or power-brake bits | "The GPU lowered its clocks because of heat." |
| VRAM full | Spill rule, section 6.5 | "Video memory was full and the game moved 600 MB into system RAM, which causes stutter. Lower texture quality, or close X, which used 400 MB of video memory." |
| Low RAM | Available under 1 GB or commit above 90%, with the game above 100 hard faults/s | "Windows ran short of memory during play." |
| Driver load | One core above 5% DPC plus interrupt time for over 10 s | "A driver used 8% of CPU core 3. Network and audio drivers are common causes." |
| Power source | On battery, or a power-saving plan | "You played on battery, which limits performance." |
| No frame data | No present events, or `EnableTraceEx2` returned 1450 | "Frame timing was not available (another capture tool may be running, or the game uses Vulkan or OpenGL)." |

### 7.5 Honest comparisons

- Against history: compare with the median of the same game's earlier sessions at the same resolution and refresh rate. Say "too few sessions to compare" below 5 per side, and "about the same" unless the 95% interval excludes zero. No red or green "+20%" badges from one session.
- Experiment mode, opt-in: a coin flip per session decides between full boost and observe only. It catches only large effects. With session-to-session spread sigma = 15% (plausible for different maps; measure it), two independent groups need about 2 x ((1.96 + 0.84) x sigma / delta)^2 sessions per side: 141 per side to detect 5%, and 16 per side to detect 15%. Say so in the UI.
- Built-in benchmarks are the real A/B tool. Run the game's benchmark six times alternating boost and observe-only, discard the first run (shader cache, warm-up), and compare P99 and average. Examples that have one: Cyberpunk 2077, Shadow of the Tomb Raider, Red Dead Redemption 2, Forza Horizon 5, the F1 series. War Thunder also has a benchmark mode, but check the menu path before writing instructions. For games without one, a fixed static scene (stand still, same spot, same time of day) is a fallback.

### 7.6 Export and privacy

Keep everything local. Offer CSV export of frames (section 2.6) and a JSON summary. Collect only the game's frames and process names, never window titles or file paths beyond the game's own exe.

## 8. Pitfalls

1. Orphaned sessions. A crash leaves the ETW session running and the providers enabled. Stop by name at startup and journal the session in `active.json`.
2. Session limits. 64 loggers system-wide on most systems, and at most 8 sessions per manifest provider. Both fail with `ERROR_NO_SYSTEM_RESOURCES`. Fail gracefully and never touch `EtwMaxLoggers`.
3. Callback safety. Keep the callback delegate in a static field so the GC cannot collect it. Catch every exception, since an exception escaping a native callback crashes the process. Allocate nothing per event.
4. Hand-written offsets. Check `IntPtr.Size`, keep the x64 offsets in one place, and unit-test them against the tables here. The payload pointer size follows the game's bitness (header flag 0x20), not Light Feather's.
5. Pairing. Pair start and stop by thread ID. Drop DXGI TEST presents, and only DXGI ones, because the D3D9 0x1 bit is DONOTWAIT. Drop failed presents. Treat occluded results as "not in play".
6. Ordering and latency. ProcessTrace usually but not always delivers in timestamp order, and events arrive up to `FlushTimer` late. Sort within a 2-second window and do not show a live number younger than that.
7. Clock. With `RAW_TIMESTAMP` the timestamps are raw QPC ticks. Check `ReservedFlags` = 1 and convert with `PerfFreq`. Without that flag ETW converts to FILETIME, and the math above would be wrong.
8. Coverage. Vulkan and OpenGL games may produce no DXGI events. Frame generation (DLSS 3, FSR 3) presents generated frames too, so "FPS" doubles while responsiveness does not. Label the session and do not compare sessions with frame generation toggled. I did not verify how generated frames appear in DXGI events.
9. Definitions. Three different "1% low" formulas are in use. Average FPS is frames over time, not the mean of instantaneous FPS. Overlays average over about half a second, so users will never have seen the 1% low on their overlay.
10. Caps and sync. A cap, V-Sync or Reflex limiter pins the average. A boost can change only the tail. Detect the cap and say so.
11. Single-run comparisons. One session against another is noise. Do not let the UI imply otherwise.
12. Drift. Heat, turbo budgets, power source, vendor fan modes, Windows Update and Defender scans all move results. Fix what can be fixed, record the rest, randomize the order, and rerun invalid runs.
13. Battery. On battery, Low and Utility QoS threads run at the most efficient frequency, and Windows may drop the foreground app to Medium QoS after a period with no input. Automated tests have no input. Benchmark on AC.
14. Benchmark safety. A real boost on the dev machine closes claude.exe. Bench mode must be job-scoped at the lowest layer, global actions off, dry run first, canary armed.
15. Fake-game realism. It needs a focused visible window, no GC in the frame loop, one calibration per experiment, fixed seeds, and timer waits instead of `Sleep`.
16. Timer resolution. Any process can raise the global interrupt rate (1 ms here right now), which changes noise and game timing alike. Record it per run.
17. PDH traps. Use English counter paths, collect twice before trusting rate counters, expect instances to appear and vanish, and remember that DPC and interrupt percentages are tick-sampled. dwm's VRAM includes shared surfaces.
18. Snapshot traps. The `NtQuerySystemInformation` buffer size changes between calls. PIDs get reused, so key by PID and create time. Use cycle shares, not cycles converted to time.
19. NVML. It may be absent (non-NVIDIA), return not-supported on some GeForce and laptop parts, use renamed functions on newer drivers, and wake a sleeping dGPU. Load it from System32 only.
20. Measurement overhead. About 3 ms of CPU per second for the sampler plus a few microseconds per present for ETW. It is small, but it must be on in every scenario so it cancels out.

## 9. Not verified, and worth testing

- The `EVENT_FILTER_TYPE_PID` filter on a real-time session that enables DXGI.
- How often ProcessTrace delivers present events out of order in practice. The reorder window covers it either way.
- How DXGI present events look with DLSS 3 or FSR 3 frame generation on.
- Whether NVML polling wakes the RTX 3060 on this laptop when no game runs.
- Whether `Actual Frequency` exists on Windows 10.
- Which Vulkan games here show DXGI events under NVIDIA's present-method setting.
- `EVENT_TRACE_USE_PAGED_MEMORY` behavior with DXGI, which I did not re-check against the documentation in this session.

## 10. Build order

1. `FrameCapture` and `Frames` from section 2.5, behind a setting, with a debug window showing streams, frame counts and lost events.
2. The statistics from section 3, plus CSV export.
3. The fake game in CPU mode, then GPU mode, and the validation checks from section 2.7.
4. The 1-second sampler from section 6.
5. The harness, job scoping, canary and noise profiles, then the A/A run to learn sigma_d on this machine.
6. Technique experiments, one S2.x and S3.x per technique.
7. The session summary UI from section 7.

## Sources

PresentMon (Intel, GitHub):

- Repository: https://github.com/GameTechDev/PresentMon
- ETW provider headers, folder: https://github.com/GameTechDev/PresentMon/tree/main/PresentData/ETW
- DXGI events: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/ETW/Microsoft_Windows_DXGI.h
- DxgKrnl events: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/ETW/Microsoft_Windows_DxgKrnl.h
- Win32k events: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/ETW/Microsoft_Windows_Win32k.h
- Dwm-Core events: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/ETW/Microsoft_Windows_Dwm_Core.h
- Session setup: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/PresentMonTraceSession.cpp
- Event consumer: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentData/PresentMonTraceConsumer.cpp
- Console app README (options, CSV columns): https://raw.githubusercontent.com/GameTechDev/PresentMon/main/README-ConsoleApplication.md
- Capture app README: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/README-CaptureApplication.md
- Console app source folder: https://github.com/GameTechDev/PresentMon/tree/main/PresentMon
- CSV output: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentMon/CsvOutput.cpp
- Output thread: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/PresentMon/OutputThread.cpp
- Metrics calculator folder: https://github.com/GameTechDev/PresentMon/tree/main/IntelPresentMon/CommonUtilities/mc
- Metrics calculator: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/IntelPresentMon/CommonUtilities/mc/MetricsCalculator.cpp
- CPU and GPU metrics: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorCpuGpu.cpp

Microsoft documentation:

- StartTraceW: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-starttracew
- EnableTraceEx2: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-enabletraceex2
- OpenTraceW: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-opentracew
- ProcessTrace: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-processtrace
- CloseTrace: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-closetrace
- EVENT_TRACE_PROPERTIES: https://learn.microsoft.com/en-us/windows/win32/api/evntrace/ns-evntrace-event_trace_properties
- WNODE_HEADER: https://learn.microsoft.com/en-us/windows/win32/etw/wnode-header
- EVENT_HEADER: https://learn.microsoft.com/en-us/windows/win32/api/evntcons/ns-evntcons-event_header
- timeBeginPeriod: https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod
- CreateWaitableTimerExW: https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createwaitabletimerexw
- SetProcessInformation: https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation
- Quality of Service: https://learn.microsoft.com/en-us/windows/win32/procthread/quality-of-service
- PdhAddEnglishCounterW: https://learn.microsoft.com/en-us/windows/win32/api/pdh/nf-pdh-pdhaddenglishcounterw
- PdhGetFormattedCounterArrayW: https://learn.microsoft.com/en-us/windows/win32/api/pdh/nf-pdh-pdhgetformattedcounterarrayw
- QueryThreadCycleTime: https://learn.microsoft.com/en-us/windows/win32/api/realtimeapiset/nf-realtimeapiset-querythreadcycletime
- Windows Sandbox: https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-overview
- GPUs in the Task Manager (DirectX blog): https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/

Frame metrics and timers:

- CapFrameX, "Explanation of different performance metrics": https://www.capframex.com/blog/post/Explanation%20of%20different%20performance%20metrics
- CapFrameX, "The challenge of displaying performance metrics as FPS": https://www.capframex.com/blog/post/The%20challenge%20of%20displaying%20performance%20metrics%20as%20FPS
- CapFrameX README (stutter and low-FPS defaults): https://raw.githubusercontent.com/CXWorld/CapFrameX/master/README.md
- Bruce Dawson, "Windows Timer Resolution: The Great Rule Change": https://randomascii.wordpress.com/2020/10/04/windows-timer-resolution-the-great-rule-change/

Native layouts and headers:

- phnt `ntexapi.h` (SYSTEM_PROCESS_INFORMATION field names): https://raw.githubusercontent.com/winsiderss/phnt/master/ntexapi.h
- NVML header (clock event reason bits, enums, structs): https://raw.githubusercontent.com/NVIDIA/nvidia-settings/main/src/nvml.h
- NVML device queries (returned 404 when fetched): https://docs.nvidia.com/deploy/nvml-api/group__nvmlDeviceQueries.html
- TraceEvent native methods (managed ETW declarations used for cross-checking): https://raw.githubusercontent.com/microsoft/perfview/main/src/TraceEvent/TraceEventNativeMethods.cs
- Geoff Chappell, WMI_LOGGER_INFORMATION: https://geoffchappell.com/studies/windows/km/ntoskrnl/inc/api/ntwmi/wmi_logger_information.htm
- Geoff Chappell, EVENT_HEADER: https://geoffchappell.com/studies/windows/km/ntoskrnl/inc/shared/evntcons/event_header.htm
- Windows SDK 10.0.26100 headers on the dev machine (evntrace.h, evntcons.h, evntprov.h, wmistr.h, winternl.h, pdh.h, pdhmsg.h, d3d11.h, dxgi1_6.h, d3dcompiler.h, winnt.h), compiled with MSVC 2022 x64 and x86 probes.
- Registered provider manifests on the dev machine, read with `Get-WinEvent -ListProvider`.

Benchmarking method:

- Georges, Buytaert, Eeckhout, "Statistically Rigorous Java Performance Evaluation", OOPSLA 2007: https://dri.es/files/oopsla07-georges.pdf
- Mytkowicz, Diwan, Hauswirth, Sweeney, "Producing Wrong Data Without Doing Anything Obviously Wrong!", ASPLOS 2009: https://users.cs.northwestern.edu/~robby/courses/322-2013-spring/mytkowicz-wrong-data.pdf

Limits of this research. The web search budget ran out partway through. I did not route around it with other search tools, scraping or proxies. After that point I fetched only known documentation URLs directly. Two fetches failed and are not relied on: the NVML documentation page (404) and a University of Kent repository page on benchmarking in reasonable time (504). Claims marked "my own knowledge" above were not re-checked in this session.
