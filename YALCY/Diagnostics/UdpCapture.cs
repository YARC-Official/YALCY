using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using YALCY.Udp;

namespace YALCY.Diagnostics;

/// <summary>Versioned, bounded recording of validated YARG packets with monotonic relative timestamps.</summary>
public static class UdpCapture
{
    private const uint Magic = 0x43554159; // YAUC
    private const ushort Version = 1;
    private const int MaximumPacketBytes = 65507;
    private static readonly object Gate = new();
    private static Session? _session;
    private sealed record Entry(long Ticks, byte[] Data);
    private sealed class Session
    {
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly Channel<Entry> Queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(2048) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public readonly string Path;
        public Task Writer = Task.CompletedTask;
        public long Written, Dropped;
        public Session(string path) => Path = path;
    }
    public static bool IsRecording { get { lock (Gate) return _session != null; } }
    public static string Start() => StartInDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YALCY", "Captures"));
    internal static string StartInDirectory(string directory)
    {
        lock (Gate)
        {
            if (_session != null) return _session.Path;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"yarg-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.yargcapture");
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            var session = new Session(path);
            _session = session;
            session.Writer = Task.Run(() => WriteAsync(session, stream));
            return path;
        }
    }
    internal static void Observe(byte[] packet)
    {
        lock (Gate)
        {
            var session = _session;
            if (session == null || session.Writer.IsCompleted) return;
            // Consumers are allowed to mutate their packet buffer; retain our own snapshot.
            if (!session.Queue.Writer.TryWrite(new Entry(session.Clock.Elapsed.Ticks, (byte[])packet.Clone())))
                Interlocked.Increment(ref session.Dropped);
        }
    }
    private static async Task WriteAsync(Session session, FileStream stream)
    {
        using (stream)
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(Magic);
            writer.Write(Version);
            await foreach (var entry in session.Queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                writer.Write(entry.Ticks);
                writer.Write(entry.Data.Length);
                writer.Write(entry.Data);
                Interlocked.Increment(ref session.Written);
            }
            writer.Flush();
        }
    }
    public static async Task<string> StopAsync()
    {
        Session? session;
        lock (Gate)
        {
            session = _session;
            if (session == null) return "No UDP recording is active.";
            _session = null;
            session.Queue.Writer.TryComplete();
        }
        await session.Writer.ConfigureAwait(false);
        return $"Saved {session.Written} packets ({session.Dropped} dropped): {session.Path}";
    }
    /// <summary>Replay only to loopback. The receiving YALCY instance may drive real hardware.</summary>
    public static async Task<long> ReplayAsync(string path, int port, CancellationToken token = default)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != Magic || reader.ReadUInt16() != Version) throw new InvalidDataException("Not a supported YALCY capture.");
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        var target = new IPEndPoint(IPAddress.Loopback, port);
        var clock = Stopwatch.StartNew();
        long previous = 0, count = 0;
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            var ticks = reader.ReadInt64();
            var size = reader.ReadInt32();
            if (ticks < previous || ticks > TimeSpan.FromDays(7).Ticks || size is < UdpIntake.MIN_PACKET_SIZE or > MaximumPacketBytes)
                throw new InvalidDataException("Invalid capture record.");
            var packet = reader.ReadBytes(size);
            if (packet.Length != size || !UdpIntake.TryValidatePacket(packet, out _)) throw new InvalidDataException("Invalid YARG packet in capture.");
            var remaining = TimeSpan.FromTicks(ticks) - clock.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token).ConfigureAwait(false);
            await socket.SendAsync(packet.AsMemory(), target, token).ConfigureAwait(false);
            previous = ticks;
            count++;
        }
        return count;
    }
}
