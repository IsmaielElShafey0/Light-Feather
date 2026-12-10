# FrameBench

Light Feather's development benchmark. It is not part of the product, and `LightFeather.csproj` leaves this folder out.

It runs a fake game, starts background processes that behave like real background apps, and compares scenarios. FrameBench only ever touches processes it started itself. They all sit in a job that Windows ends when FrameBench exits, even after a crash, so nothing is left behind.

## The fake game

Each frame runs a serial simulation step, then a parallel job phase across worker threads, then a serial submit step. As in a real engine, the slowest job decides when the frame ends. There is no vsync and no sleep, so time lost to background work shows up as longer frames. The work is random reads and writes over a 1 MiB buffer per thread, so the background competes for caches too.

## The noise

| Kind | Behaves like |
| --- | --- |
| `burst` | Browser tabs and Electron apps: timer-driven bursts of work |
| `cpu` | Updaters, indexers, sync clients: sustained work with short pauses |
| `wake` | Chatty tray agents: a wakeup every millisecond that does almost nothing |

Presets: `light` (3 processes), `typical` (5), `heavy` (9).

## Other modes

These check one thing each, outside scenario runs. `FrameBench` with no arguments lists their switches.

| Mode | Stands for |
| --- | --- |
| `noise --kind gpu` | A GPU-heavy app beside the game, such as a stream encoder or a WebGL page |
| `helper` | An app the game needs, such as voice chat, that must wake on time |
| `online`, `ddnet` | An online game's traffic, and a real DDNet server's ping |
| `upload` | A background upload, such as a backup or a sync client |
| `gpugame` | A game limited by the graphics card: a borderless window with a heavy shader and no V-Sync, to check that the crisp picture's sharpening never takes its frames |

## Run

```
dotnet build bench -c Release
bench\bin\Release\FrameBench.exe run --reps 5 --scenarios "clean,noise,noise+effmode,noise+cpuset1"
```

A scenario is a `+`-joined list of tokens. `clean` or `noise` decides whether the noise runs. The other tokens are treatments: `game-high`, `game-above`, `game-hiqos`, `idle`, `below`, `eco`, `effmode` (Idle priority plus EcoQoS, as Task Manager's Efficiency mode does), `mempri`, `iopri`, `trim`, `cpuset1`, `cpuset2`, `affinity1`, `affinity2`, `jobcap`, `suspend`, `kill`, `lf`, which asks `LightFeather.exe --bench-boost` (pass `--lf <path>`) to treat the game and the noise, and `lf-limit`, the same with closing apps turned off, so the noise is held back instead of closed.

Scenarios run in rotation, so heat and drift spread evenly, and the report shows medians. The `recovered` column is how much of the 1% low FPS lost to noise a scenario wins back: 0% is no better than doing nothing, 100% is as good as no noise at all.
