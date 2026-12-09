# YALCY 1.3.0-preview.1 — local source update

Baseline: supplied `YALCY-master.zip`, project version 1.2.0. This is a cumulative development preview, not an official release. The original configuration schema and existing integrations are retained. No changes were pushed to GitHub; the included CI workflow is inert until the owner chooses to add it to a repository.

## Implemented

- Lighting primitives retain their own cancellation token and original cue generation. Cue changes invalidate old work. Delayed flashes retain the original color/parameter, cancel on teardown and ignore superseded off edges. Repeated timed patterns use monotonic deadlines and bounded delays instead of accumulating scheduling drift.
- The central command dispatcher serializes safety blackout and normal publications, so an already-admitted synchronous publication finishes before the blackout report. Generation and cancellation checks reject obsolete pattern work. Physical hardware may still have in-flight traffic; this is not a hardware emergency stop.
- Stage Kit USB/XInput commands run on a separate worker. Pending reports are capped at 128; overflow repairs the current bank state rather than accumulating old cues. DisableAll discards pending work; shutdown waits for the Stage Kit worker before closing USB monitoring. HID handles are reused with bounded write timeout and reopened after failure.
- Home Assistant coalesces desired state through one worker, checks strobe state before colors, caches only successful requests, retries uncertain state and cancels pending HTTP work on blackout. Normal startup does not intentionally send an off request until a state arrives. A final best-effort off request is sent on disable. The worker uses a two-second per-request timeout; service acceptance is not physical lamp confirmation.
- UDP input automatically retries bind/receive failures with exponential backoff (250 ms–8 s); lifecycle transitions are serialized. Versions 3–5 are supported, with exact packet-length checks, 64-player defensive limit, finite BPM normalization, and rate-limited invalid-packet warnings. Telemetry-description functions no longer emit events on object construction; consumers are isolated from each other's exceptions. Spotlight is not overwritten by singalong descriptions.
- Fog output is emitted only through effective-state logic, not raw description formatting; zero duration is honored, old timers are canceled and timer completions check identity. Dynamic player diagnostics no longer retain removed players in the reorder list.
- Main and WLED settings use same-directory temporary writes, flush, atomic replacement and previous-valid JSON backup. Load tries the backup before defaults. Settings files and backups still contain existing credentials; do not share them.
- Shutdown suppresses outputs before waiting on initialization. Status footer state is thread-safe and retained even with no UI subscriber. DMX short channel arrays and invalid strobe BPM are guarded; RB3E explicitly enables socket broadcast.
- YARG UDP tab has a once-per-second performance summary, validated-packet recording and credential-free JSON metrics export. Metrics distinguish software processing/dispatch time from physical device response. Capture uses a bounded writer and reports dropped records. It contains raw game telemetry; share it only if desired.
- CLI supports local UDP capture playback. A hardware-free, sequential ten-case regression executable and build/verification workflow are included.

## Build and test locally

Requires the .NET 9 SDK and NuGet access. From the extracted project directory:

```sh
dotnet restore YALCY.sln
dotnet build YALCY.sln -c Release
dotnet run --project YALCY.RegressionTests/YALCY.RegressionTests.csproj -c Release
dotnet run --project YALCY/YALCY.csproj -c Release
```

The test process exits nonzero if any case fails. The workflow runs on Windows, Linux and macOS when enabled on GitHub. No new external test framework package was added. Existing release workflows remain unchanged.

### Capture/replay

1. Start YALCY, open the YARG UDP tab, and select Record UDP.
2. Play a song. Stop recording to finalize the capture; the status text shows its path and packet counts.
3. Disconnect real strobes/fog machines and other physical outputs, or disable all integrations, before replay. Use the visualizer or an isolated test instance.
4. In a second terminal run:

```sh
dotnet run --project YALCY.CLI/YALCY.CLI.csproj -c Release -- --replay "path/to/file.yargcapture" 36107
```

Change the port if the receiving instance uses a different port. Replay is loopback-only; it sends actual YARG telemetry with recorded relative timing and can activate enabled hardware. Do not replay while live YARG is sending. Ctrl+C cancels playback. Capture data is versioned, contains no settings JSON or log entries, and is not compressed.

### Suggested physical verification

- Verify four independent color banks (RGBY) and original cue behavior with a Stage Kit and DMX fixture; compare a recording against the previous version.
- Unplug/replug a HID Stage Kit while playing; check recovery and blackout. For fog, use an indicator/test channel, not a real fog machine, during initial regression testing.
- Test manual blackout, stream timeout, resume, and shutdown while Home Assistant is offline and WLED/DMX are active. Check that an emergency off reaches all devices and that no stale output reactivates them.
- Verify Home Assistant with multiple assigned entities, failed HTTP requests, disable/re-enable and manual strobe behavior using virtual entities first.
- Run a multi-hour capture or replay, compare packet processing times, managed heap and Stage Kit queue metrics. No benchmark gains are claimed until measured on the target setup.
- Test the backup recovery using copies of the two settings files, never the only copy of a user's setup.

## Outstanding roadmap / deliberately deferred

- Fully independent output workers for **all** adapters and canonical cross-protocol snapshot/state replay. Existing WLED, OpenRGB, LIFX, Hue, DMX, RB3E and serial paths still need adapter-by-adapter timing, ownership and hardware review. Stage Kit and Home Assistant are the first migrated adapters. The existing event bus remains in place for compatibility.
- Single centralized cue scheduler with actual beat phase synchronization, per-device latency calibration, adjustable hardware refresh rates, allocation-free parser and UI/telemetry decoupling. The current monotonic pattern clock is a partial step, not the final scheduler.
- Per-integration percentile latency, dropped-frame and queue metrics, full diagnostic dashboard, buffered file logging, comprehensive mocked integration/soak tests, and hardware-independent safety validation. Current diagnostics provide aggregate timings and Stage Kit queue information.
- Lighting profiles, visual stage designer, DMX fixture import/library, multiple DMX universes, enhanced/custom cue engines, new MQTT/OSC/QLC+/custom UDP integrations, new smart hardware support, secure credential storage and optional new brightness/strobe/fog controls.
- .NET 10 LTS migration, native ARM64 distribution, dependency updates and release workflow consolidation. These are intentionally deferred rather than changing the SDK and distribution without a compile/test pass.

## Verification status

The editing environment had no .NET SDK and external SDK downloads were blocked. Source inspection, project/XAML XML validation, Git whitespace checks, and ZIP integrity checks were performed; no C# compilation, Avalonia compilation, regression execution, real hardware testing, or measured performance comparison was possible. Treat all code as an unverified preview. The first next step is the local build and regression run above. The new source is supplied alongside a Git-compatible patch for easy review and optional application to the matching baseline.
