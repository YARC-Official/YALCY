# YALCY 1.3.0-preview.3 — local scheduling and recovery update

Baseline: cumulative preview.2 ZIP. No GitHub writes, PRs or releases. Existing settings and Classic color banks are retained. This is an uncompiled development preview.

## Changes

- Hue: serialized connection changes and a cancellable retry supervisor, with 2, 4, 8, 16 and 30 second retry intervals. Failed streaming sessions are torn down before retrying; old stream completions cannot mark a new client offline. Credentials are preserved if the bridge denies access. Color-only replay on connection remains scoped to the adapter. Hue strobe test and idle brightness now obey blackout; transport close makes a best-effort black-frame transmission before releasing the group. Hue may restore its own prior scene after the entertainment session ends.
- OpenRGB: failed SDK writes, initial connection failures and device-list notifications trigger serialized reconnect. No SDK queries are made from the SDK event callback. Device and zone roles, blend modes and custom LED maps are kept in memory across reconnect to the same endpoint, matched by device name, available serial/location and layout; ambiguous matches are not restored. These mappings are not yet persisted across application restart. A stale device object cannot directly send to a new controller with a reused SDK index. SDK writes are serialized. An update that arrives while a color frame is being sent triggers another flush rather than losing the final state. Identification effects and color writes obey the blackout gate; an immediate black-frame attempt is made for assigned devices during safety blackout, and a final black frame is attempted on disable. OpenRGB does not yet proactively detect idle TCP disconnects without an SDK error or notification. No guarantee is made about behavior of the external SDK or firmware.
- Shared monotonic deadline scheduler: beat patterns, timed patterns and flash ends share a single timer and sorted pending queue. Canceled waits are removed immediately; elapsed/late timer metrics appear in the YARG performance panel and JSON export. This centralizes timer wakeups, not beat-phase alignment to YARG, and continuation dispatch can still add jitter.
- YARG tab > Output refresh rates: saved controls for sACN/Art-Net (10–44 FPS, default 44), serial DMX (10–44, default 44), Hue (10–50, default 20), and OpenRGB LightPod coalescing (10–60, default 60). DMX/Hue require output restart; OpenRGB applies to the next scheduled flush. These are target rates, not measured output FPS. WLED and other integrations retain their native timing. Old settings load with defaults.
- Buffered log entries are written in batches of up to 64 rather than one file operation per entry during bursts. Rotation can overshoot its nominal threshold by one batch.
- Three additional regression cases cover shared scheduler cancellation/completion, retry backoff and stopping, and frame-rate bounds (17 total).

## Local build and validation

Requires .NET 9 SDK and NuGet restore. Run from the extracted project root:

```sh
dotnet build YALCY.sln -c Release
dotnet run --project YALCY.RegressionTests -c Release
```

Source inspection, XML/XAML parsing, workflow YAML parsing, Git diff whitespace check, patch applicability and ZIP integrity checks were performed. No .NET SDK is present in the editing environment, so compilation, test execution, Avalonia binding validation, SDK integration and physical output response are **not verified**. No measured speedup is claimed. Use virtual outputs first and physically disconnect strobes/fog equipment during early testing.

Suggested manual checks: stop/restart Hue bridge and OpenRGB server while replaying a recording; confirm that retries stop when disabled and that mappings restore only for the same unique device. Change FPS values, save, restart the corresponding output and inspect logs/metrics. Check blackout during Hue idle/strobe test and OpenRGB identification. Compare original four color bank behavior. Run a longer replay and check scheduler lateness, CPU, heap and queues.

Outstanding: actual beat-phase synchronization, full protocol-level frame metrics/latency compensation, idle OpenRGB connection probing, comprehensive hardware transport recovery and timeout enforcement, profiles and persistent fixture mappings, fixture library/stage designer, enhanced cue modes and additional protocols. Do not treat software blackout as a hardware emergency stop. Previous cumulative notes follow.

---

# YALCY 1.3.0-preview.2 — local performance update

Baseline: the cumulative 1.3.0-preview.1 source ZIP. No remote repository was modified. All preview.1 changes remain included; the previous notes are preserved below for reference.

## Preview.2 changes

- Shared bounded output command mailbox (128 pending reports) for Stage Kit, sACN, Art-Net, serial DMX, Hue, LIFX, OpenRGB, WLED and RB3E. Normal ordered cue edges are retained; identical adjacent queued color commands may be coalesced. If an adapter falls behind, the worker clears outdated reports and repairs the current color banks with a local off first, not a replay of stale strobe or fog. A blackout clears pending commands; in-flight operations may finish before the off report reaches the device. The worker does not make a guarantee about physical response or safety.
- The common dispatcher tracks latest four color bank masks. Newly enabled outputs receive current color state without restarting the cue engine or broadcasting a replay to other integrations. New Stage Kits and newly reachable LIFX zone devices trigger targeted adapter-level color replay. This replay can affect existing devices on that same adapter. Existing Room Lights, WLED Serial, Glow Worm and Home Assistant frame/state workers retain their native loops and use the common state at subscription.
- WLED drum accents no longer render/send directly on the UDP input thread; the existing 16 ms decay timer renders and decays pulses. Corrected beat/bonus offsets for v3/v4 packets, direct test blackout checks, zero frames while suppressed, and an explicit final frame on disable. This may shift rhythm accents by approximately one decay tick plus scheduler latency; compare with hardware.
- DMX frame timers skip overlapping callbacks. Serial DMX ignores unassigned/out-of-range channel mappings, avoids duplicate cue subscriptions, clears its buffer during blackout, and sends the full start-code-plus-512-channel Windows FTDI frame. Shutdown sends best-effort off before disposal. Existing protocol-specific frame rates remain unchanged rather than imposing a generic rate on every adapter.
- UDP diagnostic property notifications are posted to the UI thread and coalesced per member; synchronous lighting/beat events still receive all actual changes. This is not an entirely separate telemetry model.
- YARG tab and JSON export now include shared-worker queue depth/peak, dropped/coalesced reports, handler exceptions, mean/max queue delay and mean handler execution time. These are software timings, not physical device latency. Exceptions caught inside adapters and work done by other frame/effect timers are not measured by these worker counters.
- Four additional regression cases: slow output isolation and blackout queue flushing, scoped color replay, overflow repair, and worker exception/restart handling (14 cases total).

## Verification and remaining work

Requires the .NET 9 SDK. Run `dotnet build YALCY.sln -c Release` and `dotnet run --project YALCY.RegressionTests -c Release`. The editing environment has no .NET SDK; compilation and regression execution were not possible here. Source diff, project/XAML parsing and ZIP integrity checks were performed. Verify with simulated outputs before connecting fog/strobe equipment. No benchmark results are claimed.

The shared cue workers do not replace every adapter's internal effects, packet consumers or native transport timers. Full automatic Hue/OpenRGB reconnect, reliable hardware-level acknowledgements and shutdown deadlines, rate-limit configuration across all adapters, physical latency calibration, centralized beat scheduler, percentile/transport metrics for all native workers, and the larger configuration/feature roadmap remain outstanding. Existing protocol-specific retry behavior is retained. In particular, worker isolation cannot guarantee that a hung driver or an in-flight network request finishes within a particular deadline.

---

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
