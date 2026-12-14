using System;
using System.Diagnostics;
using System.Globalization;

namespace HueSyncProbe
{
    /// <summary>
    /// Normal capture wrapper contract, established by SecondCapture. A zero
    /// return alone is insufficient: the vendor can mask positive failures.
    /// This gate runs before copying or publishing and contains no native calls.
    /// Accepted metadata does not prove a new source frame.
    /// </summary>
    internal sealed class CaptureResultGate
    {
        private readonly long _frequency;
        private long? _invalidSince;
        public long Attempts { get; private set; }
        public long NativeErrors { get; private set; }
        public long InvalidMetadata { get; private set; }
        public long Accepted { get; private set; }
        public long Published { get; private set; }
        public long CaptureTicks { get; private set; }
        public long LongestInvalidTicks { get; private set; }
        private int _consecutiveFailures;
        private const int BackOffAfter = 6;

        // Do not hammer the video service during a source switch. Keep early
        // retries fast so a protected film can hand over to the color sampler.
        internal int DelayMs(bool still, int elapsedMs)
        {
            if (_consecutiveFailures > 0) return _consecutiveFailures >= BackOffAfter ? 250 : Config.FrameBudgetMs;
            return Math.Max(0, (still ? 200 : Config.FrameBudgetMs) - elapsedMs);
        }

        internal CaptureResultGate(long frequency = 0)
        { _frequency = frequency == 0 ? Stopwatch.Frequency : frequency;
          if (_frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency)); }

        internal bool Process(int result, int width, int height, int format,
                              int requestedWidth, int requestedHeight,
                              long started, long returned, Func<bool> consume)
        {
            if (returned < started) throw new ArgumentException("Capture clock moved backwards.");
            if (consume == null) throw new ArgumentNullException(nameof(consume));
            Attempts++;
            CaptureTicks += returned - started;
            bool valid = result == 0 && requestedWidth > 0 && requestedHeight > 0
                && width == requestedWidth && height == requestedHeight && format == 0;
            if (!valid)
            {
                if (_consecutiveFailures < BackOffAfter) _consecutiveFailures++;
                if (result != 0) NativeErrors++; else InvalidMetadata++;
                if (!_invalidSince.HasValue) _invalidSince = started;
                UpdateInvalid(returned);
                return false;
            }
            UpdateInvalid(returned);
            _invalidSince = null;
            _consecutiveFailures = 0;
            Accepted++;
            if (consume()) Published++;
            return true;
        }

        private void UpdateInvalid(long now)
        {
            if (_invalidSince.HasValue)
                LongestInvalidTicks = Math.Max(LongestInvalidTicks, Math.Max(0, now - _invalidSince.Value));
        }

        internal double Milliseconds(long ticks) { return ticks * (1000.0 / _frequency); }

        internal string Describe(long now, long beginning)
        {
            UpdateInvalid(now);
            double elapsed = Math.Max(1e-6, (now - beginning) / (double)_frequency);
            return string.Format(CultureInfo.InvariantCulture,
                "calls={0:F2}Hz accepted={1:F2}Hz published={2:F2}Hz attempts={3} native_errors={4} invalid_metadata={5} " +
                "invalid_run={6:F1}ms longest_invalid={7:F1}ms capture_mean={8:F3}ms source_freshness=unmeasured",
                Attempts / elapsed, Accepted / elapsed, Published / elapsed, Attempts, NativeErrors, InvalidMetadata,
                _invalidSince.HasValue ? Milliseconds(Math.Max(0, now - _invalidSince.Value)) : 0,
                Milliseconds(LongestInvalidTicks), Attempts == 0 ? 0 : Milliseconds(CaptureTicks) / Attempts);
        }
    }
}
