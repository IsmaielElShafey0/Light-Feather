# GPU, display and latency for Smart Boost

Research key: `gpu`.

Scope: what Light Feather (C#, .NET Framework 4.8, P/Invoke only, elevated) can do on the graphics side when a game runs. That means which GPU the game uses, how its frames reach the screen, the refresh rate and VRR, GPU scheduling, driver profiles, background GPU users and notifications. I checked claims against Microsoft documentation, vendor documentation, header files on GitHub and measured third-party tests. I checked this machine with read-only C# probes run through PowerShell `Add-Type`. They call only Get, Query and Enum functions. Several popular tweaks turned out to be placebo, and the grades say so.

Search budget. The web search budget shared by this run ran out partway through the research. After that I did no more searching and only fetched known official URLs directly. Section 22 lists what stayed unverified.

## Bottom line

1. Most GPU "gaming tweaks" do nothing measurable on current Windows 11 with current drivers. That covers HAGS, disabling fullscreen optimizations, the MMCSS "GPU Priority" value, NVIDIA "Prefer maximum performance", and turning off transparency or the static wallpaper. Light Feather should not present any of them as FPS gains.
2. Four things in this area are real and cheap.
   - On a hybrid laptop, make sure the game renders on the discrete GPU. A game stuck on the integrated GPU is the largest graphics loss a user can have, and one registry string fixes it.
   - Make sure the display runs at its highest refresh rate. At 60 Hz a finished frame waits up to 16.7 ms for the screen. At 165 Hz it waits up to 6.1 ms.
   - Stop animated wallpaper engines. Light Feather never closes Wallpaper Engine or Wallpaper Alive today. Both live under `steamapps`, and `Defaults.GamingPaths` treats every path containing `\steamapps\` as gaming.
   - Turn on Windows 11's "Optimizations for windowed games" for DirectX 10 and 11 games played windowed or borderless. It moves them from blt to flip presentation. Microsoft says latency drops. I found no independent measurement.
3. Timing decides what is possible. Windows and the drivers read the GPU preference, the windowed-optimization flag, compatibility layers and NVIDIA profile settings when the game starts or creates its graphics device. A boost that fires after the game is running is too late for all four. Smart Boost needs a pre-launch path, either Light Feather starting the game or a "boost, then launch" flow. It also needs per-game settings that stay in place between sessions and are journaled like everything else.
4. This machine carries leftover tweaks from guides: MPO disabled through `OverlayTestMode=5`, `GPUPreemptionLevel=1`, and an NVIDIA global profile with maximum-performance power mode, V-Sync forced off and one pre-rendered frame. Light Feather should show these with the evidence and offer a journaled undo for the harmful ones. It should never change them silently in either direction.
5. Leave the game process alone. Everything recommended here works through the registry, driver profiles, display settings or other processes. The one technique that needs a write handle to the game, raising its GPU scheduling priority, has no shown benefit and a real anti-cheat risk.
6. NVIDIA per-game driver settings are reachable from C# through `nvapi64.dll`. The read-only probe read the global profile and found five game profiles on this machine, and writing uses the same API. AMD's ADLX only exposes per-GPU global 3D settings. Intel's control library has true per-application settings.

## Facts from the dev machine (read-only checks)

| Item | Observed |
|---|---|
| Laptop | Dell G15 5511, BIOS 1.45.0. |
| GPU | RTX 3060 Laptop, PCI 10DE:2560, subsystem 0A701028, 6 GB. Driver 32.0.16.2124, which is NVIDIA 621.24 from branch r621_20. WDDM 3.2. |
| Integrated GPU | Not enumerated at all, not even as a non-present device. Hybrid graphics is off in the BIOS, so the NVIDIA GPU drives the panel directly. |
| D3DKMT adapters | NVIDIA, LUID 0x179ae, adapter type 0x231b. Microsoft Basic Render Driver, LUID 0x1a372, type 0x105. |
| Hybrid flags | The NVIDIA adapter reports `HybridDiscrete` even in this dGPU-only mode. No adapter reports `HybridIntegrated`. |
| DXGI | Tearing supported. All three preference orders list NVIDIA first, 5994 MB dedicated, one output, then the Basic Render adapter. |
| Panel | Internal panel LGD06D7 on embedded DisplayPort, output technology 11. 1920x1080 at 165.004 Hz. Modes at this resolution are 60 and 165 Hz. Total timing 2080x1169, pixel clock 401.21 MHz. 8 bits per channel, advanced color supported and enabled. |
| Dynamic Refresh Rate | Path flags 0x1, so DRR is off. |
| VRR | NVAPI `Disp_GetVRRInfo` returns 0 for every bit, so VRR is not possible. The EDID range-limits block says 60 to 165 Hz vertical with a fixed 193 kHz horizontal rate. No FreeSync block. |
| HAGS | `HwSchMode=2`. The driver reports HAGS supported, support state "stable", enabled, not on by default. |
| Hardware flip queue | Support state "stable", enabled. |
| MPO | The driver supports it with 4 planes on source 0, 3 RGB and 3 YUV. But `HKLM\SOFTWARE\Microsoft\Windows\Dwm\OverlayTestMode = 5`, the value that turns MPO off. |
| Other graphics values | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\GPUPreemptionLevel = 1`. |
| Game DVR | `AppCaptureEnabled=1`, `HistoricalCaptureEnabled=0`, `GameDVR_Enabled=0`, policy `AllowGameDVR=0`. Capture is blocked by policy and background recording is off. |
| Fullscreen values | `GameDVR_FSEBehaviorMode=0`, `GameDVR_HonorUserFSEBehaviorMode=0`, `GameDVR_DXGIHonorFSEWindowsCompatible=0`, `GameDVR_FSEBehavior=2`. |
| Per-app GPU entries | Several `GpuPreference=2;` entries. VALORANT has `SwapEffectUpgradeEnable=0;GpuPreference=2;`. Some entries hold `AppStatus=0;`, a token Microsoft does not document. No `DirectXUserGlobalSettings` value, so windowed optimizations are at the Windows default. |
| Compatibility layers | VALORANT.exe has `~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE`, so fullscreen optimizations are off for it. |
| NVIDIA global profile | "Base Profile". Power mode 1, prefer maximum performance. Max pre-rendered frames 1. Shader cache unlimited. Preferred refresh rate "highest available". V-Sync forced off. The hidden Ultra Low Latency settings are not set. |
| NVIDIA game profiles | Predefined profiles found for The Finals (Discovery.exe), War Thunder (aces.exe), VALORANT, Counter-Strike 2 and Resident Evil 7. 3D Aim Trainer (3dat.exe) has none. |
| GPU priority classes | explorer.exe and the probe read NORMAL, class 2. Reading needed a handle with `PROCESS_SET_INFORMATION`. Query-only handles failed with STATUS_ACCESS_DENIED. |
| Notifications | `SHQueryUserNotificationState` returns 5, accepts notifications. `ToastEnabled=1`. |
| Wallpaper engines | Wallpaper Engine in the C: Steam library: `wallpaper32.exe`, `wallpaper64.exe`, and in `bin\` the helpers `webwallpaper64.exe`, `edgewallpaper64.exe`, `wallpaperui.exe`, `wallpaperservice64.exe`. "Wallpaper Engine Service" is set to Automatic and running. Wallpaper Alive in the D: Steam library: `wallpaper_service\WallpaperAlive.exe`, `config_service\WallpaperAliveMenu.exe`. Lively Wallpaper installed as a Store package. |
| VRAM before any game | From the memory report: dwm 889 MB, Wallpaper Engine's `webwallpaper64` 120 MB, NVIDIA overlay about 100 MB. Adapter total 1.3 to 1.5 GB of 6 GB. |

## Verdict table

| # | Technique | Evidence grade | Recommendation |
|---|---|---|---|
| 1 | GPU and display topology detection | strong | must |
| 2 | Per-game high-performance GPU preference on hybrid laptops | strong | must, hybrid only |
| 3 | Verify the game's GPU and present mode | strong | should |
| 4 | Raise the refresh rate to the panel maximum before launch | strong | should |
| 5 | Detect Dynamic Refresh Rate | moderate | could |
| 6 | Optimizations for windowed games | moderate | should |
| 7 | VRR detection and frame-cap advice | moderate | could |
| 8 | HAGS, detect and advise | weak | could |
| 9 | Audit of leftover graphics tweaks, MPO included | moderate | should |
| 10 | Disable fullscreen optimizations | placebo | avoid |
| 11 | Raise the game's GPU scheduling priority | weak | avoid |
| 12 | Lower the GPU priority of background survivors | weak | could |
| 13 | MMCSS "GPU Priority" value | placebo | avoid |
| 14 | Stop animated wallpaper engines | moderate | should |
| 15 | Transparency, animations and static wallpaper | placebo | avoid as a performance claim |
| 16 | Background recording off, narrowed Game DVR tweak | weak | should |
| 17 | NVIDIA per-game driver profile preset | weak benefit, proven feasibility | could, opt-in |
| 18 | NVIDIA "Prefer maximum performance" | placebo | avoid |
| 19 | AMD and Intel driver settings | weak | could, later |
| 20 | Notifications and Do Not Disturb | weak | could |

## 1. GPU and display topology detection

Smart Boost has to answer four questions before it does anything on the graphics side. Is this a hybrid laptop whose integrated GPU drives the panel? Which adapter drives each display? What does the driver support? Which refresh rates can each display run? All four can be read without admin and without touching the game.

D3DKMT, exported by gdi32.dll:
- `D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2)`. Call it with `pAdapters = NULL` to get a count, allocate, and call again. The first call returned 34 here and the second returned 2, so treat the first number as an upper bound.
- `D3DKMT_ENUMADAPTERS2` is `{ uint NumAdapters; IntPtr pAdapters; }`. Each `D3DKMT_ADAPTERINFO` is `{ uint hAdapter; LUID AdapterLuid; uint NumOfSources; BOOL bPrecisePresentRegionsPreferred; }`, 20 bytes.
- `D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO)` with `{ uint hAdapter; uint Type; IntPtr pPrivateDriverData; uint PrivateDriverDataSize; }`, 24 bytes on x64. Close every handle with `D3DKMTCloseAdapter(ref { uint hAdapter; })`.
- `KMTQAITYPE` values. The Learn page lists names without numbers and the header has gaps, so counting down the list gives wrong values. The right ones, from Microsoft's win32metadata copy of `d3dkmthk.h`, cross-checked with windows-rs and the WSL kernel header: `ADAPTERREGISTRYINFO` 8, `DRIVERVERSION` 13, `ADAPTERTYPE` 15, `MULTIPLANEOVERLAY_SUPPORT` 20, `INDEPENDENTFLIP_SUPPORT` 28, `WDDM_2_7_CAPS` 70, `HYBRID_DLIST_DLL_SUPPORT` 73, `DISPLAY_CAPS` 74, `WDDM_2_9_CAPS` 75, `WDDM_3_0_CAPS` 77, `WDDM_3_1_CAPS` 80.
- `D3DKMT_ADAPTERTYPE` bits, from bit 0: RenderSupported, DisplaySupported, SoftwareDevice, PostDevice, HybridDiscrete, HybridIntegrated, IndirectDisplayDevice, Paravirtualized, ACGSupported, SupportSetTimingsFromVidPn, Detachable, ComputeOnly, Prototype, RuntimePowerManagement. This machine's 0x231b decodes to Render, Display, PostDevice, HybridDiscrete, ACGSupported, SupportSetTimingsFromVidPn and RuntimePowerManagement.
- `D3DKMT_WDDM_2_7_CAPS`: bit 0 HwSchSupported, bit 1 HwSchEnabled, bit 2 HwSchEnabledByDefault, bit 3 IndependentVidPnVSyncControl. Here 0xb.
- `D3DKMT_WDDM_2_9_CAPS`: bits 0 and 1 HwSchSupportState, where 0 is always off, 1 experimental, 2 stable, 3 always on. Bit 2 HwSchEnabled, bit 3 SelfRefreshMemorySupported. Here 0xe.
- `D3DKMT_WDDM_3_0_CAPS`: bits 0 and 1 HwFlipQueueSupportState, bit 2 HwFlipQueueEnabled, bit 3 DisplayableSupported. Here 0xe.
- `DRIVERVERSION` returns the WDDM version as a number, 3200 for WDDM 3.2.
- `D3DKMTGetMultiPlaneOverlayCaps(ref { uint hAdapter; uint VidPnSourceId; uint MaxPlanes; uint MaxRGBPlanes; uint MaxYUVPlanes; uint OverlayCaps; float MaxStretchFactor; float MaxShrinkFactor; })` reports MPO planes per display source.

How to decide "hybrid". `HybridDiscrete` alone proves nothing. With the iGPU switched off in the BIOS, this laptop's NVIDIA adapter still reports it. Treat the system as hybrid only when an adapter with `HybridIntegrated` exists and the internal panel's display path belongs to that adapter's LUID. If the panel path belongs to the discrete adapter, the laptop runs in dGPU or MUX mode and the GPU preference does nothing for the internal display. Laptops with a dynamic MUX, such as NVIDIA Advanced Optimus, can switch while running, so read the topology on every boost.

Disabled iGPU check, SetupAPI. To see GPUs that are installed but disabled or missing, enumerate the display class without `DIGCF_PRESENT`:
- `SetupDiGetClassDevsW(ref GUID_DEVCLASS_DISPLAY, null, IntPtr.Zero, 0)`, class GUID `4d36e968-e325-11ce-bfc1-08002be10318`.
- `SetupDiEnumDeviceInfo` with `SP_DEVINFO_DATA { uint cbSize; Guid ClassGuid; uint DevInst; IntPtr Reserved; }`, 32 bytes on x64.
- `SetupDiGetDeviceRegistryPropertyW` with `SPDRP_HARDWAREID` 1 or `SPDRP_DEVICEDESC` 0 for the vendor: 0x8086 Intel, 0x1002 AMD, 0x10DE NVIDIA.
- cfgmgr32 `CM_Get_DevNode_Status(out status, out problem, devInst, 0)`. `CR_NO_SUCH_DEVINST` (0x0D) means not present. `DN_HAS_PROBLEM` (0x400) with problem 22 means disabled in Device Manager.
- Some users disable the iGPU in Device Manager on a hybrid laptop to "force" the dGPU. On a laptop without a MUX that breaks the panel's display path. This is a known failure pattern, not something I saw here, and worth a warning when detected.

DXGI, called through COM vtables from C#:
- `CreateDXGIFactory1(ref IID_IDXGIFactory6, out factory)`, IID `c1b6694f-ff09-44a9-b03c-77900a0a1d17`.
- `IDXGIFactory5::CheckFeatureSupport` is vtable slot 28. Pass `DXGI_FEATURE_PRESENT_ALLOW_TEARING = 0` and a 4-byte BOOL.
- `IDXGIFactory6::EnumAdapterByGpuPreference(uint index, int preference, ref IID_IDXGIAdapter1, out adapter)` is slot 29. Preferences are 0 unspecified, 1 minimum power, 2 high performance. Microsoft's docs describe minimum power as favoring an integrated GPU and high performance as favoring a discrete or external one.
- `IDXGIAdapter1`, IID `29038f61-3839-4626-91fd-086879011a05`: `EnumOutputs` is slot 7, `GetDesc1` slot 10. `DXGI_ADAPTER_DESC1` on x64: Description at 0, 128 WCHAR. VendorId 256, DeviceId 260, SubSysId 264, Revision 268, DedicatedVideoMemory 272, DedicatedSystemMemory 280, SharedSystemMemory 288, AdapterLuid 296 low and 300 high, Flags 304, where 0x2 marks a software adapter. Release is slot 2.

Display paths, user32.dll:
- `GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS = 2, out paths, out modes)`, then `QueryDisplayConfig(2, ref n, PATH_INFO[], ref m, MODE_INFO[], IntPtr.Zero)`.
- `DISPLAYCONFIG_PATH_INFO` is 72 bytes. The source part, 20 bytes: `{ LUID adapterId; uint id; uint modeInfoIdx; uint statusFlags; }`. The target part, 48 bytes: `{ LUID adapterId; uint id; uint modeInfoIdx; uint outputTechnology; uint rotation; uint scaling; RATIONAL refreshRate; uint scanLineOrdering; BOOL targetAvailable; uint statusFlags; }`. Then `uint flags`.
- `DISPLAYCONFIG_MODE_INFO` is 64 bytes and needs explicit layout. infoType at 0, id at 4, adapterId at 8. The target mode's signal info starts at 16: pixelRate, a ulong, at 16, hSyncFreq at 24, vSyncFreq at 32, active size at 40 and 44, total size at 48 and 52, videoStandard bits at 56 with vSyncFreqDivider in bits 16 to 21, scanLineOrdering at 60.
- Output technology 11 is embedded DisplayPort, 13 embedded UDI, 6 LVDS, 0x80000000 internal. Any of these marks the laptop panel.
- `DisplayConfigGetDeviceInfo` with type 2, target name, 420 bytes, gives the monitor name and its device path. That path maps to the monitor's `Enum\DISPLAY` key, where the EDID lives. Type 9, advanced color, 32 bytes, gives HDR state.

Grade: strong. Every value above came back as documented on this machine. Must, since every later decision depends on it.

## 2. Per-game high-performance GPU preference

Where it lives. `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`. The value name is the full path of the game's exe, the type is REG_SZ, and the data is a list of `name=value;` tokens. `GpuPreference=0;` lets Windows decide, `1` means power saving, `2` means high performance.

Other tokens share the string. This machine has `SwapEffectUpgradeEnable=0;` next to VALORANT's GPU preference and `AppStatus=0;` on other entries. A forum capture from a Windows 11 user shows `AutoHDREnable=1;SpecificAdapter=1002&6660&380F17AA;GpuPreference=1073741824;`, the format of the "specific GPU" choice. I found no Microsoft documentation of that form, so Light Feather should read it and never write it. To edit, split the string on `;`, change only the `GpuPreference` token, keep the others in order, and write the string back with the trailing `;`.

Who decides the GPU. NVIDIA's Optimus help says that from Windows 10 20H1 Windows assigns the GPU for applications, and the NVIDIA Control Panel choice only applies when Windows has no preference for the app. It also says the program must restart before a change applies. Windows also ships its own list of known apps. This machine has `HKLM\SOFTWARE\Microsoft\DirectX` values `HybridDeviceApplicableForDxDbGpuPreferences=1` and `DxDbVersion=1.9.4`, which point at that list. NVIDIA's predefined game profiles force the discrete GPU too: each game profile here predefines `SHIM_RENDERING_MODE = 0x11`, "auto select" plus "use the dGPU".

So big games usually land on the right GPU already. The gap is small titles in neither list. 3D Aim Trainer has no NVIDIA profile on this machine, which is that case.

When it takes effect. DXGI reads the preference when the game creates its factory and device at startup. Writing it after launch changes nothing until the next launch.

MUX laptops. In hybrid mode the discrete GPU renders and the integrated GPU scans the frame out, so every frame is copied across. A MUX switch in the BIOS or the OEM app connects the panel to the discrete GPU directly, as on this machine. Light Feather cannot flip a MUX, since that needs a reboot and an OEM tool, but it can tell the user the laptop is running in hybrid mode. I did not verify how much the copy costs.

Recommendation.
- Act only when an integrated GPU drives the panel, per section 1. Skip desktops, single-GPU laptops and MUX laptops in dGPU mode.
- Make it a per-game setting the user can see, "Run on the high-performance GPU", stored persistently. It is harmless to leave in place and it must be there before the next launch.
- If the entry already has any `GpuPreference`, keep it. The user chose it in Settings.
- Journal the old string or "absent" so the undo is exact.
- No admin needed. One catch: Light Feather runs elevated, and if the user elevated with a different admin account, `Registry.CurrentUser` is that account's hive. Write under `HKEY_USERS\<SID>` of the interactive user, taken from explorer.exe's token.

Grade: strong. Must on hybrid systems.

## 3. Verify the game's GPU and present mode

Which GPU. Use the PDH counters that Task Manager uses. They need no handle to the game.
- `PdhOpenQueryW`, then `PdhAddEnglishCounterW(query, "\GPU Engine(*)\Utilization Percentage", ...)`.
- Instance names look like `pid_1234_luid_0x00000000_0x000179AE_phys_0_eng_3_engtype_3D`. Parse the PID and the LUID.
- Call `PdhCollectQueryData` twice, a second or more apart, because this is a rate counter. Then `PdhGetFormattedCounterArrayW` with `PDH_FMT_DOUBLE` (0x200).
- Sum utilization per PID and LUID for engine type 3D. Map the LUID to an adapter through `DXGI_ADAPTER_DESC1.AdapterLuid`.
- Open the query after the game has started, so its instances exist.
- `\GPU Process Memory(*)\Dedicated Usage` gives per-process VRAM with the same instance format. The memory report covers it.

If the game's 3D work shows up on the integrated adapter's LUID, the preference did not apply. Tell the user and offer to set it for the next launch.

How it presents. PresentMon reports the present mode for each swap chain. Its `PresentMode` column separates hardware modes, where DWM is bypassed, such as independent flip and legacy flip, from composed modes, where DWM composes each frame. "Composed: Copy" is the old blt model, the case that section 6 fixes. The console tool runs as `PresentMon.exe --process_name game.exe --output_stdout --timed 10 --terminate_after_timed --stop_existing_session`. It reads ETW events, so it needs admin or membership in Performance Log Users. It is MIT-licensed but a separate exe, so offer it as an optional diagnostic download, or write a small ETW consumer for the DxgKrnl and DXGI providers later.

Grade: strong for both tools. Should for the PDH check, which is cheap and never touches the game. The present-mode check is a could, for a diagnostics page.

## 4. Raise the refresh rate to the panel maximum before launch

The check.
- `EnumDisplayDevicesW` lists display devices. `DISPLAY_DEVICEW` is 840 bytes, and flag 0x1 means attached to the desktop.
- `EnumDisplaySettingsExW(deviceName, ENUM_CURRENT_SETTINGS = -1, ref DEVMODEW, 0)` gives the current mode. `DEVMODEW` is 220 bytes. Set `dmSize` before every call.
- Loop `iModeNum` from 0 until the call fails. Keep modes with the current width, height and bits per pixel, and take the highest `dmDisplayFrequency`.
- Ignore `EDS_RAWMODE` (2). It lists modes the monitor reports without the driver's filtering, and some of them fail.
- `dmDisplayFrequency` is a whole number, 165 for 165.004 Hz. `QueryDisplayConfig` has the exact rational value.

If the current rate is below the maximum, the user is losing smoothness and latency. At 60 Hz a finished frame waits up to 16.7 ms for the next refresh, at 165 Hz up to 6.1 ms. That is arithmetic, not a benchmark. Typical causes are an OEM battery-saver tool that drops the panel to 60 Hz on battery, a monitor that came up at 60 Hz, or a setting nobody ever changed.

The change.
- Start from the `DEVMODEW` that `EnumDisplaySettingsExW` returned for the target mode. Microsoft recommends using an enumerated structure over one filled by hand.
- Set `dmFields = DM_BITSPERPEL | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY`, which is 0x40000, 0x80000, 0x100000 and 0x400000.
- Test: `ChangeDisplaySettingsExW(deviceName, ref dm, IntPtr.Zero, CDS_TEST = 2, IntPtr.Zero)`.
- Apply with flags 0. Microsoft documents 0 as a dynamic change for the current screen. `CDS_UPDATEREGISTRY` (1) would also save it in the user profile, which Smart Boost should not do without asking.
- Return codes: `DISP_CHANGE_SUCCESSFUL` 0, `RESTART` 1, `FAILED` -1, `BADMODE` -2, `NOTUPDATED` -3, `BADFLAGS` -4, `BADPARAM` -5, `BADDUALVIEW` -6.
- Restore with `ChangeDisplaySettingsExW(deviceName, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero)`. Microsoft documents a NULL mode with flags 0 as the way back to the registry mode after a dynamic change. Windows sends `WM_DISPLAYCHANGE` to running applications on every change.

Risks.
- The screen goes black for a moment during a mode change. Do it before the game starts and never while a game holds exclusive fullscreen. `SHQueryUserNotificationState` returning 3 is one sign of that state.
- A dynamic change may not survive an exclusive-fullscreen game exiting, because Windows may go back to the registry mode then. I could not verify which mode DXGI restores. A game that sets its own refresh rate in fullscreen wins anyway.
- On battery the higher rate costs power, and the OEM tool may switch it back. Offer the change on AC power by default.
- Restore only if the current mode still equals the mode Light Feather set. After a reboot the dynamic change is gone and there is nothing to restore.

No admin needed. Grade: strong for the mechanism and the arithmetic. How often panels sit below their maximum is unknown. Should.

## 5. Detect Dynamic Refresh Rate

Windows 11's Dynamic Refresh Rate runs a laptop panel at 60 Hz for static content and raises it for inking and scrolling. Microsoft's DirectX blog from June 2021 says it needs a laptop panel with VRR and at least 120 Hz, plus a WDDM 3.0 driver. It should not affect games built for VRR, but it can cap the refresh rate of other games, and Microsoft's advice for that case is to turn DRR off.

Detection: `DISPLAYCONFIG_PATH_INFO.flags & DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE`, which is 0x10. The path's `targetInfo.refreshRate` is the virtual rate the desktop sees, and the target mode's `vSyncFreq` is the physical rate. Here the flags are 0x1, so DRR is off, and both rates read 165.004 Hz. This panel has no VRR, so DRR cannot run here at all.

I found no documented API that turns DRR off. It is an entry in the refresh-rate list in Settings. So detect it, and when a non-VRR game runs below the panel maximum, tell the user where the switch is.

Grade: moderate. Microsoft's own description, no independent measurement. Could.

## 6. Optimizations for windowed games

What it does. Windows 11 can move DirectX 10 and 11 games that use the old blt presentation model to the flip model when they run windowed or borderless. Microsoft says this can cut latency significantly and lets those games use VRR and Auto HDR. Flip presentation drops a full-screen copy and lets DWM hand the screen to the game through independent flip when nothing covers it. Microsoft's DXGI flip model post explains the mechanism.

Where it lives.
- Global: `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`, value `DirectXUserGlobalSettings`, REG_SZ, token `SwapEffectUpgradeEnable=1;`. The same string can hold other global tokens, so edit it token by token.
- Per game: the same token in the game's own value. `SwapEffectUpgradeEnable=0;` opts a game out, as VALORANT is here. Microsoft's graphics settings post says an app setting overrides the global one.
- The game must restart. Like the GPU preference, this is read at startup.

Which games it helps. Only DirectX 10 and 11 games that still use the blt model and run windowed or borderless. DirectX 12 and Vulkan games already present with flip. Exclusive fullscreen is unaffected, and DirectX 9 and OpenGL are not covered. Light Feather can guess the API without touching the running game: read the import table of the exe on disk, and of the engine DLLs in its folder, looking for `d3d11.dll`, `d3d10.dll`, `d3d12.dll`, `d3d9.dll`, `opengl32.dll` or `vulkan-1.dll`. Setting the token for a game that does not need it does nothing.

Evidence. Microsoft's support page and blog posts describe the gain. Windows offers a per-app opt-out, and this machine uses it for VALORANT. I found no independent latency measurement before the search budget ran out.

Recommendation.
- Per game, persistent and journaled: `SwapEffectUpgradeEnable=1;` for DirectX 10 and 11 games played windowed or borderless.
- Never override an existing `SwapEffectUpgradeEnable=0;`. Someone turned it off on purpose.
- Leave the global value alone unless the user asks.
- No admin needed.

Grade: moderate. Should.

## 7. VRR detection and frame-cap advice

Detection, best source first.
- NVIDIA: `NvAPI_Disp_GetVRRInfo`, ID 0xDF8FDA57. Get the display ID from `NvAPI_DISP_GetGDIPrimaryDisplayId`, 0x1E9D8A31, or from `NvAPI_DISP_GetDisplayIdByDisplayName`, 0xAE457190, with a name like `\\.\DISPLAY1`. `NV_GET_VRR_INFO_V1` is 24 bytes with version `24 | (1 << 16)`. The bitfield at offset 4: bit 0 enabled, bit 1 possible, bit 2 requested, bit 3 indicator enabled, bit 4 display in VRR mode. This machine returns 0, so VRR is not possible.
- AMD: ADLX has a per-display FreeSync interface. I did not verify its exact name in this run.
- Any vendor: the EDID, in `HKLM\SYSTEM\CurrentControlSet\Enum\DISPLAY\<model>\<instance>\Device Parameters\EDID`, REG_BINARY, readable without admin. The range-limits descriptor, tag 0xFD, gives the vertical range. A wide range hints at adaptive sync but does not prove it. This panel declares 60 to 165 Hz and cannot do VRR.
- DXGI tearing support only says the OS allows tearing in windowed flip mode. It says nothing about the monitor.

Advice. With VRR on, Blur Busters' G-SYNC 101 tests recommend G-SYNC on, V-Sync on in the driver, and a frame cap a few FPS below the maximum refresh rate, so frames stay inside the VRR range and never queue behind V-Sync. That page returned HTTP 403 in this run, so this is from my memory of the article and not re-checked. Games with NVIDIA Reflex set their own cap.

Light Feather can show "VRR is active, consider a cap of N FPS" and, on NVIDIA, write the cap into the game's driver profile as in section 17.

Grade: moderate. Could.

## 8. HAGS, detect and advise

Where it lives. `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode`, REG_DWORD, 2 on and 1 off. A change needs a reboot. The live state comes from `KMTQAITYPE_WDDM_2_7_CAPS` bit 1. When the registry and the live state disagree, a change is waiting for a reboot.

Evidence.
- Microsoft's 2020 announcement says users should not notice significant changes and that Microsoft does not expect regressions. The feature is groundwork, not a speed-up.
- GamersNexus tested in 2020 on an i9-10900K and an i3-10100 and found no significant framerate or frametime gain in any game. F1 2019 on the i3 at 1080p went from 167 to 163 FPS, about 2.4% slower. Red Dead Redemption 2 on the i3 had much worse frametimes with HAGS on, around 18 ms against 10 to 11 ms, which the author put down to a driver bug.
- NVIDIA's Streamline documentation lists HAGS as a requirement for DLSS Frame Generation.
- OBS's knowledge base says HAGS can cause performance problems and failures with OBS and hardware encoders, and suggests turning it off as a troubleshooting step.

Recommendation. Never toggle HAGS as part of a boost. It is system-wide and needs a reboot. Detect it and advise. If the user plays a game with DLSS Frame Generation and HAGS is off, say that Frame Generation needs it. If the user streams with OBS and reports encoder lag, point to OBS's advice.

Grade: weak. Could, as advice only.

## 9. Audit of leftover graphics tweaks, MPO included

Guides tell people to set registry values, and a year later nobody remembers why. Light Feather can find these values, explain each one with a source, and offer a journaled undo.

MPO. `HKLM\SOFTWARE\Microsoft\Windows\Dwm\OverlayTestMode = 5`, REG_DWORD, turns off multi-plane overlay. Guides spread it as a cure for flicker and stutter, and NVIDIA's KB 5157 ships a disable file and a restore file. The current KB, updated September 28, 2026, says MPO lets the GPU compose image layers on its own, which can improve performance and reduce power use. Both files need a restart. It adds that Release 610 drivers support MPO on every monitor of a multi-monitor setup on Blackwell GPUs, with Windows builds 26100.7705 or 26200.7705 or later. Reports disagree on whether recent Windows 11 builds still honor the value, and I could not settle that.

The driver caps from section 1 show what the hardware supports, not whether DWM uses it. Here the driver offers four planes and the registry value turns them off.

Other values on this machine and what to say about them:
- `GraphicsDrivers\GPUPreemptionLevel = 1`. Microsoft does not document it, and I found no measurement behind it. Show it as "unknown origin, no documented effect".
- NVIDIA Base Profile: power mode "prefer maximum performance" (section 18), V-Sync forced off globally, one pre-rendered frame globally, unlimited shader cache. Show each with its effect. Forcing V-Sync off globally also works against the usual G-SYNC setup on VRR monitors.
- `HwSchMode` (section 8), the fullscreen-optimization values (section 10) and the MMCSS values (section 13).

Recommendation. Show the audit in the UI with one line and one source per item. Offer "restore the Windows default" for `OverlayTestMode`, journaled. That needs admin, which Light Feather has, and a restart. Never fix anything silently and never add these values.

Grade: moderate. Should.

## 10. Disable fullscreen optimizations

Per game. `HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers`, value name the full exe path, REG_SZ, layer `DISABLEDXMAXIMIZEDWINDOWEDMODE`. The Compatibility tab writes it with a `~ ` prefix and space-separated layers, for example `~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE` for VALORANT here. The same key under HKLM applies to every user and needs admin. The layer applies when the game starts.

Global. `HKCU\System\GameConfigStore` values `GameDVR_FSEBehaviorMode`, `GameDVR_HonorUserFSEBehaviorMode`, `GameDVR_DXGIHonorFSEWindowsCompatible` and `GameDVR_FSEBehavior`. Guides set them to 2, 1, 1 and 2. Microsoft documents none of them.

Evidence.
- Microsoft's December 2019 post explains that fullscreen optimizations run an exclusive-fullscreen game as a borderless window, and DWM hands the screen back to the game when nothing else is visible. Microsoft says almost all users get the same performance as exclusive fullscreen and that its telemetry shows it as good or better on average. It suggests turning it off for a single game only if that game regresses.
- A Blur Busters forum user measured Counter-Strike 2 end-to-end latency with PresentMon at 8.9 ms in exclusive fullscreen and 8.7 ms borderless. That is one user's numbers, not a controlled study. Earlier forum tests found no average input-lag increase from FSO. I saw both through search-result summaries and did not open the threads.

Recommendation. Do not apply it by default and never touch the global values. A per-game "disable fullscreen optimizations" switch is fine as a labeled troubleshooting option, journaled and persistent.

Grade: placebo for the global values, weak at best per game. Avoid.

## 11. Raise the game's GPU scheduling priority

The API. `D3DKMTSetProcessSchedulingPriorityClass(IntPtr hProcess, D3DKMT_SCHEDULINGPRIORITYCLASS priority)` in gdi32.dll, returning NTSTATUS. Classes: IDLE 0, BELOW_NORMAL 1, NORMAL 2, ABOVE_NORMAL 3, HIGH 4, REALTIME 5. `D3DKMTGetProcessSchedulingPriorityClass(IntPtr, out int)` reads it. On this machine both needed a handle with `PROCESS_SET_INFORMATION`, 0x200. Handles opened with `PROCESS_QUERY_LIMITED_INFORMATION` or `PROCESS_QUERY_INFORMATION` failed with STATUS_ACCESS_DENIED, 0xC0000022. OBS enables `SeIncreaseBasePriorityPrivilege` before it asks for HIGH or REALTIME.

The similar calls do not help from outside. DXGI's `IDXGIDevice::SetGPUThreadPriority` and the per-context D3DKMT priority calls act on the caller's own device or contexts, so only the game could use them.

Who uses it. OBS raises its own process to HIGH when HAGS is on and REALTIME when it is off. The 24.0.3 change fixed encoder lag when games pushed the GPU past 95%, and the OBS developers warned that games running alongside lose a little performance. So the class does change scheduling when the GPU is contended.

Why not for the game.
- Nobody has shown a benefit for a game. When the game is the only heavy GPU user, nothing competes with it.
- A higher class starves DWM, capture tools and overlays. DWM composes windowed games and draws the cursor. Starving it causes the stutter a boost is meant to remove.
- It needs a write handle to the game. Kernel anti-cheat drivers protect game processes, so the open may fail, and it may be logged or flagged.

Grade: weak. Avoid.

## 12. Lower the GPU priority of background survivors

The same API in the other direction. For processes the user kept running that the game does not need, such as a browser playing music, a chat client or an Electron app with hardware acceleration, set BELOW_NORMAL, 1. Lowering needs no privilege.
- Pick candidates from the PDH counters in section 3, processes with real GPU engine use.
- Read the old class first. Journal it with the PID and the process start time, and restore it at exit if that same process still runs.
- Never touch dwm.exe, csrss.exe, the game and its children, the launcher, anti-cheat, OBS and other capture tools, voice chat or overlays.

When the GPU is contended, the scheduler runs the game's work ahead of theirs. When it is not, nothing changes. Nobody has measured this for games. It follows the memory report's advice to lower memory and IO priority of survivors.

Grade: weak. Could.

## 13. MMCSS "GPU Priority" value

The tweak edits `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games`, setting `GPU Priority`, usually with `Priority=6` and `Scheduling Category=High`. Microsoft's MMCSS page describes the GPU Priority value this way: "This priority is not yet used." It says the same of `SFIO Priority`. The remaining values only affect threads that join the "Games" task through `AvSetMmThreadCharacteristics`, and few games do.

Grade: placebo. Avoid. The audit can report changed values as having no effect.

## 14. Stop animated wallpaper engines

What Light Feather does today. `Defaults.GamingPaths` contains `\steamapps\` and `\steam\`. Wallpaper Engine lives in `steamapps\common\wallpaper_engine` and Wallpaper Alive in `steamapps\common\Wallpaper Alive`, so `Defaults.IsGaming` returns true for both and neither ever closes. Lively is a Store app and sits outside those paths.

What they cost. Wallpaper Engine pauses itself in-game by default, but a paused wallpaper keeps its memory. Its documentation offers a "Stop (free memory)" playback choice for other fullscreen apps and per-app rules that stop wallpapers while a chosen exe runs. Before any game started, the memory report measured Wallpaper Engine's web renderer `webwallpaper64.exe` at 120 MB of dedicated VRAM on this 6 GB GPU. On a second monitor, or next to a windowed game, an animated wallpaper also keeps using GPU time.

Control.
- Wallpaper Engine documents a command line on its main exe: `wallpaper64.exe -control pause`, `-control stop` to stop all wallpapers, and `-control play` to resume from either. Use `stop` before the game and `play` at exit. Matching "stop" with the "Stop (free memory)" setting is my inference. Leave "Wallpaper Engine Service" alone, it renders nothing.
- Lively documents `--play true` and `--play false` for `Lively.exe` and its `livelycu` command utility. Its other examples put an `app` verb first, so check the exact form before shipping.
- Wallpaper Alive has no documented command line. Close `WallpaperAlive.exe` and reopen it at exit, as Light Feather does for other apps.

Recommendation. Add a list of known wallpaper engines that wins over `GamingPaths`: `wallpaper32.exe`, `wallpaper64.exe`, `webwallpaper64.exe`, `edgewallpaper64.exe`, `wallpaperui.exe`, `WallpaperAlive.exe`, `WallpaperAliveMenu.exe`, `Lively.exe`. Prefer the engine's own stop command to killing it, so playlists and settings survive. Journal whether each was running, so the exit step only resumes what was running before.

Grade: moderate. The vendor's documentation plus a VRAM figure measured here. Should.

## 15. Transparency, animations and the static wallpaper

Light Feather turns off window animations and transparency and hides the static wallpaper, in `VisualTweak.DisableEffects` and `VisualTweak.HideWallpaper`.

In exclusive fullscreen, and in borderless or FSO games that get independent flip, DWM does not compose the game's frames, so a hidden desktop costs nothing. In composed windowed mode DWM composes every frame, but transparency only costs something where a transparent surface such as the taskbar is on screen. A static wallpaper is a single image held in memory, about 8 MB at 1080p and 33 MB at 4K. I found no measurement of an FPS effect for any of these.

The costs are real. Each change broadcasts `WM_SETTINGCHANGE` and every window repaints. And the user's desktop visibly changes.

Recommendation. Keep these as an optional "clean desktop" look applied before the game starts, and do not present them as performance features. In this area the refresh-rate check and the wallpaper-engine stop are the steps that matter.

Grade: placebo for performance. Avoid as a performance claim.

## 16. Background recording off, narrowed Game DVR tweak

Values:
- `HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR\AppCaptureEnabled`, DWORD, the master switch for Game Bar capture.
- `HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR\HistoricalCaptureEnabled`, DWORD, "record in the background", off by default. Related values on this machine: `HistoricalBufferLength=30`, `HistoricalCaptureOnBatteryAllowed=1`, and a custom 1280x720 encode at 4 Mbps.
- `HKCU\System\GameConfigStore\GameDVR_Enabled`, DWORD.
- Policy: `HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR\AllowGameDVR`, DWORD, 0 blocks Game DVR for every user. It is 0 here.

Only background recording costs anything continuously, because it keeps a video encoder running for every frame of play. With it off, Game Bar does nothing until the user presses a capture key. I found no measured FPS cost before the search budget ran out. NVIDIA's Instant Replay is the same idea inside the NVIDIA overlay, and Wallpaper Engine's performance page names NVIDIA ShadowPlay among the tools that add load.

What Light Feather does today. `RegistryTweak.ApplyGame` sets `AppCaptureEnabled=0` and `GameDVR_Enabled=0` every session. That disables screenshots and clips the user may want and does little else when background recording is already off.

Recommendation. Narrow it. For the session, set only `HistoricalCaptureEnabled=0` when it is 1, journaled. Leave the capture master switch alone unless the user opts in. I could not verify whether Game Bar notices the change while running, so set it before the game starts.

Grade: weak. Should, in the narrowed form.

## 17. NVIDIA per-game driver profile preset

Feasibility is proven here. The read-only probe loaded `nvapi64.dll`, initialized NVAPI, read the driver version, read the Base Profile and found five game profiles by exe name. It never called a Set or Save function.

Calling NVAPI from C#. The DLL exports one function, `nvapi_QueryInterface(uint id)`, cdecl, which returns a function pointer. Wrap each pointer in a cdecl delegate with `Marshal.GetDelegateForFunctionPointer`. Light Feather builds as AnyCPU with Prefer32Bit off, so it loads `nvapi64.dll`. A 32-bit build would need `nvapi.dll`. The IDs below come from NVIDIA's MIT-licensed `nvapi_interface.h` on GitHub.

| Function | ID |
|---|---|
| NvAPI_Initialize | 0x0150E828 |
| NvAPI_Unload | 0xD22BDD7E |
| NvAPI_GetErrorMessage | 0x6C2D048C |
| NvAPI_SYS_GetDriverAndBranchVersion | 0x2926AAAD |
| NvAPI_EnumPhysicalGPUs | 0xE5AC921F |
| NvAPI_GPU_GetFullName | 0xCEEE8E9F |
| NvAPI_GPU_GetConnectedDisplayIds | 0x0078DBA2 |
| NvAPI_DISP_GetGDIPrimaryDisplayId | 0x1E9D8A31 |
| NvAPI_DISP_GetDisplayIdByDisplayName | 0xAE457190 |
| NvAPI_DISP_GetMonitorCapabilities | 0x3B05C7E1 |
| NvAPI_Disp_GetVRRInfo | 0xDF8FDA57 |
| NvAPI_DRS_CreateSession | 0x0694D52E |
| NvAPI_DRS_DestroySession | 0xDAD9CFF8 |
| NvAPI_DRS_LoadSettings | 0x375DBD6B |
| NvAPI_DRS_SaveSettings | 0xFCBC7E14 |
| NvAPI_DRS_CreateProfile | 0xCC176068 |
| NvAPI_DRS_DeleteProfile | 0x17093206 |
| NvAPI_DRS_GetCurrentGlobalProfile | 0x617BFF9F |
| NvAPI_DRS_SetCurrentGlobalProfile | 0x1C89C5DF |
| NvAPI_DRS_GetBaseProfile | 0xDA8466A0 |
| NvAPI_DRS_GetProfileInfo | 0x61CD6FD6 |
| NvAPI_DRS_FindProfileByName | 0x7E4A9A0B |
| NvAPI_DRS_CreateApplication | 0x4347A9DE |
| NvAPI_DRS_DeleteApplicationEx | 0xC5EA85A1 |
| NvAPI_DRS_GetApplicationInfo | 0xED1F8C69 |
| NvAPI_DRS_EnumApplications | 0x7FA2173A |
| NvAPI_DRS_FindApplicationByName | 0xEEE566B2 |
| NvAPI_DRS_SetSetting | 0x577DD202 |
| NvAPI_DRS_GetSetting | 0x73BF8338 |
| NvAPI_DRS_EnumSettings | 0xAE3039DA |
| NvAPI_DRS_DeleteProfileSetting | 0xE4A26362 |
| NvAPI_DRS_RestoreProfileDefaultSetting | 0x53F0381E |

Structs, packed to 4 bytes. A version word is `sizeof | (n << 16)`. Allocate with `Marshal.AllocHGlobal`, zero the buffer, write the version, and read fields by offset.
- `NVDRS_SETTING_V1`: 12320 bytes, version 0x13020. settingName at 4, 2048 WCHAR. settingId 4100, settingType 4104, settingLocation 4108, isCurrentPredefined 4112, isPredefinedValid 4116, predefined DWORD value 4120, current DWORD value 8220. Setting type 0 is DWORD.
- `NVDRS_PROFILE_V1`: 4116 bytes, version 0x11014. profileName at 4, isPredefined 4104, numOfApps 4108, numOfSettings 4112.
- `NVDRS_APPLICATION_V4`: 20492 bytes, version 0x4500C. isPredefined at 4, appName at 8, then userFriendlyName, launcher and fileInFolder, 4096 bytes each, a 4-byte flags word, and commandLine. I first sized it at 20488 and got -9, `NVAPI_INCOMPATIBLE_STRUCT_VERSION`.
- `FindApplicationByName` takes the exe name as a 4096-byte UTF-16 buffer.
- Setting location: 0 current profile, 1 global profile, 2 base profile, 3 default.

Status codes worth handling: 0 OK, -1 error, -4 not initialized, -6 no NVIDIA device, -9 incompatible struct version, -104 not supported, -137 invalid user privilege, -157 driver reload required, -158 set not allowed, -160 setting not found, -163 profile not found, -164 profile name in use, -166 executable not found, -167 executable already in use.

Settings worth offering. The documented ones are in NVIDIA's `NvApiDriverSettings.h`. The hidden ones come from nvidiaProfileInspector's `CustomSettingNames.xml`.

| Setting | ID | Values |
|---|---|---|
| Max frame rate, `FRL_FPS` | 0x10835002 | 0 off, else FPS up to 0x3FF |
| Max pre-rendered frames, `PRERENDERLIMIT` | 0x007BA09E | 0 app-controlled, 1 is what "Low Latency Mode: On" sets |
| Ultra Low Latency, control panel state, hidden | 0x0005F543 | 0 off, 1 on, 2 ultra |
| Ultra Low Latency, enabled, hidden | 0x10835000 | 0 or 1 |
| Power management, `PREFERRED_PSTATE` | 0x1057EB71 | 0 adaptive, 1 prefer max, 2 driver controlled, 3 consistent performance, 4 prefer min, 5 optimal power, the default |
| V-Sync, `VSYNCMODE` | 0x00A879CF | app-controlled 0x60925292, force off 0x08416747, force on 0x47814940 |
| G-SYNC global mode, `VRR_MODE` | 0x1194F158 | 0 off, 1 fullscreen only, the default, 2 fullscreen and windowed |
| Per-app VRR, `VRR_APP_OVERRIDE` | 0x10A879CF | 0 allow, 1 force off, 2 disallow, 3 ULMB, 4 fixed refresh |
| Optimus rendering, `SHIM_RENDERING_MODE` | 0x10F9DC81 | 0x10 auto, the default, 0x01 use the dGPU, 0 integrated |
| Preferred refresh rate, hidden | 0x0064B541 | 1 highest available |

What the settings are worth.
- Low Latency Mode limits how many frames the CPU can queue ahead of the GPU. NVIDIA introduced Ultra with driver 436.02 in 2019 and claimed up to 33% lower latency in GPU-bound DirectX 9 and 11 games. It does nothing for DirectX 12 or Vulkan, where the game controls queuing. Games with NVIDIA Reflex manage the queue themselves.
- On the Blur Busters forum, users report that Ultra can add latency or repeat frames when the GPU is not fully loaded, because it times frame delivery just in time. These are second-hand reports.
- A frame cap below the refresh rate is the standard VRR advice from section 7.

Timing. The driver applies profile settings when the game starts. Write them before launch and keep them for the whole session. Changing them while the game runs does not affect it.

Writing and undoing one setting:
1. `DRS_CreateSession`, `DRS_LoadSettings`.
2. `DRS_FindApplicationByName(exe name)`. If it returns -166, create a profile named something like "Light Feather - game.exe" with `DRS_CreateProfile`, attach the exe with `DRS_CreateApplication`, and journal that Light Feather created it.
3. `DRS_GetSetting` on the game's profile. Journal the setting ID, the location and, when the location is 0, the value.
4. Location 0 with a value that is not predefined means the user set it. Leave it unless the user opts in to override.
5. `DRS_SetSetting(session, profile, NVDRS_SETTING_V1 { version, settingId, settingType = 0, u32CurrentValue })`, then `DRS_SaveSettings`, then `DRS_DestroySession`.
6. Undo, only if the value still equals what Light Feather wrote: if the old location was 0, set the old value back. Otherwise call `DRS_DeleteProfileSetting` so the profile inherits again, or `DRS_RestoreProfileDefaultSetting` on a predefined profile. If Light Feather created the profile, call `DRS_DeleteProfile`. Then save.

Never write the Base or global profile. That is where this user's own tweaks live.

The NVIDIA app and Control Panel write the same settings database, so this is ordinary driver configuration and never touches the game process. Light Feather already runs elevated. I did not test whether `SaveSettings` works without admin; status -137 exists for that case.

Grade: weak for the benefit, proven for feasibility. Could, as an opt-in per-game "low latency" preset: one pre-rendered frame for GPU-bound DirectX 11 games without Reflex, and a frame cap on VRR displays.

## 18. NVIDIA "Prefer maximum performance"

`PREFERRED_PSTATE = 1` keeps the GPU clocked high. The FPS Review compared the power modes in December 2019 on an RTX 2060 SUPER and an RTX 2080 SUPER across five games. FPS differences were tiny and inconsistent, the setting sometimes hurt, and idle power rose sharply. They recommended the default, Optimal Power. On a laptop the extra heat can also cost boost clock under load. This user has it set globally.

Grade: placebo for FPS, with a real cost in power and heat. Avoid. Report it in the audit.

## 19. AMD and Intel driver settings

AMD ADLX. `IADLX3DSettingsServices` in ADLX's `I3DSettings.h` covers Anti-Lag, Chill, Boost, Image Sharpening, Enhanced Sync, Wait for Vertical Refresh, Frame Rate Target Control, anti-aliasing, morphological AA, anisotropic filtering, tessellation, Radeon Super Resolution and a shader-cache reset. Every getter takes only an `IADLXGPU*`, and the header calls Radeon Super Resolution global for all supported GPUs. There is no per-application call. So "per game" on AMD means changing a global setting before launch and restoring it at exit, journaled. If Light Feather is killed mid-session the change stays until the next start replays the journal, which is worse than NVIDIA's per-game profiles. ADLX is a C++ interface. The SDK's C# samples go through a wrapper DLL, which does not fit a single exe built on P/Invoke unless the vtables are called by hand. I did not confirm the runtime DLL name in this run. AMD's older ADL library has `ADL2_ApplicationProfiles_*` functions, and I could not check whether current Adrenalin per-game settings go through them.

Intel IGCL. `ctlGetSet3DFeature(ctl_device_adapter_handle_t hDAhandle, ctl_3d_feature_getset_t* pFeature)`. The struct, in order: `uint32 Size; uint8 Version; ctl_3d_feature_t FeatureType; char* ApplicationName; int8 ApplicationNameLength; bool bSet; ctl_property_value_type_t ValueType; ctl_property_t Value; int32 CustomValueSize; void* pCustomValue`. `ApplicationName` takes the exe name without a path, and an empty string means the global setting. Features include frame pacing 0, endurance gaming 1, frame limit 2, gaming flip modes 9, adaptive sync plus 10, app profiles 11, low latency 16 and frame generation 17. `ctl_3d_feature_details_t.PerAppSupport` says whether a feature works per app. So Intel has real per-application settings. I believe the runtime is `ControlLib.dll`, installed with the driver, but did not confirm it.

Grade: weak. Could, after the NVIDIA path ships, starting with read-only detection.

## 20. Notifications and Do Not Disturb

Detection. `SHQueryUserNotificationState(out int state)` in shell32.dll returns an HRESULT. States: 1 not present, meaning locked or screen saver; 2 busy, a fullscreen app or presentation settings; 3 an exclusive-fullscreen Direct3D app; 4 presentation mode; 5 accepts notifications; 6 quiet time after a first sign-in or an upgrade; 7 a Store app is running. It returned 5 at the desktop here.

Windows 11 has automatic Do Not Disturb rules, one of them for playing a game. I believe it is on by default but did not re-check that in this run. The rule depends on Windows recognizing the game. The settings sit in binary CloudStore blobs with no public API, which are fragile to edit.

The blunt switch is `HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications\ToastEnabled`, DWORD, 1 on and 0 off. It silences all app toasts. I did not verify whether a change applies to a running session.

Recommendation. Detect and advise. If a borderless game runs and the state still reads 5 during play, Windows is not treating it as a game, so point the user to the Do Not Disturb settings. A session-only `ToastEnabled=0`, opt-in and journaled, can follow once someone confirms it applies live.

Grade: weak. Could.

## 21. When each change applies and how to undo it

| Change | When Windows or the driver reads it | Scope in Smart Boost | Undo |
|---|---|---|---|
| GPU preference | Game's device creation | Per game, persistent, set before launch | Old string, or delete the value |
| Windowed optimizations | Game's swap-chain creation | Per game, persistent, set before launch | Old string, or remove the token |
| Fullscreen-optimization layer | Game's process start | Per game, troubleshooting only | Old string, or delete the value |
| NVIDIA profile settings | Game's process start | Per game, set before launch, kept for the session or persistent | Old value, delete the setting, or delete the profile |
| Refresh rate | Immediately | Session, before launch | `ChangeDisplaySettingsExW(name, NULL, NULL, 0, NULL)` |
| Wallpaper engine stop | Immediately | Session | `-control play` or relaunch |
| Background GPU priority | Immediately | Session | Old class, matched by PID and start time |
| Background recording off | Game Bar, probably at its next capture session | Session, before launch | Old DWORD |
| HAGS, MPO | Boot | Never automatic, audit only | Old DWORD or delete, then restart |

Two rules apply to every row. Restore a value only if it still equals what Light Feather wrote, so a change the user made in Settings or the NVIDIA app during the session survives. And keep per-game persistent changes in their own journal, separate from the session journal in `active.json`, so ending a session does not undo them and removing a game from Smart Boost does.

## 22. What stayed unverified

The shared web search budget ran out during this research. After that I only fetched known official URLs. These points stay open:
- The FPS cost of Game DVR background recording and of NVIDIA Instant Replay.
- The GPU cost of Auto HDR.
- Independent latency measurements of "Optimizations for windowed games".
- Any measured effect of DWM transparency or animations on game FPS.
- Whether `OverlayTestMode=5` still disables MPO on 24H2 and later builds.
- Whether DXGI restores the dynamic desktop mode or the registry mode when an exclusive-fullscreen game exits.
- Whether changes to `ToastEnabled` and `HistoricalCaptureEnabled` apply without restarting whatever reads them.
- Whether Windows 11's "do not disturb while playing a game" rule is on by default.
- The exact Lively command form.
- ADLX's runtime DLL name and FreeSync interface, and whether ADL's application-profile functions still drive Adrenalin per-game settings.
- Intel IGCL's runtime DLL name.
- Blur Busters' G-SYNC 101 settings page, which returned HTTP 403. The frame-cap advice in section 7 is from memory.
- The Blur Busters forum figures in section 10, which I read only through search-result summaries.
- Whether `NvAPI_DRS_SaveSettings` works without admin.
- How much the Optimus copy in hybrid mode costs compared with MUX mode.

## Sources

Microsoft
- KMTQUERYADAPTERINFOTYPE: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/ne-d3dkmthk-_kmtqueryadapterinfotype
- d3dkmthk.h in Microsoft's win32metadata, with numeric values: https://github.com/microsoft/win32metadata/blob/a40ed3186943620f304649a077b78f8271034736/generation/WinSDK/RecompiledIdlHeaders/shared/d3dkmthk.h
- windows-rs Direct3D KMT bindings: https://github.com/microsoft/windows-rs/blob/ac9f713f12ba61f08ad93636c7b5d602988b8320/crates/libs/sys/src/Windows/Wdk/Graphics/Direct3D/mod.rs
- WSL kernel copy of d3dkmthk.h: https://raw.githubusercontent.com/microsoft/WSL2-Linux-Kernel/linux-msft-wsl-6.6.y/include/uapi/misc/d3dkmthk.h
- D3DKMT_WDDM_2_7_CAPS, via ntdoc: https://ntdoc.m417z.com/d3dkmt_wddm_2_7_caps
- D3DKMT_WDDM_2_9_CAPS: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmdt/ns-d3dkmdt-d3dkmt_wddm_2_9_caps
- D3DKMT_WDDM_3_0_CAPS: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmdt/ns-d3dkmdt-d3dkmt_wddm_3_0_caps
- D3DKMT_HYBRID_DLIST_DLL_SUPPORT: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/ns-d3dkmthk-d3dkmt_hybrid_dlist_dll_support
- D3DKMTSetProcessSchedulingPriorityClass: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtsetprocessschedulingpriorityclass
- D3DKMT_SCHEDULINGPRIORITYCLASS: https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/ne-d3dkmthk-_d3dkmt_schedulingpriorityclass
- IDXGIFactory6::EnumAdapterByGpuPreference: https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_6/nf-dxgi1_6-idxgifactory6-enumadapterbygpupreference
- DXGI_GPU_PREFERENCE: https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_6/ne-dxgi1_6-dxgi_gpu_preference
- DISPLAYCONFIG_PATH_INFO: https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_path_info
- ChangeDisplaySettingsExW: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-changedisplaysettingsexw
- QUERY_USER_NOTIFICATION_STATE: https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-query_user_notification_state
- Multimedia Class Scheduler Service: https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service
- Hardware-accelerated GPU scheduling, 2020: https://devblogs.microsoft.com/directx/hardware-accelerated-gpu-scheduling/
- The redesigned graphics settings page: https://devblogs.microsoft.com/directx/navigating-the-redesigned-graphics-settings-page/
- DXGI flip model: https://devblogs.microsoft.com/directx/dxgi-flip-model/
- Demystifying full screen optimizations, December 2019: https://devblogs.microsoft.com/directx/demystifying-full-screen-optimizations/
- Dynamic refresh rate, June 2021: https://devblogs.microsoft.com/directx/dynamic-refresh-rate/
- Optimizations for windowed games in Windows 11: https://support.microsoft.com/en-us/windows/optimizations-for-windowed-games-in-windows-11-3f006843-2c7e-4ed0-9a5e-f9389e535952

NVIDIA
- KB 5157, Multi-Plane Overlay in Windows 11: https://nvidia.custhelp.com/app/answers/detail/a_id/5157
- Setting the preferred graphics processor: https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/nv3d/Setting_the_preferred_graphics_processor.htm
- Using Optimus hybrid: https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/nvcpl/Using_Optimus_Hybrid.htm
- Streamline SDK, DLSS Frame Generation requirements: https://developer.nvidia.com/rtx/streamline/get-started
- NVAPI headers, `nvapi_interface.h`, `NvApiDriverSettings.h`, `nvapi.h`, `nvapi_lite_common.h`: https://github.com/NVIDIA/nvapi
- Gamescom 2019 driver post, Ultra Low Latency: https://www.nvidia.com/en-gb/geforce/news/gamescom-2019-game-ready-driver
- AnandTech on driver 436.02: https://www.anandtech.com/show/14765

AMD and Intel
- ADLX repository and README: https://github.com/GPUOpen-LibrariesAndSDKs/ADLX
- ADLX `I3DSettings.h`: https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/ADLX/main/SDK/Include/I3DSettings.h
- Intel IGCL `igcl_api.h`: https://raw.githubusercontent.com/intel/drivers.gpu.control-library/master/include/igcl_api.h

Tools and vendor documentation
- nvidiaProfileInspector `CustomSettingNames.xml`: https://github.com/Orbmu2k/nvidiaProfileInspector/blob/master/nvidiaProfileInspector/CustomSettingNames.xml
- OBS D3D11 subsystem, GPU priority code: https://github.com/obsproject/obs-studio/blob/6b658101861d406e6e5c0e2d3c99fa094a0bfde4/libobs-d3d11/d3d11-subsystem.cpp
- OBS commit that added GPU priority: https://github.com/obsproject/obs-studio/commit/ec769ef008b748f7dfba211daec9eb203ea4bea0
- OBS 24.0.3 GPU priority fix testing thread: https://obsproject.com/forum/threads/obs-studio-24-0-3-gpu-priority-fix-testing.111669/
- OBS knowledge base on HAGS: https://obsproject.com/kb/hags
- PresentMon console README: https://raw.githubusercontent.com/GameTechDev/PresentMon/main/README-ConsoleApplication.md
- Wallpaper Engine command line: https://help.wallpaperengine.io/en/functionality/cli.html
- Wallpaper Engine in-game performance: https://help.wallpaperengine.io/en/performance/game.html
- Lively command line controls: https://github.com/rocksdanister/lively/wiki/Command-Line-Controls
- Eleven Forum, graphics preference registry values: https://www.elevenforum.com/t/change-graphics-performance-preference-for-apps-in-windows-11.5675/
- gHacks, windowed games optimization: https://www.ghacks.net/2022/08/25/how-to-optimize-windows-11-for-windowed-games/

Measurements and forum reports
- GamersNexus, HAGS benchmarks: https://gamersnexus.net/guides/3599-windows-10-hardware-accelerated-gpu-scheduling-benchmarks
- The FPS Review, NVIDIA power modes compared: https://www.thefpsreview.com/2019/12/04/nvidia-geforce-driver-power-mode-settings-compared/11/
- Blur Busters forum, FSO vs exclusive fullscreen: https://forums.blurbusters.com/viewtopic.php?t=7818&start=20
- Blur Busters forum, Windows 10 fullscreen exclusive optimization: https://forums.blurbusters.com/viewtopic.php?t=4890
- Blur Busters forum, NVIDIA Low Latency Mode: https://forums.blurbusters.com/viewtopic.php?t=7317
- Blur Busters G-SYNC 101, optimal settings, HTTP 403 in this run: https://blurbusters.com/gsync/gsync101-input-lag-tests-and-settings/14/
