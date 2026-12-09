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
    ("Invalid BPM is safe for strobe timing", TestStrobe)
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
static async Task WaitFor(Func<bool> predicate)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (!predicate()) await Task.Delay(10, timeout.Token);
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
