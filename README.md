# BoostPro — Honest Windows Optimizer

**Created by Skeeter · Triple Threat Tactical Gaming Community**

BoostPro frees RAM and CPU by stopping background services, closing listed
background apps, and applying documented Windows tweaks. Version 1.1.0 was
rebuilt around one rule: **every change records the prior state first, and
Restore puts back exactly that state** — services that were off stay off,
registry values that didn't exist are removed again, your old power plan
comes back.

No guaranteed FPS numbers. Anyone promising those is guessing about your PC.
BoostPro instead shows you before/after measurements so you can judge for
yourself.

## Profiles

- **Safe (default)** — low side effects, fully reversible: stop a short list
  of genuinely idle services, clear temp files older than a day, disable
  background apps, reduce telemetry/advertising ID.
- **Gaming** — adds Game DVR capture off, visual effects reduced, GPU
  hardware scheduling, High Performance power plan, startup items disabled,
  MMCSS Games profile, foreground-game priority, and a held 0.5 ms timer
  resolution while BoostPro stays open.
- **Aggressive** — everything above plus things with real trade-offs, each
  labeled: closing listed background apps (asks first, shows the exact list),
  Nagle/network tweaks, core parking off, Ultimate Performance, standby
  purge, memory-compression off. Read the labels. Some of these can make a
  given PC slower — that's why they're not defaults.

Every tweak in the app carries a risk label and an expected-effect tooltip.

## What each tweak actually does

| Tweak | Real effect | Trade-off |
|---|---|---|
| Stop services | Frees whatever RAM/CPU they used | Tiered lists; Aggressive pauses printing/Office & Windows Update transfers. Windows Hello and RemoteRegistry are never touched |
| Clear temp files (>1 day) | Frees disk space | No in-game effect |
| Disable startup items | Faster sign-in, less background load | Those apps won't auto-start until Restore |
| Background apps off | Small RAM/CPU saving | UWP apps won't run when closed |
| Visual effects reduced | Less DWM/GPU animation work | Windows looks plainer |
| Game DVR off | Stops background recording overhead | No Xbox clip capture |
| Fullscreen optimizations off | Can cut input latency | Can hurt some games; test per game |
| GPU hardware scheduling | May cut latency on supported GPUs | Restart required; old drivers may glitch |
| High/Ultimate Performance | CPU boosts sooner, stays higher | More heat and power |
| Core parking off | Fewer core wake-up stutters | Higher idle power/heat |
| Timer resolution hold | 0.5 ms while BoostPro is open | Reverts when BoostPro closes; benefit varies |
| Foreground game priority | More CPU share under contention | Only the focused game; Above Normal, not High |
| Nagle off (per interface) | May cut small-packet latency | More network/CPU overhead; test it |
| Close/trim listed apps | Immediately frees their RAM/CPU | Unsaved work lost when closing; trim can cause reload stutter |
| Standby purge | Empties cached pages | Usually unnecessary; later launches reload from disk |
| Memory compression off | Saves compression CPU | More paging; often a net loss under 16 GB RAM |

Removed in 1.1.0 because they were placebos: "force garbage collection"
(only cleaned BoostPro itself), "high priority for games" raising BoostPro's
own priority, "idle tasks cleanup," Prefetch disabling (slows app launches),
and global TCP registry values Windows ignores.

## Measure it yourself

1. Click **MEASURE NOW** and note RAM available, process count, running
   services, and startup items.
2. Click **PREVIEW (DRY RUN)** to see exactly what would change.
3. **OPTIMIZE**, then compare the BEFORE/AFTER lines in the log.
4. For games: benchmark the same scene/settings before and after (in-game
   benchmark or CapFrameX), same server/map, a few runs each. One run proves
   nothing.
5. **RESTORE FROM SNAPSHOT** undoes recorded changes exactly. Temp files
   already deleted and apps already closed cannot be un-deleted/un-closed —
   the app says so instead of pretending otherwise.

Snapshot and logs live in `%ProgramData%\BoostPro\`.

BoostPro checks GitHub for a newer release at startup. When a newer release
provides a setup installer with a SHA-256 digest, BoostPro automatically
downloads it to `%LocalAppData%\BoostPro\Updates` and verifies the file before
keeping it. The installer is not run automatically: close BoostPro and run the
downloaded `BoostPro_Setup_<version>.exe` to finish updating.

## Requirements

- Windows 10/11, 64-bit, Administrator (the manifest requires it)
- Build: .NET 8 SDK on Windows — `dotnet build -c Release`
- Tests (pure logic): `dotnet run --project tests`

## License

Apache-2.0. See LICENSE.
