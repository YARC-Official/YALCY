using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace YALCY.Lighting;

// Shared monotonic deadline queue: one timer for beat, timed and flash patterns.
// Continuations run outside the queue lock; cancellation removes pending work immediately.
internal static class PatternScheduler
{
    private sealed record Entry(long Deadline, long Sequence, TaskCompletionSource Completion);
    private static readonly object Gate = new();
    private static readonly SortedSet<Entry> Pending = new(Comparer<Entry>.Create((a, b) =>
        a.Deadline == b.Deadline ? a.Sequence.CompareTo(b.Sequence) : a.Deadline.CompareTo(b.Deadline)));
    private static readonly Timer Timer = new(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    private static long _sequence, _completed, _lateTicks, _maxLateTicks;
    internal static async Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deadline = Stopwatch.GetTimestamp() + (long)(Math.Clamp(delay.TotalSeconds, 0.001, 60) * Stopwatch.Frequency);
        var entry = new Entry(deadline, Interlocked.Increment(ref _sequence), completion);
        lock (Gate) { Pending.Add(entry); ArmLocked(); }
        using var registration = token.Register(() =>
        {
            lock (Gate) { Pending.Remove(entry); ArmLocked(); }
            completion.TrySetCanceled(token);
        });
        await completion.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }
    private static void ArmLocked()
    {
        if (Pending.Count == 0) { Timer.Change(Timeout.Infinite, Timeout.Infinite); return; }
        var remaining = (Pending.Min!.Deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
        Timer.Change((int)Math.Clamp(Math.Ceiling(remaining), 1, 60000), Timeout.Infinite);
    }
    private static void Tick()
    {
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            while (Pending.Min is { } entry && entry.Deadline <= now)
            {
                Pending.Remove(entry);
                var late = now - entry.Deadline;
                _completed++; _lateTicks += late; _maxLateTicks = Math.Max(_maxLateTicks, late);
                entry.Completion.TrySetResult();
            }
            ArmLocked();
        }
    }
    internal sealed record Snapshot(int Pending, long Completed, double MeanLateMs, double MaxLateMs);
    internal static Snapshot Read()
    {
        lock (Gate) return new(Pending.Count, _completed,
            _completed == 0 ? 0 : _lateTicks * 1000.0 / Stopwatch.Frequency / _completed,
            _maxLateTicks * 1000.0 / Stopwatch.Frequency);
    }
}
