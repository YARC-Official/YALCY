using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using YALCY.Diagnostics;
using YALCY.Integrations;
using YALCY.Integrations.StageKit;
using YALCY.Lighting;
using YALCY.Safety;
using YALCY.Udp;

// No hardware, user configuration, network servers or test-framework packages required.
// Run sequentially because the legacy lighting event bus is process-wide.
var tests = new (string Name, Func<Task> Run)[]
{
    ("UDP protocol versions, sizes and limits", TestPackets),
    ("Zero-duration fog and description purity", TestFog),
    ("Flash uses its original color and cancels on cue end", TestFlash),
    ("Obsolete cue generations cannot publish", TestGeneration),
    ("Blackout serialized against active dispatch", TestBlackout),
    ("Slow Stage Kit does not block other subscribers", TestStageKit),
    ("Settings backup survives interrupted/corrupt primary", TestSettings),
    ("UDP capture round-trip over isolated loopback", TestCapture),
    ("Watchdog timeout and recovery", TestWatchdog),
    ("Invalid BPM is safe for strobe timing", TestStrobe),
    ("Independent workers isolate a slow output and flush blackout", TestIndependentWorkers),
    ("New output receives only the current four color banks", TestOutputReplay),
    ("Bounded queue repairs latest colors under overload", TestOutputOverflow),
    ("Worker reports exceptions and survives restart", TestOutputRestart),
    ("Shared scheduler completes deadlines and removes canceled work", TestPatternScheduler),
    ("Reconnect supervisor backs off and stops after cancellation", TestConnectionRecovery),
    ("Refresh rates clamp and derive valid frame periods", TestRefreshRates)
};
var failed = 0;
foreach (var test in tests)
{
    try { await test.Run().WaitAsync(TimeSpan.FromSeconds(12)); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {test.Name}: {ex}"); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}
static byte[] Packet(byte version, ushort players = 0)
{
    var fixedSize = version >= 5 ? 51 : version == 4 ? 49 : 47;
    var packet = new byte[fixedSize + (version >= 4 ? players * 2 : 0)];
    BinaryPrimitives.WriteUInt32LittleEndian(packet, 0x59415247);
    packet[4] = version;
    BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(9), 120f);
    if (version >= 4) BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(fixedSize - 2), players);
    return packet;
}
static Task TestPackets()
{
    foreach (var version in new byte[] { 3, 4, 5 })
    {
        var bytes = Packet(version, 4);
        Check(UdpIntake.TryValidatePacket(bytes, out _), $"Version {version} rejected");
        Check(!UdpIntake.TryValidatePacket(bytes[..^1], out _), "Truncated packet accepted");
        Check(!UdpIntake.TryValidatePacket(bytes.Concat(new byte[] { 0 }).ToArray(), out _), "Oversized packet accepted");
    }
    Check(!UdpIntake.TryValidatePacket(Packet(6), out _), "Unknown version accepted");
    Check(!UdpIntake.TryValidatePacket(Packet(2), out _), "Unknown legacy version accepted");
    Check(!UdpIntake.TryValidatePacket(Packet(5, 65), out _), "Oversized player count accepted");
    Check(!UdpIntake.TryValidatePacket(new byte[51], out _), "Bad magic accepted");
    return Task.CompletedTask;
}
static Task TestFog()
{
    var received = new List<bool>();
    void OnFog(bool value) => received.Add(value);
    UdpIntake.OnFogState += OnFog;
    var old = UdpIntake.FogDurationPercent;
    try
    {
        UdpIntake.FogDurationPercent = 0;
        _ = UdpIntake.GetFogStateByteDescription(true);
        var intake = new UdpIntake();
        var packet = Packet(5);
        packet[36] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(37), 500);
        Check(intake.TryDeserializePacket(packet), "Valid fog packet failed");
        Check(!received.Contains(true), "Fog fired despite 0% duration");
    }
    finally { UdpIntake.FogDurationPercent = old; UdpIntake.OnFogState -= OnFog; }
    return Task.CompletedTask;
}
static async Task TestFlash()
{
    LightingOutput.ExitSafetyBlackout();
    var reports = new ConcurrentQueue<(LightingCommand, byte)>();
    void Receive(LightingCommand c, byte b) => reports.Enqueue((c,b));
    LightingOutput.CommandReceived += Receive;
    var pattern = new ListenPattern(new[] { (LightingCommand.BlueLeds, (byte)255), (LightingCommand.RedLeds, (byte)255) }, LightingPattern.ListenTypes.Next, flash: true);
    try
    {
        pattern.Enable();
        pattern.HandleKeyFrameEvent((byte)UdpIntake.KeyFrameByte.KeyframeNext);
        await WaitFor(() => reports.Contains((LightingCommand.BlueLeds, (byte)0)));
        Check(!reports.Contains((LightingCommand.RedLeds, (byte)0)), "Wrong bank turned off");
        pattern.HandleKeyFrameEvent((byte)UdpIntake.KeyFrameByte.KeyframeNext);
        pattern.KillSelf();
        await Task.Delay(350);
        Check(!reports.Contains((LightingCommand.RedLeds, (byte)0)), "Killed pattern emitted delayed command");
    }
    finally { pattern.KillSelf(); LightingOutput.CommandReceived -= Receive; }
}
static Task TestGeneration()
{
    var old = LightingOutput.CueGeneration;
    int count = 0;
    void Receive(LightingCommand c, byte b) => count++;
    LightingOutput.CommandReceived += Receive;
    try
    {
        LightingOutput.InvalidateCue();
        LightingOutput.PublishForCue(LightingCommand.BlueLeds, 255, old, CancellationToken.None);
        Check(count == 0, "Stale generation emitted");
        LightingOutput.PublishForCue(LightingCommand.BlueLeds, 255, LightingOutput.CueGeneration, CancellationToken.None);
        Check(count == 1, "Current generation blocked");
    }
    finally { LightingOutput.CommandReceived -= Receive; }
    return Task.CompletedTask;
}
static async Task TestBlackout()
{
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var reports = new ConcurrentQueue<LightingCommand>();
    void Receive(LightingCommand command, byte value)
    {
        reports.Enqueue(command);
        if (command == LightingCommand.BlueLeds) { entered.Set(); release.Wait(TimeSpan.FromSeconds(3)); }
    }
    LightingOutput.CommandReceived += Receive;
    try
    {
        var send = Task.Run(() => LightingOutput.Publish(LightingCommand.BlueLeds, 255));
        Check(entered.Wait(TimeSpan.FromSeconds(2)), "Subscriber did not start");
        var blackout = Task.Run(LightingOutput.EnterSafetyBlackout);
        release.Set();
        await Task.WhenAll(send, blackout);
        LightingOutput.Publish(LightingCommand.FogOn, 0);
        Check(reports.SequenceEqual(new[] { LightingCommand.BlueLeds, LightingCommand.DisableAll }), "Non-blackout command followed blackout");
    }
    finally { release.Set(); LightingOutput.CommandReceived -= Receive; LightingOutput.ExitSafetyBlackout(); }
}
static async Task TestStageKit()
{
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var delivered = new ConcurrentQueue<LightingCommand>();
    var kit = new StageKitTalker((command, value) =>
    {
        delivered.Enqueue(command);
        if (command == LightingCommand.BlueLeds) { entered.Set(); release.Wait(TimeSpan.FromSeconds(4)); }
    });
    int other = 0;
    void Receive(LightingCommand c, byte b) => Interlocked.Increment(ref other);
    kit.EnableStageKitTalker(true);
    LightingOutput.CommandReceived += Receive;
    try
    {
        LightingOutput.Publish(LightingCommand.BlueLeds, 1);
        Check(entered.Wait(TimeSpan.FromSeconds(2)), "Stage Kit worker did not start");
        Check(other == 1, "Slow Stage Kit blocked second subscriber");
        for (int i = 0; i < 300; i++) LightingOutput.Publish(LightingCommand.RedLeds, (byte)i);
        Check(kit.PendingCount <= 128, "Unbounded Stage Kit queue");
        LightingOutput.EnterSafetyBlackout();
        release.Set();
        await kit.StopAsync();
        Check(delivered.Last() == LightingCommand.DisableAll, "Stage Kit did not end blacked out");
        Check(!delivered.Contains(LightingCommand.RedLeds), "Stale queue was not flushed");
    }
    finally { release.Set(); await kit.StopAsync(); LightingOutput.CommandReceived -= Receive; LightingOutput.ExitSafetyBlackout(); }
}
static Task TestSettings()
{
    var dir = Directory.CreateTempSubdirectory("yalcy-settings-test-");
    try
    {
        var path = Path.Combine(dir.FullName, "settings.json");
        AtomicSettingsFile.Write(path, new TestConfig { Value = 10 });
        AtomicSettingsFile.Write(path, new TestConfig { Value = 20 });
        Check(AtomicSettingsFile.Read<TestConfig>(path).Value == 20, "Primary wrong");
        Check(AtomicSettingsFile.Read<TestConfig>(path + ".bak").Value == 10, "Backup wrong");
        File.WriteAllText(path, "{broken");
        AtomicSettingsFile.Write(path, new TestConfig { Value = 30 });
        Check(AtomicSettingsFile.Read<TestConfig>(path + ".bak").Value == 10, "Valid backup overwritten by corrupt primary");
        Check(AtomicSettingsFile.Read<TestConfig>(path).Value == 30, "Recovery write failed");
    }
    finally { dir.Delete(true); }
    return Task.CompletedTask;
}
static async Task TestCapture()
{
    var dir = Directory.CreateTempSubdirectory("yalcy-capture-test-");
    try
    {
        var path = UdpCapture.StartInDirectory(dir.FullName);
        var first = Packet(3); var second = Packet(5, 2);
        UdpCapture.Observe(first); UdpCapture.Observe(second);
        await UdpCapture.StopAsync();
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var replay = UdpCapture.ReplayAsync(path, port, timeout.Token);
        Check((await socket.ReceiveAsync(timeout.Token)).Buffer.SequenceEqual(first), "First packet differs");
        Check((await socket.ReceiveAsync(timeout.Token)).Buffer.SequenceEqual(second), "Second packet differs");
        Check(await replay == 2, "Wrong replay count");
    }
    finally { if (UdpCapture.IsRecording) await UdpCapture.StopAsync(); dir.Delete(true); }
}
static Task TestWatchdog()
{
    var clock = new TestClock(); var actions = new TestSafetyActions();
    var safety = new LightingSafetyController(clock, actions, TimeSpan.FromSeconds(2));
    safety.NotifyValidPacket();
    clock.Advance(TimeSpan.FromSeconds(3)); safety.CheckForTimeout();
    Check(safety.State == LightingSafetyState.TimedOut && actions.Entered == 1, "Timeout not detected");
    safety.NotifyValidPacket();
    Check(safety.State == LightingSafetyState.Receiving && actions.Exited == 1, "Recovery failed");
    safety.SetManualBlackout(true); safety.NotifyValidPacket();
    Check(safety.State == LightingSafetyState.ManualBlackout && safety.IsOutputSuppressed, "Packets cleared manual blackout");
    return Task.CompletedTask;
}
static Task TestStrobe()
{
    Check(ManualStrobeFlasher.CalculateIntervalMs(4, float.NaN) == 100, "NaN BPM");
    Check(ManualStrobeFlasher.CalculateIntervalMs(4, float.PositiveInfinity) == 100, "Infinite BPM");
    Check(ManualStrobeFlasher.CalculateIntervalMs(4, float.Epsilon) <= 60000, "Tiny BPM overflow");
    return Task.CompletedTask;
}
static async Task TestIndependentWorkers()
{
    LightingOutput.ExitSafetyBlackout();
    LightingOutput.Publish(LightingCommand.DisableAll, 0);
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var slowReports = new ConcurrentQueue<(LightingCommand, byte)>();
    var fastReports = new ConcurrentQueue<(LightingCommand, byte)>();
    var slow = new OutputCommandWorker("test-slow", (command, value) =>
    {
        slowReports.Enqueue((command, value));
        if (command == LightingCommand.BlueLeds) { entered.Set(); release.Wait(TimeSpan.FromSeconds(4)); }
    });
    var fast = new OutputCommandWorker("test-fast", (command, value) => fastReports.Enqueue((command, value)));
    slow.Start(false); fast.Start(false);
    try
    {
        LightingOutput.Publish(LightingCommand.BlueLeds, 1);
        Check(entered.Wait(TimeSpan.FromSeconds(2)), "Slow handler did not start");
        LightingOutput.Publish(LightingCommand.RedLeds, 2);
        await WaitFor(() => fastReports.Contains((LightingCommand.RedLeds, (byte)2)));
        LightingOutput.EnterSafetyBlackout();
        await WaitFor(() => fastReports.Contains((LightingCommand.DisableAll, (byte)0)));
        release.Set();
        await WaitFor(() => slowReports.Contains((LightingCommand.DisableAll, (byte)0)));
        Check(!slowReports.Any(r => r.Item1 == LightingCommand.RedLeds), "Queued color survived blackout");
    }
    finally { release.Set(); await slow.StopAsync(); await fast.StopAsync(); LightingOutput.ExitSafetyBlackout(); }
}
static async Task TestOutputReplay()
{
    LightingOutput.ExitSafetyBlackout();
    LightingOutput.Publish(LightingCommand.DisableAll, 0);
    LightingOutput.Publish(LightingCommand.RedLeds, 7);
    LightingOutput.Publish(LightingCommand.BlueLeds, 4);
    LightingOutput.Publish(LightingCommand.FogOn, 0);
    LightingOutput.Publish(LightingCommand.StrobeFast, 0);
    var received = new ConcurrentQueue<(LightingCommand, byte)>();
    var worker = new OutputCommandWorker("test-replay", (c, v) => received.Enqueue((c,v)));
    int broadcasts = 0;
    void Monitor(LightingCommand c, byte v) => broadcasts++;
    LightingOutput.CommandReceived += Monitor;
    try
    {
        worker.Start();
        await WaitFor(() => received.Count == 4);
        Check(received.Contains((LightingCommand.RedLeds, (byte)7)), "Red state lost");
        Check(received.Contains((LightingCommand.BlueLeds, (byte)4)), "Blue state lost");
        Check(received.Contains((LightingCommand.GreenLeds, (byte)0)), "Unused green bank not cleared");
        Check(received.All(r => OutputCommandWorker.IsColor(r.Item1)), "Unsafe effect replayed");
        Check(broadcasts == 0, "Replay altered other integrations");
    }
    finally { await worker.StopAsync(); LightingOutput.CommandReceived -= Monitor; LightingOutput.Publish(LightingCommand.DisableAll, 0); }
}
static async Task TestOutputOverflow()
{
    LightingOutput.ExitSafetyBlackout();
    LightingOutput.Publish(LightingCommand.DisableAll, 0);
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var received = new ConcurrentQueue<(LightingCommand, byte)>();
    var worker = new OutputCommandWorker("test-overflow", (c,v) =>
    {
        received.Enqueue((c,v));
        if (c == LightingCommand.BlueLeds && v == 99) { entered.Set(); release.Wait(TimeSpan.FromSeconds(4)); }
    });
    worker.Start(false);
    try
    {
        LightingOutput.Publish(LightingCommand.BlueLeds, 99);
        Check(entered.Wait(TimeSpan.FromSeconds(2)), "Worker never entered first report");
        for (int i = 0; i < 400; i++) LightingOutput.Publish(LightingCommand.RedLeds, (byte)(i % 255));
        LightingOutput.Publish(LightingCommand.RedLeds, 88);
        var queued = worker.Read();
        Check(queued.Pending <= OutputCommandWorker.Capacity && queued.PeakPending <= OutputCommandWorker.Capacity, "Queue exceeded capacity");
        Check(queued.Dropped > 0, "Overload did not coalesce old work");
        release.Set();
        await WaitFor(() => worker.Read().Pending == 0 && received.Last() == (LightingCommand.RedLeds, (byte)88));
        Check(received.Any(r => r.Item1 == LightingCommand.DisableAll), "Repair did not clear stale effects");
        Check(received.Last(r => r.Item1 == LightingCommand.BlueLeds).Item2 == 99, "Repair lost blue bank");
    }
    finally { release.Set(); await worker.StopAsync(); LightingOutput.Publish(LightingCommand.DisableAll, 0); }
}
static async Task TestOutputRestart()
{
    var received = new ConcurrentQueue<(LightingCommand, byte)>();
    var worker = new OutputCommandWorker("test-restart", (c,v) =>
    {
        if (c == LightingCommand.RedLeds) throw new IOException("Simulated transport failure");
        received.Enqueue((c,v));
    });
    worker.Start(false);
    try
    {
        LightingOutput.Publish(LightingCommand.RedLeds, 1);
        LightingOutput.Publish(LightingCommand.YellowLeds, 3);
        await WaitFor(() => worker.Read().HandlerErrors == 1 && received.Contains((LightingCommand.YellowLeds, (byte)3)));
        await worker.StopAsync(true);
        Check(received.Last().Item1 == LightingCommand.DisableAll, "Stop did not deliver final off");
        worker.Start(false);
        LightingOutput.Publish(LightingCommand.GreenLeds, 4);
        await WaitFor(() => received.Contains((LightingCommand.GreenLeds, (byte)4)));
        await worker.StopAsync();
        LightingOutput.Publish(LightingCommand.GreenLeds, 5);
        Check(!received.Contains((LightingCommand.GreenLeds, (byte)5)), "Stopped worker received commands");
    }
    finally { await worker.StopAsync(); LightingOutput.Publish(LightingCommand.DisableAll, 0); }
}
static async Task WaitFor(Func<bool> predicate)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (!predicate()) await Task.Delay(10, timeout.Token);
}
static async Task TestPatternScheduler()
{
    var start = PatternScheduler.Read();
    using var source = new CancellationTokenSource();
    var canceled = PatternScheduler.DelayAsync(TimeSpan.FromSeconds(30), source.Token);
    Check(PatternScheduler.Read().Pending >= start.Pending + 1, "Deadline was not queued");
    source.Cancel();
    try { await canceled; throw new InvalidOperationException("Canceled deadline completed normally"); }
    catch (OperationCanceledException) { }
    await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => PatternScheduler.DelayAsync(TimeSpan.FromMilliseconds(20), CancellationToken.None)));
    var end = PatternScheduler.Read();
    Check(end.Completed >= start.Completed + 12, "Scheduler lost deadlines");
    Check(end.Pending <= start.Pending, "Canceled work remained queued");
}
static async Task TestConnectionRecovery()
{
    Check(ConnectionRecovery.DelayFor(0).TotalSeconds == 2 && ConnectionRecovery.DelayFor(1).TotalSeconds == 4 &&
        ConnectionRecovery.DelayFor(100).TotalSeconds == 30, "Reconnect backoff is not bounded");
    var attempts = 0;
    var healthy = 0;
    var recovery = new ConnectionRecovery();
    try
    {
        recovery.Start("TestRecovery", () => Volatile.Read(ref healthy) != 0, _ =>
        {
            if (Interlocked.Increment(ref attempts) >= 2) Volatile.Write(ref healthy, 1);
            return Task.CompletedTask;
        }, _ => TimeSpan.FromMilliseconds(25));
        await WaitFor(() => Volatile.Read(ref healthy) == 1);
        await Task.Delay(100);
        Check(Volatile.Read(ref attempts) == 2, "Healthy connection retried unnecessarily");
        recovery.Stop();
        Volatile.Write(ref healthy, 0);
        await Task.Delay(100);
        Check(Volatile.Read(ref attempts) == 2, "Disabled connection retried");
    }
    finally { recovery.Stop(); }
}
static Task TestRefreshRates()
{
    var oldHue = OutputRefreshRates.Hue;
    var oldDmx = OutputRefreshRates.NetworkDmx;
    var oldRgb = OutputRefreshRates.OpenRgb;
    try
    {
        OutputRefreshRates.Hue = 20;
        Check(OutputRefreshRates.HueIntervalMs == 50, "Default Hue interval changed");
        OutputRefreshRates.NetworkDmx = 100;
        Check(OutputRefreshRates.NetworkDmx == 44, "DMX exceeded supported limit");
        OutputRefreshRates.OpenRgb = 0;
        Check(OutputRefreshRates.OpenRgb == 10 && OutputRefreshRates.OpenRgbIntervalMs == 100, "OpenRGB lower limit failed");
    }
    finally { OutputRefreshRates.Hue = oldHue; OutputRefreshRates.NetworkDmx = oldDmx; OutputRefreshRates.OpenRgb = oldRgb; }
    return Task.CompletedTask;
}

public sealed class TestConfig { public int Value { get; set; } }
internal sealed class TestClock : TimeProvider
{
    private long _timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _timestamp;
    public void Advance(TimeSpan span) => _timestamp += span.Ticks;
}
internal sealed class TestSafetyActions : ILightingSafetyActions
{
    public int Entered, Exited;
    public void EnterSafeMode() => Entered++;
    public void ExitSafeMode(bool replayState) => Exited++;
}
