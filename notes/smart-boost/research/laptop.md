# Laptop maker's performance mode for Smart Boost

Research key: `laptop`.

Scope: the laptop maker's own thermal mode, the biggest performance lever a gaming laptop has after the power plan. Code: `src/Smart/LaptopMode.cs`. Dev tool: `LightFeather.exe --laptop-test read|cycle` (admin).

## Bottom line

1. A gaming laptop's sustained clocks depend on its power limits and fan curve, and those live in the BIOS, not in Windows. Dell's G-Mode (the G key, F9 on a G15) switches to the BIOS's top thermal table: highest power limits and full fan speed. It can only help when the laptop hits a power or heat limit. On the dev laptop with ULTRAKILL and background load, the default mode never did, and G-Mode added no frames (below).
2. G-Mode can be switched from software through the same ACPI WMI interface Dell's Alienware Command Center uses (`root\WMI`, class `AWCCWmiMethodFunction`). Linux's `alienware-wmi` driver documents the calls, and Light Feather uses the same sequence.
3. Light Feather turns G-Mode on for the boost and puts the earlier mode back afterwards, unless the user changed it meanwhile. The earlier mode is journaled first, so a crash is undone at the next Exit.

## The interface

Each method takes one 32-bit argument made of four bytes: the operation, then up to three arguments. It answers one 32-bit value. 0xFFFFFFFF and 0xFFFFFFFE mean the BIOS refused the call.

| Method (WMI id) | Operation | What it does |
|---|---|---|
| `Thermal_Information` (0x14) | 0x0B | Current thermal profile, low byte |
| `Thermal_Control` (0x15) | 0x01, profile | Activates a profile |
| `GameShiftStatus` (0x25) | 0x02 | G-Mode switch: 1 on, 0 off |
| `GameShiftStatus` (0x25) | 0x01 | Toggles the G-Mode switch |

Profile numbers on USTT tables: 0xA0 balanced, 0xA1 balanced performance, 0xA2 cool, 0xA3 quiet, 0xA4 performance, 0xA5 low power. G-Mode is 0xAB, and the BIOS does not always list it, so models are matched by name (`SystemProductName` starts with "Dell G", as Linux's quirk table does).

Order, as in Linux's driver:
- On: toggle the switch if it is off, then activate 0xAB.
- Back: toggle the switch if it was off before, then activate the earlier profile, then read back and check.

## Measured on the dev machine

Dell G15 5511, BIOS 1.45.0, elevated test (`--laptop-test cycle --seconds 8`):

| Step | Profile | G-Mode switch |
|---|---|---|
| Before | 0xA1 (balanced performance) | off |
| After turning G-Mode on | 0xAB (G-Mode) | on |
| After putting it back | 0xA1 | off |

Each step was read back from the BIOS. Fan speed and clocks were not measured in this test.

Later, with ULTRAKILL uncapped at its menu next to FrameBench's typical noise, G-Mode was switched off, on, off, on and off, with each 20-second frame window starting 40 s after the switch. CPU counters were sampled during each window (details in `notes/smart-boost/bench/findings.md`):

| Window | fps avg / 1% low | CPU clock | Power limit | Package power |
|---|---|---|---|---|
| Off | 1001 / 509 | 4.21 GHz | 100% | 66.8 W |
| On | 923 / 465 | 4.21 GHz | 100% | 66.9 W |
| Off | 1063 / 550 | 4.21 GHz | 100% | 65.7 W |

The CPU held its all-core clock at about 66 W in the default mode (0xA1), so there was no limit for G-Mode to lift, and the frame rate moved within the noise. The mode switched and came back correctly in all three cycles. A GPU-bound game, a long session or a warm room may hit the limits. That is untested.

## Limits

- Dell G-series only. Alienware models use other profile numbers and need their own table. Other makers have their own interfaces: Lenovo Legion (the Fn+Q mode, WMI `LENOVO_GAMEZONE_DATA`), ASUS (Armoury Crate, the ATK ACPI throttle policy), HP Omen, MSI. None of these is done yet.
- Needs administrator rights, as the boost does.
- Fan noise: G-Mode is loud. The option can be turned off, and the boost leaves the mode alone then.
- No measured gain yet (above). It stays on by default because it is the laptop's own top performance mode, and it did not lower the clock in any window. Switching it on only when the clock drops under load would save the noise, but that is not built.
