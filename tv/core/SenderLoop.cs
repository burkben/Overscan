using System;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace TizenHueSync.Core
{
    public sealed class StreamControl
    {
        private readonly object _gate = new object();
        private bool _enabled;
        private double _holdUntil;
        private string _colourMode;
        public StreamControl(bool enabled, string colourMode = ColourModes.Average)
        { _enabled = enabled; SetColourMode(colourMode); }
        public bool Enabled { get { lock (_gate) return _enabled; } }
        public string ColourMode { get { lock (_gate) return _colourMode; } }
        public void SetColourMode(string mode)
        {
            if (!ColourModes.IsValid(mode)) throw new ConfigurationException("Choose Average or Dominant colour.");
            lock (_gate) _colourMode = mode;
        }
        public double HoldUntil { get { lock (_gate) return _holdUntil; } }
        public void SetEnabled(bool enabled) { lock (_gate) _enabled = enabled; }
        public void Hold(double now, double seconds)
        {
            if (!SyncConfiguration.Finite(seconds)) throw new ArgumentException("Invalid hold duration.");
            lock (_gate) _holdUntil = now + Math.Max(0, Math.Min(60, seconds));
        }
    }

    public sealed class SenderStats
    {
        public long Sent { get; internal set; }
        public long Fresh { get; internal set; }
        public long Repeated { get; internal set; }
        public long Idle { get; internal set; }
        public long Late { get; internal set; }
        public double StartedAt { get; internal set; }
        public double EndedAt { get; internal set; }
        public double TotalAgeSeconds { get; internal set; }
        public double MaxAgeSeconds { get; internal set; }
        public double WorstSendMs { get; internal set; }
        public string Describe(double now)
        {
            double elapsed = Math.Max(1e-6, (EndedAt > 0 ? EndedAt : now) - StartedAt);
            long carried = Fresh + Repeated;
            return string.Format(CultureInfo.InvariantCulture,
                "sent={0:F1}Hz fresh={1} repeated={2} idle={3} age_mean={4:F1}ms age_max={5:F1}ms late={6} worst_send={7:F1}ms",
                Sent / elapsed, Fresh, Repeated, Idle, carried == 0 ? 0 : TotalAgeSeconds / carried * 1000,
                MaxAgeSeconds * 1000, Late, WorstSendMs);
        }
    }

    /// <summary>
    /// Runs on the streaming thread. Monotonic absolute deadlines enforce the
    /// send cap without adding sleeps after work. Python's current default is
    /// arrival-driven with 5 Hz keepalives; send_on_arrival=false sends every
    /// 40 ms. A stall never produces catch-up bursts. No interpolation is added.
    /// </summary>
    public sealed class SenderLoop
    {
        private readonly ISyncClock _clock;
        public SenderLoop(ISyncClock clock = null) { _clock = clock ?? MonotonicClock.Instance; }

        public SenderStats Run(IDtlsSession transport, FrameMailbox frames, Channel[] channels,
                               string areaId, OutputSettings output, StreamControl control,
                               CancellationToken token, Action<string> log = null, Action firstSent = null)
        {
            var stats = new SenderStats { StartedAt = _clock.Now };
            var encoder = new HueStreamEncoder(areaId, channels.Select(c => c.ChannelId).ToArray());
            ZoneMap map = null;
            DominantColourMap dominant = null;
            string lastMode = null;
            double period = 1.0 / output.RateHz, keepalive = 1.0 / output.KeepaliveHz;
            double lastSend = _clock.Now - period, lastPoll = _clock.Now;
            double nextStats = _clock.Now + output.StatsIntervalSeconds;
            long lastSequence = -1;
            byte[] lastMessage = null;
            byte[] black = null;
            try
            {
                while (!token.IsCancellationRequested && control.Enabled)
                {
                    EdgeFrame pending = frames.Latest;
                    double due = lastSend + period;
                    if (output.SendOnArrival && (pending == null || pending.Sequence == lastSequence))
                        _clock.WaitUntil(lastSend + keepalive, token, frames.Changed);
                    _clock.WaitUntil(due, token);
                    if (!control.Enabled) break;

                    double now = _clock.Now;
                    bool holding = control.HoldUntil > now;
                    EdgeFrame frame = holding ? null : frames.Latest;
                    bool release = false;
                    if (holding)
                    {
                        if (lastMessage == null)
                        {
                            if (black == null) black = (byte[])encoder.EncodeBlack().Clone();
                            lastMessage = black;
                        }
                        stats.Idle++;
                    }
                    else if (frame == null)
                    {
                        if (black == null) black = (byte[])encoder.EncodeBlack().Clone();
                        lastMessage = black;
                        stats.Idle++;
                    }
                    else
                    {
                        double age = Math.Max(0, now - frame.CapturedAt);
                        if (frame.Sequence != lastSequence) stats.Fresh++; else stats.Repeated++;
                        stats.TotalAgeSeconds += age;
                        stats.MaxAgeSeconds = Math.Max(stats.MaxAgeSeconds, age);
                        if (age > period) stats.Late++;
                        lastSequence = frame.Sequence;
                        frames.Acknowledge(lastSequence);
                        if (map == null || map.HCount != frame.HCount || map.VCount != frame.VCount)
                        {
                            map = new ZoneMap(channels, frame.HCount, frame.VCount, output.Sigma, output.BlendInLinear, output.Fit);
                            dominant = null;
                            log?.Invoke(map.Describe());
                        }
                        double gain = Gain(output, age);
                        string mode = control.ColourMode;
                        if (mode != lastMode) { dominant = null; lastMode = mode; }
                        if (mode == ColourModes.Dominant && frame.Palettes != null)
                        {
                            if (dominant == null) dominant = new DominantColourMap(map);
                            lastMessage = encoder.Encode(dominant.Apply(frame, gain));
                        }
                        else
                        {
                            dominant = null;
                            lastMessage = encoder.Encode(map.Apply(frame.Zones, gain));
                        }
                        release = output.ReleaseAfterIdleSeconds > 0 && age > output.ReleaseAfterIdleSeconds;
                    }

                    // Check cancellation again after mapping: off must not send
                    // one more picture just because it arrived during the blend.
                    token.ThrowIfCancellationRequested();
                    if (!control.Enabled) break;
                    lastSend = _clock.Now;
                    transport.Send(lastMessage);
                    stats.Sent++;
                    stats.WorstSendMs = Math.Max(stats.WorstSendMs, (_clock.Now - lastSend) * 1000);
                    if (stats.Sent == 1) firstSent?.Invoke();
                    if (release) break;
                    if (_clock.Now - lastPoll >= 1)
                    {
                        transport.Poll();
                        lastPoll = _clock.Now;
                    }
                    if (_clock.Now >= nextStats)
                    {
                        log?.Invoke(stats.Describe(_clock.Now));
                        nextStats = _clock.Now + output.StatsIntervalSeconds;
                    }
                }
            }
            finally { stats.EndedAt = _clock.Now; log?.Invoke(stats.Describe(_clock.Now)); }
            return stats;
        }

        public static double Gain(OutputSettings output, double age)
        {
            double stale = age - output.IdleAfterSeconds;
            double fadeSeconds = Math.Max(1e-3, output.IdleFadeMs / 1000);
            return stale <= 0 ? output.Brightness
                : stale >= fadeSeconds ? 0 : output.Brightness * (1 - stale / fadeSeconds);
        }
    }
}
