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
        private string _responseMode;
        private string _brightness, _preview;
        public StreamControl(bool enabled, string colourMode = ColourModes.Average, string responseMode = ResponseModes.Default,
            string brightness = BrightnessLevels.Default)
        { _enabled = enabled; SetColourMode(colourMode); SetResponseMode(responseMode); SetBrightness(brightness); }
        public bool Enabled { get { lock (_gate) return _enabled; } }
        public string ColourMode { get { lock (_gate) return _colourMode; } }
        public string ResponseMode { get { lock (_gate) return _responseMode; } }
        public string Brightness { get { lock (_gate) return _brightness; } }
        public void SetBrightness(string level)
        {
            if (!BrightnessLevels.IsValid(level)) throw new ConfigurationException("Choose a brightness from the list.");
            lock (_gate) _brightness = level;
        }
        /// <summary>
        /// The level the menu's brightness picker has highlighted, or null. It
        /// is shown only on the scene the lights hold while the menu is open,
        /// and is never saved.
        /// </summary>
        public string PreviewBrightness { get { lock (_gate) return _preview; } }
        public void SetPreviewBrightness(string level)
        {
            if (level != null && !BrightnessLevels.IsValid(level)) throw new ConfigurationException("Choose a brightness from the list.");
            lock (_gate) _preview = level;
        }
        public void SetResponseMode(string mode)
        {
            if (!ResponseModes.IsValid(mode)) throw new ConfigurationException("Unknown response mode.");
            lock (_gate) _responseMode = mode;
        }
        public void SetColourMode(string mode)
        {
            if (!ColourModes.IsValid(mode)) throw new ConfigurationException("Choose Average or Dominant color.");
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
        public double TotalPublicationAgeSeconds { get; internal set; }
        public double WorstSendMs { get; internal set; }
        public string Describe(double now)
        {
            double elapsed = Math.Max(1e-6, (EndedAt > 0 ? EndedAt : now) - StartedAt);
            long carried = Fresh + Repeated;
            return string.Format(CultureInfo.InvariantCulture,
                "sent={0:F1}Hz new_frames={1} repeated={2} idle={3} call_age_mean={4:F1}ms call_age_max={5:F1}ms late={6} worst_send={7:F1}ms publication_age_mean={8:F1}ms",
                Sent / elapsed, Fresh, Repeated, Idle, carried == 0 ? 0 : TotalAgeSeconds / carried * 1000,
                MaxAgeSeconds * 1000, Late, WorstSendMs, carried == 0 ? 0 : TotalPublicationAgeSeconds / carried * 1000);
        }
    }

    /// <summary>
    /// Runs on the streaming thread. Monotonic absolute deadlines enforce the
    /// send cap without adding sleeps after work. Python's current default is
    /// arrival-driven with 5 Hz keepalives; send_on_arrival=false sends every
    /// 40 ms. A stall never produces catch-up bursts. The experimental response
    /// overrides arrival-driven sending with a continuous 25 Hz colour follower.
    /// </summary>
    public sealed class SenderLoop
    {
        private readonly ISyncClock _clock;
        public SenderLoop(ISyncClock clock = null) { _clock = clock ?? MonotonicClock.Instance; }

        public SenderStats Run(IDtlsSession transport, FrameMailbox frames, Channel[] channels,
                               string areaId, OutputSettings output, StreamControl control,
                               CancellationToken token, Action<string> log = null, Action firstSent = null,
                               Action<string> lightColours = null, double[][] wakeColours = null,
                               StripCalibration calibration = null)
        {
            var stats = new SenderStats { StartedAt = _clock.Now };
            var encoder = new HueStreamEncoder(areaId, channels.Select(c => c.ChannelId).ToArray());
            var wake = wakeColours == null ? null : new WakeTransition(wakeColours);
            ZoneMap map = null;
            DominantColourMap dominant = null;
            string lastMode = null;
            string lastResponse = null;
            var response = new OutputColourResponse();
            double[][] targets = null;
            double period = 1.0 / output.RateHz, keepalive = 1.0 / output.KeepaliveHz;
            double lastSend = _clock.Now - period, lastPoll = _clock.Now;
            double nextStats = _clock.Now + output.StatsIntervalSeconds;
            double nextColours = _clock.Now;
            long lastSequence = -1;
            byte[] lastMessage = null;
            byte[] black = null;
            // What the last picture sent was made from. When the menu starts
            // holding the lights, the held scene is kept without its brightness
            // level, so the menu can show it at another one.
            EdgeFrame lastFrame = null;
            double lastFade = 1;
            string lastLevel = BrightnessLevels.Default;
            double[][] held = null;
            string heldLevel = null;
            bool wasHolding = false;
            try
            {
                while (!token.IsCancellationRequested && control.Enabled)
                {
                    EdgeFrame pending = frames.Latest;
                    string responseMode = control.ResponseMode;
                    double tickPeriod = ResponseModes.IsClocked(responseMode) ? .040 : period;
                    double due = lastSend + tickPeriod;
                    if (wake == null && !ResponseModes.IsClocked(responseMode) && output.SendOnArrival && (pending == null || pending.Sequence == lastSequence))
                        _clock.WaitUntil(lastSend + keepalive, token, frames.Changed);
                    _clock.WaitUntil(due, token);
                    if (!control.Enabled) break;

                    double now = _clock.Now;
                    bool holding = control.HoldUntil > now;
                    EdgeFrame frame = holding ? null : frames.Latest;
                    bool release = false;
                    if (holding)
                    {
                        wake?.Pause();
                        // Before the reset below discards it.
                        if (!wasHolding && lastFrame != null)
                        {
                            held = HeldScene(map, dominant, response, lastFrame, lastMode, lastResponse);
                            heldLevel = lastLevel;
                        }
                        response.Reset(); targets = null;
                        if (lastMessage == null && wake != null) lastMessage = encoder.Encode(wakeColours);
                        if (lastMessage == null)
                        {
                            if (black == null) black = (byte[])encoder.EncodeBlack().Clone();
                            lastMessage = black;
                        }
                        // The menu's highlighted level, or the saved one. Until either
                        // differs from the level already shown, the last packet repeats
                        // unchanged.
                        string shown = control.PreviewBrightness ?? control.Brightness;
                        if (held != null && shown != heldLevel)
                        {
                            var preview = BrightnessLevels.Render(held,
                                lastFade * BrightnessLevels.Scale(shown), BrightnessLevels.Lift(shown));
                            lastMessage = encoder.Encode(wake == null ? preview : wake.Blend(preview, null));
                            heldLevel = shown;
                        }
                        stats.Idle++;
                    }
                    else if (frame == null)
                    {
                        response.Reset(); targets = null;
                        if (wake != null)
                        {
                            wake.Pause();
                            if (lastMessage == null) lastMessage = encoder.Encode(wakeColours);
                        }
                        else
                        {
                            if (black == null) black = (byte[])encoder.EncodeBlack().Clone();
                            lastMessage = black;
                        }
                        lastFrame = null;
                        stats.Idle++;
                    }
                    else
                    {
                        double age = Math.Max(0, now - frame.CapturedAt);
                        bool fresh = frame.Sequence != lastSequence;
                        if (fresh) stats.Fresh++; else stats.Repeated++;
                        stats.TotalAgeSeconds += age;
                        stats.TotalPublicationAgeSeconds += Math.Max(0, now - frame.PublishedAt);
                        stats.MaxAgeSeconds = Math.Max(stats.MaxAgeSeconds, age);
                        if (age > period) stats.Late++;
                        lastSequence = frame.Sequence;
                        frames.Acknowledge(lastSequence);
                        if (map == null || map.HCount != frame.HCount || map.VCount != frame.VCount || map.HasBottom != frame.HasBottom)
                        {
                            map = new ZoneMap(channels, frame.HCount, frame.VCount, output.Sigma, output.BlendInLinear, output.Fit,
                                frame.HasBottom, calibration, areaId);
                            dominant = null;
                            response.Reset(); targets = null;
                            log?.Invoke(map.Describe());
                        }
                        // Read once per send, so a change in the menu applies to the
                        // next packet without reconnecting or disturbing the response.
                        string brightness = control.Brightness;
                        double fade = Gain(output, age), gain = fade * BrightnessLevels.Scale(brightness);
                        double lift = BrightnessLevels.Lift(brightness);
                        string mode = control.ColourMode;
                        responseMode = control.ResponseMode;
                        if (mode != lastMode || responseMode != lastResponse)
                        {
                            dominant = null; lastMode = mode; lastResponse = responseMode;
                            response = new OutputColourResponse(responseMode == ResponseModes.Fast); targets = null;
                            log?.Invoke("Response: " + responseMode + "; colour=" + mode);
                        }
                        bool clocked = ResponseModes.IsClocked(responseMode);
                        if (!clocked || fresh || targets == null)
                        {
                            if (mode == ColourModes.Dominant && frame.Palettes != null)
                            {
                                if (dominant == null) dominant = new DominantColourMap(map);
                                targets = dominant.Apply(frame, clocked ? 1 : gain, responseMode == ResponseModes.Current,
                                    clocked ? 1 : lift);
                            }
                            else
                            {
                                dominant = null;
                                targets = map.Apply(responseMode == ResponseModes.Current ? frame.Zones : frame.RawZones ?? frame.Zones,
                                    clocked ? 1 : gain, clocked ? 1 : lift);
                            }
                        }
                        // A clocked response follows the unlifted targets; its output takes the lift and gain.
                        var rendered = clocked ? response.Apply(targets, fresh, now, gain, lift) : targets;
                        if (wake != null)
                        {
                            rendered = wake.Blend(rendered, now);
                            if (wake.Complete) wake = null;
                        }
                        lastMessage = encoder.Encode(rendered);
                        lastFrame = frame; lastFade = fade; lastLevel = brightness;
                        release = output.ReleaseAfterIdleSeconds > 0 && age > output.ReleaseAfterIdleSeconds;
                    }
                    if (!holding) held = null;
                    wasHolding = holding;

                    // Check cancellation again after mapping: off must not send
                    // one more picture just because it arrived during the blend.
                    token.ThrowIfCancellationRequested();
                    if (!control.Enabled) break;
                    lastSend = _clock.Now;
                    transport.Send(lastMessage);
                    stats.Sent++;
                    // Snapshot only packets that actually reached Send. Sort anonymous
                    // records by channel ID to match the area layout; at most 4 Hz.
                    if (lightColours != null && _clock.Now >= nextColours)
                    {
                        lightColours(DescribeColours(channels, lastMessage));
                        nextColours = _clock.Now + .25;
                    }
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

        /// <summary>Sends the strip's fixed reference colours until its foreground lease ends.</summary>
        public SenderStats RunCalibration(IDtlsSession transport, Channel[] channels, string areaId,
            StripCalibration calibration, CancellationToken token, Action<string> log = null,
            Action firstSent = null, Action<string> lightColours = null)
        {
            if (calibration == null || !calibration.Matches(areaId, channels))
                throw new ConfigurationException("The strip calibration does not match this area.");
            var encoder = new HueStreamEncoder(areaId, channels.Select(channel => channel.ChannelId).ToArray());
            double[][] colours = channels.Select(channel =>
            {
                int index = Array.IndexOf(calibration.ChannelIds, channel.ChannelId);
                return index < 0 ? new double[3] : StripCalibration.Palette(index);
            }).ToArray();
            var stats = new SenderStats { StartedAt = _clock.Now };
            double lastSend = _clock.Now - .040, lastPoll = _clock.Now;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    _clock.WaitUntil(lastSend + .040, token);
                    token.ThrowIfCancellationRequested();
                    byte[] message = encoder.Encode(colours);
                    lastSend = _clock.Now;
                    transport.Send(message);
                    stats.Sent++;
                    stats.WorstSendMs = Math.Max(stats.WorstSendMs, (_clock.Now - lastSend) * 1000);
                    if (stats.Sent == 1)
                    {
                        firstSent?.Invoke();
                        lightColours?.Invoke(DescribeColours(channels, message));
                    }
                    if (_clock.Now - lastPoll >= 1)
                    {
                        transport.Poll();
                        lastPoll = _clock.Now;
                    }
                }
            }
            finally { stats.EndedAt = _clock.Now; log?.Invoke("Calibration " + stats.Describe(_clock.Now)); }
            return stats;
        }

        private static string DescribeColours(Channel[] channels, byte[] message)
        {
            var colours = new string[channels.Length];
            int[] order = Enumerable.Range(0, channels.Length).OrderBy(i => channels[i].ChannelId).ToArray();
            for (int i = 0; i < order.Length; i++)
            {
                int at = HueStreamEncoder.HeaderSize + order[i] * HueStreamEncoder.ChannelRecordSize + 1;
                colours[i] = message[at].ToString("X2") + message[at + 2].ToString("X2") + message[at + 4].ToString("X2");
            }
            return string.Join(",", colours);
        }

        /// <summary>
        /// The colours of the last picture sent, in linear light before fade and
        /// brightness level, from whichever stage produced them: the clocked
        /// response's follower, the Dominant selection, or the Average blend of
        /// that frame. Null when the stage has no picture.
        /// </summary>
        private static double[][] HeldScene(ZoneMap map, DominantColourMap dominant, OutputColourResponse response,
            EdgeFrame frame, string colourMode, string responseMode)
        {
            if (ResponseModes.IsClocked(responseMode)) return response.Linear();
            if (colourMode == ColourModes.Dominant && frame.Palettes != null && dominant != null) return dominant.Linear();
            return map?.ApplyLinear(responseMode == ResponseModes.Current ? frame.Zones : frame.RawZones ?? frame.Zones);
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
