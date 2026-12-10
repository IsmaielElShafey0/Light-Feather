# FrameBench findings

Machine: i7-11800H (8 cores, 16 threads, one L3), RTX 3060 Laptop, Windows 11 26300, on AC. The machine was not idle during the labs (research agents and the Claude app were running), so the clean runs carry real background load too. Scenarios rotate per rep, so that load spreads evenly.

"Recovered" = how much of the 1% low (or p99 frame time) lost to the noise a treatment wins back, paired per rep. 100% = as good as no noise. Above 100% = better than the clean run, which happens when the treatment also helps the game against the machine's own background.

## Lab 2: typical noise, game uses half the CPU (7 workers + main)

5 reps x 10 s. `lab2-typical.txt`.

| Scenario | 1% low | Recovered 1% / p99 | Helper p99 lateness |
| --- | --- | --- | --- |
| clean | 159.3 | | 0.58 ms |
| noise | 115.8 | | 2.42 ms |
| game High | 143.1 | 45% / 52% | 3.75 ms |
| game AboveNormal | 145.6 | 78% / 68% | 3.21 ms |
| Efficiency mode + game High | 139.1 | 70% / 68% | 2.99 ms |
| 1 core + Efficiency mode | 148.3 | 59% / 73% | 0.78 ms |
| 1 core + Efficiency mode + game AboveNormal | 151.1 | 83% / 93% | 0.88 ms |
| close the noise | 160.1 | 102% / 88% | 0.61 ms |

## Lab 3: typical noise, game saturates every logical CPU (15 workers + main)

5 reps x 10 s. `lab3-saturated.txt`.

| Scenario | 1% low | Recovered 1% / p99 | Helper p99 lateness |
| --- | --- | --- | --- |
| clean | 86.2 | | 3.66 ms |
| noise | 78.3 | | 4.40 ms |
| game AboveNormal | 107.9 | 94% / 102% | 5.52 ms |
| game High | 100.2 | 113% / 106% | 6.39 ms (max 11.9) |
| 1 core + Efficiency mode | 76.8 | 35% / 38% | 4.18 ms |
| 1 core + Efficiency mode + game AboveNormal | 115.5 | 159% / 127% | 5.06 ms |
| 2 cores + Efficiency mode + game AboveNormal | 105.5 | 118% / 109% | 5.39 ms |
| close the noise | 96.2 | 95% / 97% | 3.43 ms |

## Lab 4: Light Feather's own code, game uses half the CPU (7 workers + main)

5 reps x 10 s. `lab4-lf-typical.txt`. `lf` runs `LightFeather.exe --bench-boost` (the real planner, closer and treatments) on FrameBench's processes; `lf-limit` is the same with closing turned off, so the noise is held back instead. A few builds ran during this lab; scenarios rotate per rep, so they spread out.

| Scenario | 1% low | Recovered 1% / p99 | Helper p99 lateness |
| --- | --- | --- | --- |
| clean | 158.3 | | 0.60 ms |
| noise | 95.0 | | 2.60 ms |
| game AboveNormal | 144.6 | 77% / 77% | 2.34 ms |
| 1 core + Efficiency mode + game AboveNormal (lab 2's best) | 151.2 | 91% / 95% | 0.61 ms |
| Light Feather, closing | 162.3 | 105% / 102% | 0.61 ms |
| Light Feather, holding back only | 162.0 | 102% / 100% | 0.61 ms |

The product matches or beats the best hand-made combination. Holding back beats lab 2's combo because Light Feather also lowers memory and IO priority and opts the game out of power throttling. The needed helper keeps clean-machine timing in both modes.

## Lab 5: Light Feather's own code, game saturates every logical CPU (15 workers + main)

5 reps x 10 s. `lab5-lf-saturated.txt`. Same scenarios as lab 4.

| Scenario | 1% low | Recovered 1% / p99 | Helper p99 lateness |
| --- | --- | --- | --- |
| clean | 122.6 | | 3.13 ms |
| noise | 81.8 | | 3.99 ms |
| game AboveNormal | 119.6 | 60% / 77% | 4.40 ms |
| 1 core + Efficiency mode + game AboveNormal (lab 2's best) | 119.2 | 92% / 83% | 4.78 ms |
| Light Feather, closing | 135.6 | 130% / 110% | 3.95 ms |
| Light Feather, holding back only | 115.8 | 83% / 88% | 4.68 ms |

When the game wants every CPU, closing wins clearly: a held-back process still gets turns on its core, however low its priority. Holding back alone recovers most of the loss, about as much as the hand-made combination. The clean 1% low ranged from 76 to 151 across reps (lab 3's clean was 86), so compare treatments within a lab, not across labs.

## Real game: ULTRAKILL (2026-12-09)

ULTRAKILL (Unity, DXGI) at its main menu with vSync off and no frame cap, so the CPU sets the frame rate: about 1,200 fps alone, 2.6 threads busy, GPU 3D load 46%. Frames come from Light Feather's own frame meter (`--frame-test`: ETW present events, 20-second windows, run elevated by a helper). The background load is FrameBench's typical preset (3 burst, 1 cpu and 1 wake process), started as the signed-in user, as real background apps run. The boost is `--bench-boost --limit-only`: the real planner and treatments, so the noise is held back (Idle priority, efficiency mode, confined to the last core: these are console programs, which a boost never closes) and the game is raised (AboveNormal, out of power throttling). `--bench-undo` takes it off with the same undo a boost's end runs. After a warm-up (30 s in round four, 60 s in round five), windows without and with the boost alternate. Round five also sampled the CPU's clock, power limit and package power once a second during each window.

| Pair | Noise, no boost: avg / 1% low / 0.1% low | Noise, boosted | Change: avg / 1% low / 0.1% low |
| --- | --- | --- | --- |
| 1 | 1029 / 465 / 327 | 1071 / 539 / 366 | +4% / +16% / +12% |
| 2 | 591 / 260 / 212 | 1040 / 440 / 292 | +76% / +69% / +38% |
| 3 | 884 / 360 / 270 | 1042 / 409 / 295 | +18% / +14% / +9% |
| 4 (round five) | 1063 / 550 / 395 | 1175 / 681 / 522 | +11% / +24% / +32% |
| Mean | 892 / 409 / 301 | 1082 / 517 / 369 | +21% / +26% / +23% |

Game alone, no noise: 1181 / 708 / 508, 1237 / 870 / 673 and 1233 / 853 / 698. Crisp picture on (vibrance 70%, contrast +12%), game alone: 1232 / 867 / 619 against 1226 / 830 / 527 just before, so the picture costs nothing.

- Every pair improved on all three numbers.
- In pair 4 the CPU ran at 4.21 GHz in both windows, with its power limit at 100% (nothing held it back), at 65.7 W without the boost and 56.6 W with it. So the frames come from CPU time, not from power: the held-back noise runs only on its own core, below the game, and draws 9 W less.
- Boosted windows ranged from 1040 to 1175 fps. Without the boost the same noise ranged from 591 to 1063 between otherwise identical windows, because the burst processes' busy phases fall differently in each window. That spread is why the windows alternate, and why one pair proves little.
- Against the mean of the alone runs (1217 / 810), holding back recovered 58% of the average frame rate the noise cost, and 27% of the 1% low. It cannot recover all of it: the noise still runs on its core. Closing, which a boost does for ordinary apps, removes the load.
- The first attempt at this (round three) measured nothing. Its noise was started from an elevated script, so it ran as administrator, and Light Feather never touches a process that runs as administrator (`SafetyNet.HandsOff`). That boost changed only the game's priority, and its window measured 750 fps against 1100 before, within the noise's own spread. Since then the test starts its load as the user and alternates.

### G-Mode (rounds four and five)

The same noise without the boost, G-Mode switched by `--laptop-test cycle`. Round five's windows start 40 s after each switch:

| Window | fps avg / 1% low / 0.1% low | CPU clock | Power limit | Package power |
| --- | --- | --- | --- | --- |
| G-Mode off | 1001 / 509 / 363 | 4.21 GHz | 100% | 66.8 W |
| G-Mode on | 923 / 465 / 345 | 4.21 GHz | 100% | 66.9 W |
| G-Mode off | 1063 / 550 / 395 | 4.21 GHz | 100% | 65.7 W |

Round four's windows, 25 s after each switch: off 927 / 469 / 365, on 1001 / 506 / 373, off 1006 / 428 / 281. Round five's first off and on windows got no frames from the game: it had lost focus after the UAC prompt, and only the Claude app presented. They are left out.

On this laptop and this load, the default mode (0xA1) never limited the CPU, so G-Mode changed neither its clock nor its power, and the frame rate moved within the noise. G-Mode can only help where the laptop hits a power or heat limit: long GPU-heavy sessions, a warm room, a dusty cooler. That was not measured here. It costs fan noise.

### Closing the load (round six)

Holding back cannot recover everything, because the noise still runs on its core. Round six ran the load as five windowless background apps (a renamed FrameBench, `NoiseApp.exe`, started the way a user's app starts, not from a terminal), so a boost closes them as it closes ordinary apps. The boost is `--bench-boost` scoped to those five, with the real closer. ULTRAKILL uncapped, 20-second windows: noise, then boosted (the boost closed all five), then the game alone after `--bench-undo`, twice. Just before, the same game with nothing else running gave 1230 / 842 / 578 and 1232 / 836 / 618.

| Run | Noise: avg / 1% low / 0.1% low | Boosted, the five closed | Alone afterwards |
| --- | --- | --- | --- |
| 1 | 1177 / 621 / 309 | 1217 / 791 / 479 | 1209 / 731 / 448 |
| 2 | 901 / 424 / 282 | 1224 / 786 / 505 | 1173 / 612 / 380 (2 stutters) |

- Boosted, the game ran at 99% of its clean average (1217 and 1224 against 1230 and 1232) and as fast as or faster than alone afterwards. With the load closed, the game had the PC to itself; what is left is the run-to-run spread.
- The 1% low came back to 94% of clean (791 and 786 against 842 and 836).
- The game's own settings were put back from the backup afterwards and compared file by file: identical.

### A GPU-heavy app beside the game (round eight)

FrameBench's GPU noise (`noise --kind gpu --draws 6 --iterations 48`): every 16.7 ms, six full-screen passes of a heavy shader into an off-screen 1920×1080 texture, about 4.6 ms of GPU work each period, like a stream encoder or a WebGL page. ULTRAKILL uncapped, owner's settings, 20-second windows; the noise at normal GPU priority, then started at idle GPU priority, twice. The game alone just after: 1230 / 829 / 609.

| Window | fps avg / 1% low / 0.1% low | Noise's GPU share |
| --- | --- | --- |
| Noise, normal GPU priority | 947 / 218 / 196 | 25.4% |
| Noise at idle GPU priority | 939 / 216 / 199 | 24.9% |
| Noise, normal GPU priority | 944 / 216 / 200 | 25.4% |
| Noise at idle GPU priority | 942 / 217 / 198 | 25.4% |

- The noise cost the game 23% of its average and 74% of its 1% low: a game frame that comes while the noise's pass runs waits for it on the GPU.
- Windows' GPU scheduling class for the noise's process (`D3DKMTSetProcessSchedulingPriorityClass`, idle; the call returned success) changed nothing. Neither did the class set while the noise ran, nor a device's GPU thread priority of −7, in shorter checks without the frame meter. Hardware-accelerated GPU scheduling is off on this machine (`HwSchMode` 1).
- So a boost sets no GPU priorities. Closing a GPU-heavy app is what gives the GPU back, and a boost closes the apps the game does not need. A GPU-heavy app that is kept, such as a stream encoder, still costs frames.

## What the product does because of this

1. Close background apps the game does not need. It is the best single treatment when the game leaves CPU free (lab 2), Light Feather's closing was best in labs 4 and 5, and it also frees memory. Holding back is the fallback for apps that cannot be closed safely.
2. Game at AboveNormal, never High. AboveNormal matched or beat High on frames in both labs and starved a normal-priority helper less (High: max lateness 11.9 ms in lab 3).
3. Processes that stay open but are not needed: Efficiency mode (Idle priority + EcoQoS) confined to the last physical core. Without the game at AboveNormal this did little for a saturating game (35%); together it was the best result in both labs. One core beat two on this 8-core CPU.
4. Idle priority alone, or confinement alone, made things worse in lab 1. The levers only work together.
5. Needed apps lose some timeliness when the game saturates the CPU at AboveNormal (helper p99 3.7 to 5.1 ms). Real voice chat and audio run on MMCSS threads above AboveNormal, so the helper is the worst case. Needed apps are never limited.

## Open

- Hybrid Intel and dual-CCD AMD cannot be tested here. The product does not confine on them (Windows places background work there itself).
- The fake game has no window or GPU work. A real game, measured from its presents, is above (ULTRAKILL), with a GPU-heavy app beside it in round eight. A game limited by the GPU itself, FrameBench `gpugame`, was measured only for the crisp picture's sharpening (`research/crisp.md`, rounds nine to fourteen): the guard holds sharpening back on it, and it keeps every frame. What a boost itself gains for such a game is not measured.
- G-Mode only when it helps: switch it on when the CPU's clock drops under load, and leave the fans alone otherwise. Not built. The `% Performance Limit` counter stayed at 100 in every window here, so the check would have to watch the clock itself.
