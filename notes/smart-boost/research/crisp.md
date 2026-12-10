# Crisp picture for Smart Boost

Research key: `crisp`.

Scope: the "crisp, high-contrast" look of game edits (the Valorant montage style: saturated colour, punchy contrast, sharp edges) applied live to the game itself, with no editing software. Code: `src/Smart/CrispPicture.cs` (vibrance, contrast, the watcher), `src/Smart/Sharpener.cs` (sharpening), `src/Smart/Nvapi.cs`. Dev tools: `LightFeather.exe --crisp-test screens|live [--sharpen]` and `--sharpen-test`.

## Bottom line

1. The look has three parts: saturation, mid-tone contrast and sharpening. Light Feather does all three while the game is in front, on the game's screen only, and puts the screen back when another window comes to the front.
2. Saturation and contrast are made by the display hardware after the game's frame is finished, so they cost the game nothing: NVIDIA's digital vibrance (NVAPI `SetDVCLevelEx`, the NVIDIA Control Panel's setting) and an S-curve on top of the screen's gamma ramp (`SetDeviceGammaRamp`).
3. Sharpening is AMD's FidelityFX CAS (Contrast Adaptive Sharpening), run by Light Feather on each frame the game shows, read straight from Windows' capture buffer. Windows Graphics Capture, the API OBS, Discord and the Snipping Tool use, hands over the game window's frames; the GPU sharpens them and a click-through window over the game shows the result, the way scaling tools such as Magpie work. Nothing is loaded into the game and none of its graphics calls are hooked, so anti-cheat has nothing to see.
4. Sharpening runs only while it takes no frames from the game. Left to run everywhere, it cost ULTRAKILL at about 1,240 fps 4 to 5% of its average and about 20% of its 1% low, all of it above what the 165 Hz screen can show, and it cost a game that kept the graphics card full 9% of its frames. Most of that is Windows' capture: dwm takes about 12% of the GPU's 3D engine whenever a window is captured at 165 Hz, whatever is drawn; Light Feather's own pass takes about 4.5%. So a guard (`SharpenGuard`) lets it run only while the game's frame rate is at most 1.5 times the screen's refresh rate and the card has room. A faster game is held at 1.5 times the refresh rate by NVIDIA's own frame rate limiter, set in its driver profile, from its next launch (`FrameCap`). Measured through the product's code (round fourteen): held at 248 fps, ULTRAKILL ran 248 fps with a 1% low of 236 against 238 without sharpening, and the sharpened picture showed a new frame at every refresh; uncapped, and on a game that kept the card 98% busy, the guard held the sharpening back and the game kept every frame.
5. What sharpening still costs: each frame reaches the screen one refresh later (6 ms at 165 Hz), variable refresh (G-Sync, FreeSync) is off while it runs, and a game too fast for it is sharpened only from its next launch. The option says so and is a separate switch, so a competitive player can keep the colour and contrast without it. NVIDIA's own sharpening would cost no delay, but writing its driver settings from another app changed nothing on screen with driver 621.24 (below).

## Colour and contrast

- Strengths: light, medium and strong are vibrance 60, 70 and 80% and a contrast curve of 7, 12 and 18%, with sharpening 30, 50 and 80% (CAS sharpness). Medium is the default. Vibrance is only ever raised: a screen already at or above the target keeps its value.
- The curve is `s = x − a·sin(2πx)/2π`, which keeps black, mid-grey and white where they are and steepens the mid-tones. The existing ramp is sampled at `s(x)` rather than replaced, so a calibration profile or Night light stays on top.
- A watcher checks the foreground window every 250 ms. When the game is in front, it applies the look on the game's screen. When another window comes to the front, it puts the screen back. When the game moves to another screen, it moves too. Every 2 seconds it checks that its values are still there. If something else changed a value, Light Feather leaves that part to it from then on.
- Both settings outlive the process that set them, so they are journaled to `crisp.json` before they change. A Light Feather that crashed puts them back at its next start and at Exit (`CrispPicture.RestoreLeftover`).
- Each change is read back. If the driver or Windows did not take it (HDR mode ignores gamma ramps, for one), that part is undone and the rest stays.

## Sharpening

How a frame goes through:

1. `GraphicsCaptureItem` for the game's window (`IGraphicsCaptureItemInterop.CreateForWindow`), a free-threaded frame pool of three BGRA buffers on Light Feather's own D3D11 device, on the game's adapter. Cursor capture off, the yellow capture border off (`IsBorderRequired = false`).
2. The capture's minimum update interval set to 1 ms (`IGraphicsCaptureSession5.MinUpdateInterval`, Windows 11 24H2 and later). The default is 60 frames a second: on the dev machine's 165 Hz screen the sharpened picture changed only every third refresh (55 frames a second measured). Where Windows cannot lower it and the screen runs faster than 60 Hz, sharpening does not start: a picture that changes less often than the game's would look less smooth than no sharpening.
3. Each refresh, the newest frame in the pool is taken and older ones are dropped. The CAS pixel shader reads it in place: the pool's buffers are made bindable as shader input (bind flags 0x28 here), so a view is made once per buffer and nothing is copied. The frame goes back to the pool at the next one, a refresh later, long after the GPU has read it. A buffer that cannot be bound is copied into a texture of Light Feather's first (`CopySubresourceRegion`), the way it was done until round eight. The shader draws into a flip-model swap chain (flip discard, frame-latency waitable, at most one frame queued).
4. The swap chain belongs to a window that is click-through, topmost, layered, without a redirection bitmap and never activated, sized to the game's monitor. It hides itself when the game is not in front or does not fill its monitor, and shows again when it does.
5. Refused, with the reason in the log: a game in a window (it must fill its screen: full screen or borderless), a rotated screen, an HDR screen (the frames would need another format), and Windows before 24H2 on a fast screen (above).

Why not Desktop Duplication (DDA), which was built first:

- On this machine the first duplicated frame came as FP16 and the rest as BGRA: the copy texture has to follow each frame's format.
- DDA blacks out a window marked to stay out of capture (`WDA_EXCLUDEFROMCAPTURE`): 319 of 322 frames came back masked, so the overlay over its own duplicated screen flickered black. A window capture sees only the game's window, never the overlay, so the overlay needs no exclusion. It is left visible to capture, so a screen recorder shows the sharpened picture instead of a black rectangle.

Delay: the frame's `SystemRelativeTime` is the time Windows composes it for, about 4.3 ms after Light Feather receives it. Light Feather's own work takes 0.5 to 0.9 ms, so the sharpened frame shows one refresh after the game's own frame would have. The game also loses independent flip while it is captured: Windows composes it like a windowed game. dwm's share of the GPU went from 0 to about 4% at 55 captured frames a second and to about 12% at 165, also with nothing drawn over the game.

## Measured on the dev machine

Dell G15 5511, RTX 3060 Laptop on driver 621.24, one 1920×1080 panel at 165 Hz, Windows 11 (build 26300), ULTRAKILL (Unity, DX11, borderless). Multiplane overlay is off on this machine (`OverlayTestMode = 5`).

Colour and contrast:

| Run | Vibrance | Ramp at 64 / 128 / 192 |
|---|---|---|
| Before | 50% | 16448 / 32896 / 49344 (linear) |
| Medium, game in front | 70% | 15196 / 32911 / 50595 |
| Strong, game in front | 80% | 14571 / 32919 / 51221 |
| After the watcher stopped | 50% | 16448 / 32896 / 49344, exactly as before; journal removed |

The game's 3D engine load was 46.83% with colour and contrast off, 46.59% with them on, and 47.29% off again: noise. Screenshots and recordings do not show these two: the display applies them after the frame is captured.

Sharpening (CAS 50%):

- Edge contrast of the same frame before and after: +46 to +61% in probes, +74 to +127% in saved frames (the last one with the buffer read in place); a full-screen grab went from 0.037 to 0.074. CAS slightly darkens near-black pixels.
- GPU time per sharpened frame (timestamp queries, which include waiting behind the game's work): 0.36 to 0.52 ms at 165 frames a second; 0.6 to 1.0 ms at 55 a second, when the GPU's clock was lower.
- Game frame to sharpened frame: 0.62 to 0.65 ms of Light Feather's own work.
- The full watcher (sharpening, vibrance 70% and contrast +12%) put the screens back exactly: "Screens are back exactly as before", no journal left.

Frame rate with sharpening, Light Feather's frame meter, 20-second windows alternating off and on (round six at 55 frames a second, before the update-interval fix; round seven at 165):

| Round, sharpened frames a second | Off: avg / 1% low / 0.1% low | On | Change: avg / 1% low |
| --- | --- | --- | --- |
| Six, 55, copied (owner's settings) | 1094 / 481 / 302 | 1211 / 743 / 500 | +11% / +54% (the off window was slow) |
| Six, 55, copied (owner's settings) | 1225 / 796 / 507 | 1206 / 710 / 498 | −2% / −11% |
| Six, 55, copied (uncapped) | 1230 / 842 / 578 | 997 / 371 / 248 | −19% / −56% |
| Six, 55, copied (uncapped) | 1232 / 836 / 618 | 1215 / 734 / 497 | −1% / −12% |
| Seven, 165, copied | 1219 / 770 / 451 | 1149 / 645 / 479 | −6% / −16% |
| Seven, 165, copied | 1221 / 781 / 476 | 1188 / 684 / 581 | −3% / −12% |
| Seven, 165, copied | 1247 / 994 / 812 | 1156 / 645 / 437 | −7% / −35% |
| Eight, 165, read in place | 1115 / 576 / 358 | 1000 / 405 / 262 | −10% / −30% |
| Eight, 165, read in place | 1174 / 654 / 443 | 1168 / 676 / 493 | −0.5% / +3% |

- Over the five pairs at 165 frames a second, sharpening cost 5% of the average frame rate and 18% of the 1% low. The sharpened picture itself ran at 165 frames a second in every window, its 1% low at 128 to 132, with 0 to 2 stutters.
- Round eight also ran the capture with nothing drawn (the `hidden` variant below): 1069 / 565 / 383 and 1172 / 686 / 457 against 1115 and 1174 off, so Windows' capture alone cost 0 to 4%. The game alone at the end of round eight: 1230 / 829 / 609.
- ULTRAKILL runs far above the screen's refresh rate here, limited by the CPU, so any extra work shows. A game held near the refresh rate, and one that fills the graphics card, are measured below (rounds nine to fourteen).

Where the GPU time goes: Windows' GPU 3D engine counters, 10-second windows, twice each, with the sharpener's development switch `LF_SHARPEN_EXP` (no admin rights needed):

| Variant | GPU total | Light Feather | dwm |
| --- | --- | --- | --- |
| Sharpening off | 48.0–48.7% | 0 | 0 |
| `hidden`: captured, nothing drawn or shown | 61.5–62.2% | 0.1% | 12.6–12.7% |
| `passthru`: shown without CAS | 69.9–70.5% | 5.8–6.4% | 12.3–12.5% |
| `copy`: CAS, each frame copied first (round seven's way) | 71.3–71.8% | 7.3–7.8% | 12.1–12.5% |
| CAS, read in place (the product) | 70.9–71.2% | 6.9–7.0% | 12.3–12.6% |
| Captured into 16-bit float buffers, nothing drawn | 62.1% | 0.1% | 13.8–13.9% |

Reading in place saved about 0.5 points. Showing the overlay at all costs about 6 points of Light Feather's, most of it the full-screen pass and the present; CAS's own arithmetic about 1. dwm's 12% comes with the capture and does not change with what is drawn. 16-bit float capture buffers (the screen has automatic colour management on) made dwm's part larger, so the buffers stay 8-bit.

## Keeping the sharpening free (rounds nine to fourteen)

Rounds nine to fourteen looked for the conditions under which sharpening takes nothing from the game, then built a guard around them and measured it. Frame rates are Light Feather's frame meter over 20-second windows, as avg / 1% low; "picture" is the sharpened picture's own rate. The GPU-bound game is FrameBench `gpugame --draws 14`: a borderless 1920×1080 window with a heavy shader and no V-Sync, about 107 fps with the card 98% busy. From round twelve on, the game ran at above-normal priority and Light Feather below normal, as during a real boost.

Round nine, without administrator rights: GPU engine counters with ULTRAKILL held at 165 fps by the NVIDIA driver's limiter. The game took 9% of the 3D engine, Light Feather 4.5% (0.14 to 0.16 ms a frame) and dwm 12 to 13%. dwm's share was the same with the overlay window opaque instead of layered, and with the capture running and nothing shown, so it is the capture's. The sharpened picture showed nearly every game frame (2 or 3 skipped in 26 s). On the GPU-bound game, sharpening took it from 107 to 95 to 98 fps.

Round ten:

| Case | Off | Crisp picture on | Note |
| --- | --- | --- | --- |
| GPU-bound game, the first guard | 107 / 100, 107 / 102 | 106 / 100, 107 / 103 | The guard paused sharpening at 99% busy |
| GPU-bound game, sharpening without a guard | | 97 / 85, 98 / 86 | Picture 67 to 69 fps, 1% low 46 |
| ULTRAKILL held at 165 fps | 165 / 159, 165 / 160 | 165 / 160, 165 / 160 | Picture 161 to 162 fps, 1% low 82 to 90: refreshes missed |
| ULTRAKILL uncapped | 1243 / 914 | 1198 / 713 | |

Held exactly at the refresh rate, the driver's limiter drifts against the screen: some refreshes get no new frame, about four a second. So the cap went above the refresh rate. Round eleven, at twice the rate (330 fps) and normal priorities: 330 / 308, 311 and 316 alone; 330 / 273, 288 and 291 with the crisp picture, the picture at 165 with no refresh missed. The average held, the 1% low did not.

Round twelve, at boost priorities, two pairs each:

| ULTRAKILL | Off | Crisp picture on | Picture |
| --- | --- | --- | --- |
| Held at 206 fps (1.25 × 165) | 206 / 196, 206 / 199 | 206 / 197, 206 / 198 | 165 / 133, 0 stutters |
| Held at 248 fps (1.5 × 165) | 248 / 238, 248 / 238 | 248 / 237, 248 / 237 | 165 / 132 to 134, 0 stutters |
| Held at 330 fps (2 × 165) | 330 / 313, 330 / 316 | 330 / 290, 330 / 286 | 165 / 134 |
| Uncapped | 1243 / 925, 1243 / 926 | 1196 / 713, 1195 / 711 | 165 / 132 |

At 1.25 and 1.5 times the refresh rate, the game ran the same with sharpening and without, and every refresh showed a new frame. (The picture's 1% low of about 133 fps is when its presents are made, a refresh's worth of jitter, not frames shown twice: a missed refresh would read about 82.) 1.5 times was chosen: twice the margin against a late frame, and each refresh's frame is younger.

The guard: the boost's frame meter already reads the game's Present events, so the guard reads the game's frame rate from it each second (`FrameMeter.RecentFps`, the last two seconds of frames), with the card's 3D load from Windows' GPU counters. Sharpening starts once the frame rate has been at most 1.5 times the refresh rate (5% of spread allowed) for three readings and the card under 65% busy for three; it stops after three readings at a faster rate, or at 85% busy or more. A game that runs too fast gets the NVIDIA cap from its next launch. A game whose frames cannot be read (Vulkan, OpenGL) is sharpened only once the cap was in place at its launch. Round thirteen ran this and found the frame meter's reading going to 0 below about 1,000 fps: ETW hands events over per CPU buffer, a buffer that does not fill is flushed once a second, and a stream counted as current only for one second. It now counts for three. Round fourteen, the same test after that fix:

| Case | Off | Crisp picture on | What the guard did |
| --- | --- | --- | --- |
| GPU-bound game | 107 / 100, 105 / 98 | 105 / 99, 107 / 102 | Held sharpening back: card 98% busy |
| ULTRAKILL uncapped | 1243 / 899, 1242 / 887 | 1243 / 890, 1242 / 887 | Held it back at 1,246 fps and asked for the cap at 248 |
| ULTRAKILL held at 248 fps | 248 / 238, 248 / 238 | 248 / 236, 248 / 236 | Sharpened from 2 to 4 s in; picture 165 / 132 to 133, 0 stutters |

The colour and contrast stayed on in every window, and the screens were put back exactly each time. Not measured: a game that the CPU alone holds between the refresh rate and 1.5 times it, without a cap. The guard lets sharpening run there.

## Sharpening: what else was tried

- The NVIDIA driver profile settings for sharpening and Image Scaling are hidden settings. Writing them through NVAPI DRS from a third-party process with the public call returned status -160 (`NVAPI_SETTING_NOT_FOUND`) for every ID tried on driver 621.24. Setting the NIS global switch had no visible effect and was reverted. In round nine, the internal-capable call (`NvAPI_DRS_SetSettingEx`) accepted the older sharpening settings (enable 0x00598928, amount 0x002ED8CD) in ULTRAKILL's profile, but nothing changed on screen: text edges in captured frames were identical, the differences were animation. That was also tried with the driver's `EnableGR535` switch (under `nvlddmkm`'s `FTS` keys) set to 0 for about two minutes and then put back to 1; the switch takes effect only after the driver restarts, which was not done. The profile settings were put back from a backup. NVIDIA's support article 5280 says Image Scaling's sharpening applies at native resolution too, so the NVIDIA app remains a zero-delay alternative for those who turn it on by hand.
- An overlay window that is not layered (`LF_SHARPEN_EXP=opaque`) did not make Windows compose less: dwm's share stayed at 12%, and the window was no longer click-through.
- A shader injector (ReShade and similar) can sharpen inside the game, but it hooks the game's graphics API. Anti-cheat games ban it or block it. It is left out on purpose. It is also the only way around the capture's cost: injected, the filter would run inside the game's own frame, with no capture and no second window.

## Limits

- Vibrance needs an NVIDIA GPU. The contrast curve works on any GPU whose driver supports gamma ramps. Sharpening works on any DirectX 11 GPU.
- HDR mode ignores gamma ramps and is refused by the sharpener; vibrance stays.
- Sharpening adds one refresh of delay and composes the game, which also ends variable refresh (G-Sync, FreeSync) for it while sharpening is on. Off for competitive shooters.
- Sharpening runs only while it is free, so it is held back on a game that keeps the graphics card busy, and on a game that runs faster than 1.5 times the screen's refresh rate until the NVIDIA cap applies at its next launch. Without NVIDIA graphics, such a game is sharpened only with a frame rate cap of its own. Colour and contrast always run, and cost nothing.
- An app that also writes gamma ramps (f.lux, some monitor tools) wins. Light Feather stops touching the ramp once it sees another value.
