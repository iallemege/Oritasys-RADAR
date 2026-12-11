using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RDA
{
    internal enum PerfPhase { DetectionCallback, Ingestion, ContactRefresh, Drawing, RadarWarning, Count }
    internal enum PerfCount { DetectionCallbacks, LocalDetections, RejectedDetections, QueuedDetections,
        DuplicateQueued, QueueOverflow, DuplicateRefresh, ContactsBuilt, WarningEvents, Count }

    // Main-thread callbacks only; fixed storage, no per-contact log strings or sample history.
    internal static class PerformanceStats
    {
        private static readonly long[] Counts = new long[(int)PerfCount.Count];
        private static readonly long[] Samples = new long[(int)PerfPhase.Count];
        private static readonly long[] Ticks = new long[(int)PerfPhase.Count];
        private static readonly long[] MaxTicks = new long[(int)PerfPhase.Count];
        private static bool _enabled;
        private static double _windowStart;
        private static int _frames;
        private static double _frameSeconds;
        private static double _maxFrameSeconds;

        internal static long Begin() => _enabled ? Stopwatch.GetTimestamp() : 0;
        internal static void Count(PerfCount counter) { if (_enabled) Counts[(int)counter]++; }
        internal static void End(PerfPhase phase, long started)
        {
            if (!_enabled || started == 0) return;
            int i = (int)phase;
            long elapsed = Stopwatch.GetTimestamp() - started;
            Samples[i]++;
            Ticks[i] += elapsed;
            if (elapsed > MaxTicks[i]) MaxTicks[i] = elapsed;
        }

        internal static void Tick(bool enabled, double now, double interval, double frameSeconds,
            string context, Action<string> emit)
        {
            if (enabled != _enabled)
            {
                _enabled = enabled;
                Reset(now);
                return;
            }
            if (!enabled) return;
            _frames++;
            _frameSeconds += frameSeconds;
            _maxFrameSeconds = Math.Max(_maxFrameSeconds, frameSeconds);
            if (now - _windowStart < Math.Max(5, Math.Min(60, interval))) return;

            var text = new StringBuilder(768);
            text.AppendFormat(CultureInfo.InvariantCulture,
                "[perf] window={0:F1}s {1} frames={2} frameMeanMs={3:F2} frameMaxMs={4:F2}",
                now - _windowStart, context, _frames, _frames > 0 ? 1000 * _frameSeconds / _frames : 0, 1000 * _maxFrameSeconds);
            for (int i = 0; i < Counts.Length; i++) text.Append(' ').Append((PerfCount)i).Append('=').Append(Counts[i]);
            double msPerTick = 1000.0 / Stopwatch.Frequency;
            for (int i = 0; i < Samples.Length; i++)
            {
                text.AppendFormat(CultureInfo.InvariantCulture, " {0}[n={1},totalMs={2:F3},meanMs={3:F3},maxMs={4:F3}]",
                    (PerfPhase)i, Samples[i], Ticks[i] * msPerTick,
                    Samples[i] > 0 ? Ticks[i] * msPerTick / Samples[i] : 0, MaxTicks[i] * msPerTick);
            }
            emit(text.ToString());
            Reset(now);
        }

        private static void Reset(double now)
        {
            Array.Clear(Counts, 0, Counts.Length);
            Array.Clear(Samples, 0, Samples.Length);
            Array.Clear(Ticks, 0, Ticks.Length);
            Array.Clear(MaxTicks, 0, MaxTicks.Length);
            _windowStart = now;
            _frames = 0;
            _frameSeconds = _maxFrameSeconds = 0;
        }
    }
}
