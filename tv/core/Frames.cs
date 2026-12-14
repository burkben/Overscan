using System;
using System.Diagnostics;
using System.Threading;

namespace TizenHueSync.Core
{
    public interface ISyncClock
    {
        double Now { get; }
        void WaitUntil(double deadline, CancellationToken token, WaitHandle wake = null);
    }

    public sealed class MonotonicClock : ISyncClock
    {
        public static readonly MonotonicClock Instance = new MonotonicClock();
        public double Now { get { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; } }
        public void WaitUntil(double deadline, CancellationToken token, WaitHandle wake = null)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                double remaining = deadline - Now;
                if (remaining <= 0) return;
                int ms = (int)Math.Min(int.MaxValue, Math.Ceiling(remaining * 1000));
                if (wake != null)
                {
                    int signal = WaitHandle.WaitAny(new[] { token.WaitHandle, wake }, ms);
                    token.ThrowIfCancellationRequested();
                    if (signal == 1) return;
                }
                else if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
            }
        }
    }

    public sealed class EdgeFrame
    {
        public int HCount { get; }
        public int VCount { get; }
        public double CapturedAt { get; }
        // In production CapturedAt is the capture-call start, not the source
        // presentation time. Preserve return/publication separately for latency.
        public double CaptureReturnedAt { get; }
        public double PublishedAt { get; }
        public long Sequence { get; }
        internal byte[][] Zones { get; }
        internal byte[][] RawZones { get; }
        internal ColourPalette[] Palettes { get; }
        /// <summary>
        /// False when no light may draw on the bottom zones. The colour sampler
        /// then did not measure them and they hold no picture; screen capture
        /// measured them, but the room has no light along the bottom edge.
        /// </summary>
        public bool HasBottom { get; }
        internal EdgeFrame(int h, int v, byte[][] zones, double at, long sequence, ColourPalette[] palettes = null, byte[][] rawZones = null,
                           double? captureReturnedAt = null, double? publishedAt = null, bool hasBottom = true)
        { HCount = h; VCount = v; Zones = zones; CapturedAt = at; Sequence = sequence; Palettes = palettes; RawZones = rawZones;
          CaptureReturnedAt = captureReturnedAt ?? at; PublishedAt = publishedAt ?? CaptureReturnedAt; HasBottom = hasBottom; }
        public byte[][] CopyZones()
        {
            var copy = new byte[Zones.Length][];
            for (int i = 0; i < copy.Length; i++) copy[i] = (byte[])Zones[i].Clone();
            return copy;
        }
    }

    /// <summary>Port of edges.repair_unwritten, including lower-index tie breaking.</summary>
    public static class FrameRepair
    {
        public static bool IsUnwritten(byte[] rgb)
        { return rgb[0] == 0 && rgb[2] == 0 && rgb[1] >= 126 && rgb[1] <= 142; }

        public static byte[][] Repair(byte[][] zones, out int repairedCount)
        {
            repairedCount = 0;
            var bad = new bool[zones.Length];
            for (int i = 0; i < zones.Length; i++)
                if (bad[i] = IsUnwritten(zones[i])) repairedCount++;
            if (repairedCount == 0) return zones;
            if (repairedCount == zones.Length) return null;
            var result = (byte[][])zones.Clone();
            for (int i = 0; i < zones.Length; i++)
            {
                if (!bad[i]) continue;
                int nearest = -1, distance = int.MaxValue;
                for (int g = 0; g < zones.Length; g++)
                {
                    if (bad[g]) continue;
                    int gap = Math.Abs(g - i);
                    gap = Math.Min(gap, zones.Length - gap);
                    if (gap < distance) { nearest = g; distance = gap; }
                }
                result[i] = zones[nearest];
            }
            return result;
        }
    }

    /// <summary>
    /// Capture and sender share exactly one immutable frame. Publish copies the
    /// sampler's reusable RGB buffer; nothing is queued and no UDP is involved.
    /// All-corrupt frames leave the previous timestamp intact so idle handling
    /// still releases a capture path that produces nothing usable.
    /// </summary>
    public sealed class FrameMailbox : IDisposable
    {
        private readonly object _gate = new object();
        private readonly AutoResetEvent _changed = new AutoResetEvent(false);
        private EdgeFrame _latest;
        private double _earliestCapture = double.NegativeInfinity;
        private long _sequence;
        public WaitHandle Changed { get { return _changed; } }
        public long RepairedZones { get; private set; }
        public long DroppedFrames { get; private set; }

        public bool Publish(int h, int v, byte[] rgb, double capturedAt, bool repair = true, ColourPalette[] palettes = null, byte[] rawRgb = null,
                            double? captureReturnedAt = null, double? publishedAt = null, bool hasBottom = true)
        {
            double returned = captureReturnedAt ?? capturedAt, published = publishedAt ?? returned;
            if (!SyncConfiguration.Finite(capturedAt) || !SyncConfiguration.Finite(returned) || !SyncConfiguration.Finite(published)
                || returned < capturedAt || published < returned)
                throw new ArgumentException("Invalid capture timestamps.");
            if (h < 0 || v < 0 || h + v == 0 || rgb == null || rgb.Length != (h + v) * 6)
                throw new ArgumentException("Invalid capture frame geometry or RGB length.");
            var zones = new byte[(h + v) * 2][];
            for (int i = 0; i < zones.Length; i++)
                zones[i] = new[] { rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2] };
            byte[][] rawZones = null;
            if (rawRgb != null)
            {
                if (rawRgb.Length != rgb.Length) throw new ArgumentException("Invalid raw capture RGB length.");
                rawZones = new byte[zones.Length][];
                for (int i = 0; i < zones.Length; i++)
                    rawZones[i] = new[] { rawRgb[i * 3], rawRgb[i * 3 + 1], rawRgb[i * 3 + 2] };
            }
            if (palettes != null)
            {
                if (palettes.Length != zones.Length || Array.Exists(palettes, p => p == null))
                    throw new ArgumentException("Invalid capture palette geometry.");
                palettes = (ColourPalette[])palettes.Clone(); // individual palettes are immutable
            }
            byte[][] original = zones;
            int repaired = 0;
            if (repair) zones = FrameRepair.Repair(zones, out repaired);
            if (rawZones != null && zones != null && repaired > 0)
            {
                var repairedRaw = new byte[rawZones.Length][];
                for (int i = 0; i < zones.Length; i++) repairedRaw[i] = rawZones[Array.IndexOf(original, zones[i])];
                rawZones = repairedRaw;
            }
            if (palettes != null && zones != null && repaired > 0)
            {
                var repairedPalettes = new ColourPalette[palettes.Length];
                for (int i = 0; i < zones.Length; i++)
                    repairedPalettes[i] = palettes[Array.IndexOf(original, zones[i])];
                palettes = repairedPalettes;
            }
            lock (_gate)
            {
                // A read started before wake may still be in native code
                // when the TV resumes. It cannot start the new session.
                if (capturedAt < _earliestCapture) return false;
                RepairedZones += repaired;
                if (zones == null) { DroppedFrames++; return false; }
                _latest = new EdgeFrame(h, v, zones, capturedAt, ++_sequence, palettes, rawZones, returned, published, hasBottom);
                _changed.Set();
            }
            return true;
        }

        public EdgeFrame Latest { get { lock (_gate) return _latest; } }
        internal void RequireFreshPicture(double now)
        {
            lock (_gate) { _latest = null; _earliestCapture = now; }
        }
        internal void Acknowledge(long sequence)
        {
            lock (_gate)
                if (_latest != null && _latest.Sequence == sequence) _changed.Reset();
        }
        public void Wake() { _changed.Set(); }
        public void Dispose() { _changed.Dispose(); }
    }
}
