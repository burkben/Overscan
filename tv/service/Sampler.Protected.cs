using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>
    /// Copy-protected video. On some firmware secvideo_api_capture_screen
    /// returns -4 for as long as a protected stream plays: measured on a 2022
    /// Frame LS03B (Tizen 6.5) during Netflix, 866 consecutive refusals with
    /// the requested size and format otherwise intact. Without frames the
    /// lights fade out after the idle time.
    ///
    /// The TV's own colour sampler keeps answering during that refusal, so
    /// while it lasts the edge colours come from a ring of sample points
    /// instead. It is much coarser than a frame: a few 16x16 blocks, two per
    /// settle time, interpolated around the edge zones. The full-frame call is
    /// retried every couple of seconds and takes over again as soon as it is
    /// allowed. A TV without the sampler behaves exactly as before.
    ///
    /// A sampled frame counts as a picture for the menu's capture status, so
    /// "No picture" is shown only when neither source is giving one.
    /// </summary>
    static partial class Sampler
    {
        const int CopyProtected = -4;
        /// About half a second of refusals at the failing-call pace, well inside the idle fade.
        const int RefusalsBeforeSampler = 6;
        /// How long to follow the sampler before asking for a full frame again.
        const int RetryFullFrameMs = 2000;
        const int SamplePoints = 16;
        /// Top and bottom points sit inside the bars of a 2.39:1 picture (12.8% each).
        const double TopBottomInset = 0.15, SideInset = 0.04;
        const int RoundFailuresBeforeRest = 24, RestSeconds = 30;

        static ColourSampler _colourSampler;
        static bool _colourSamplerTried, _protectedActive;
        static string _colourSamplerStatus = "";
        static int _nextRound, _roundFailures;
        static long _restUntil, _protectedFrames, _protectedEpisodes, _failedRounds;
        static double _lastPassMs;

        static int _layoutZones, _layoutPoints;
        static int[] _pointX, _pointY, _zoneBefore, _zoneAfter;
        static double[] _zoneWeight, _pointLinear;
        static bool[] _pointValid;

        /// <summary>
        /// Publishes sampler frames for a while. True when the caller should go
        /// straight back to one full-frame attempt; false when this TV cannot
        /// follow a protected picture and the normal backoff applies.
        /// </summary>
        static bool FollowProtectedPicture(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> shouldCapture, int hc, int vc, byte[] packet,
            CaptureHealth status = null)
        {
            if (!_colourSamplerTried)
            {
                _colourSamplerTried = true;
                _colourSampler = ColourSampler.Load(out _colourSamplerStatus);
                log("Sampler", "copy-protected picture; color sampler "
                    + (_colourSampler == null ? "unavailable: " : "in use: ") + _colourSamplerStatus);
            }
            ColourSampler sampler = _colourSampler;
            long entered = Stopwatch.GetTimestamp();
            if (sampler == null || entered < _restUntil) return false;
            try
            {
                Layout(sampler, hc, vc);
                if (!_protectedActive)
                {
                    // Never carry colours over from an earlier protected stream.
                    _protectedActive = true;
                    _protectedEpisodes++;
                    _nextRound = 0;
                    Array.Clear(_pointValid, 0, _pointValid.Length);
                }
                int slots = Math.Min(sampler.Slots, 4);
                int rounds = (_layoutPoints + slots - 1) / slots;
                while (_running && !token.IsCancellationRequested && shouldCapture())
                {
                    long started = Stopwatch.GetTimestamp();
                    // Read every point before the first frame; afterwards refresh half the ring per frame.
                    int pass = AllPointsValid() ? Math.Max(1, rounds / 2) : rounds;
                    for (int n = 0; n < pass; n++)
                    {
                        int round = _nextRound;
                        _nextRound = (round + 1) % rounds;
                        bool failed = false;
                        // Slots in one round read points from opposite sides of the ring.
                        for (int slot = 0; slot < slots; slot++)
                        {
                            int point = round + slot * rounds;
                            if (point < _layoutPoints && sampler.Set(slot, _pointX[point], _pointY[point]) != 0) failed = true;
                        }
                        if (token.WaitHandle.WaitOne(sampler.DelayMs)) return true;
                        for (int slot = 0; slot < slots; slot++)
                        {
                            int point = round + slot * rounds;
                            if (point >= _layoutPoints) continue;
                            if (sampler.Get(slot, out int r, out int g, out int b) != 0) { failed = true; continue; }
                            _pointLinear[point * 3] = Colour.SrgbToLinear((byte)r);
                            _pointLinear[point * 3 + 1] = Colour.SrgbToLinear((byte)g);
                            _pointLinear[point * 3 + 2] = Colour.SrgbToLinear((byte)b);
                            _pointValid[point] = true;
                        }
                        if (!failed) { _roundFailures = 0; continue; }
                        _failedRounds++;
                        if (++_roundFailures < RoundFailuresBeforeRest) continue;
                        _roundFailures = 0;
                        _restUntil = Stopwatch.GetTimestamp() + RestSeconds * Stopwatch.Frequency;
                        log("Sampler", "color sampler calls keep failing; resting " + RestSeconds + "s");
                        return false;
                    }
                    sampler.Proven();
                    long returned = Stopwatch.GetTimestamp();
                    _lastPassMs = (returned - started) * 1000.0 / Stopwatch.Frequency;
                    if (AllPointsValid())
                    {
                        byte[] raw = BuildSampledFrame(packet);
                        if (token.IsCancellationRequested || !_running) return true;
                        bool published = publish(hc, vc, packet, null, raw, started / (double)Stopwatch.Frequency,
                            returned / (double)Stopwatch.Frequency);
                        if (published) _protectedFrames++;
                        // The refused full-frame call started the menu's "No picture"
                        // timer; a sampled frame is a picture and clears it.
                        status?.Attempt(true, published, returned / (double)Stopwatch.Frequency);
                    }
                    if ((returned - entered) * 1000 / Stopwatch.Frequency >= RetryFullFrameMs) break;
                }
                return true;
            }
            catch (Exception ex)
            {
                _colourSampler = null;
                _colourSamplerStatus = "stopped (" + ex.GetType().Name + ")";
                log("Sampler", "color sampler " + _colourSamplerStatus);
                return false;
            }
        }

        /// <summary>
        /// For firmware without the full-frame capture library at all (e.g. Tizen 9,
        /// where libsec-video-capture.so.0 is gone and the rest of the capture stack
        /// is SMACK-restricted). Runs the colour sampler as the only source.
        /// When the sampler is not usable either, capture is reported as
        /// unavailable, exactly as before. While the sampler keeps failing the
        /// menu is told there is no picture, as it is for a refused capture.
        /// </summary>
        static void RunSamplerOnly(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> shouldCapture, CaptureHealth status)
        {
            if (!_colourSamplerTried)
            {
                _colourSamplerTried = true;
                _colourSampler = ColourSampler.Load(out _colourSamplerStatus);
            }
            log("Sampler", "no full-frame capture; color sampler "
                + (_colourSampler == null ? "unavailable: " : "in use: ") + _colourSamplerStatus);
            if (_colourSampler == null) { status?.MarkUnavailable(); return; }

            int hc = Config.HorizontalZones, vc = Config.VerticalZones;
            var packet = new byte[(hc + vc) * 2 * 3];
            ResetTemporalState((hc + vc) * 2);
            while (_running && !token.IsCancellationRequested)
            {
                if (!shouldCapture())
                {
                    status?.Paused();
                    _protectedActive = false;
                    token.WaitHandle.WaitOne(100);
                    continue;
                }
                // FollowProtectedPicture hands back control every RetryFullFrameMs;
                // with no full-frame path there is nothing to retry, so just go again.
                if (FollowProtectedPicture(publish, log, token, shouldCapture, hc, vc, packet, status)) continue;
                if (_colourSampler == null) { status?.MarkUnavailable(); return; }
                // Resting after repeated failed rounds, or the sampler was not ready yet.
                // A stop during the wait is not a capture fault.
                if (_running && !token.IsCancellationRequested)
                    status?.Attempt(false, false, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                token.WaitHandle.WaitOne(1000);
            }
        }

        static bool AllPointsValid()
        {
            foreach (bool valid in _pointValid) if (!valid) return false;
            return true;
        }

        /// Zone centres in the published order (top L-R, right T-B, bottom R-L,
        /// left B-T), a ring of sample points on some of them, and for every
        /// zone the two ring points it lies between.
        static void Layout(ColourSampler sampler, int hc, int vc)
        {
            int zones = (hc + vc) * 2;
            if (_pointX != null && _layoutZones == zones) return;
            int points = Math.Min(SamplePoints, zones);
            var u = new double[zones];
            var v = new double[zones];
            double span = 1 - 2 * TopBottomInset;
            int zone = 0;
            for (int i = 0; i < hc; i++, zone++) { u[zone] = (i + 0.5) / hc; v[zone] = TopBottomInset; }
            for (int i = 0; i < vc; i++, zone++) { u[zone] = 1 - SideInset; v[zone] = TopBottomInset + (i + 0.5) / vc * span; }
            for (int i = 0; i < hc; i++, zone++) { u[zone] = 1 - (i + 0.5) / hc; v[zone] = 1 - TopBottomInset; }
            for (int i = 0; i < vc; i++, zone++) { u[zone] = SideInset; v[zone] = 1 - TopBottomInset - (i + 0.5) / vc * span; }

            var pointZone = new int[points];
            var pointX = new int[points];
            var pointY = new int[points];
            for (int p = 0; p < points; p++)
            {
                int at = (int)((p + 0.5) * zones / points);
                pointZone[p] = at;
                pointX[p] = Clamp((int)(u[at] * sampler.FullWidth) - sampler.BlockWidth / 2, 0,
                    Math.Max(0, sampler.FullWidth - sampler.BlockWidth));
                pointY[p] = Clamp((int)(v[at] * sampler.FullHeight) - sampler.BlockHeight / 2, 0,
                    Math.Max(0, sampler.FullHeight - sampler.BlockHeight));
            }

            var before = new int[zones];
            var after = new int[zones];
            var weight = new double[zones];
            for (zone = 0; zone < zones; zone++)
            {
                int next = 0;
                while (next < points && pointZone[next] <= zone) next++;
                int a = (next - 1 + points) % points, b = next % points;
                int from = next == 0 ? pointZone[a] - zones : pointZone[a];
                int to = next >= points ? pointZone[b] + zones : pointZone[b];
                before[zone] = a;
                after[zone] = b;
                weight[zone] = to == from ? 0 : (zone - from) / (double)(to - from);
            }

            _pointX = pointX; _pointY = pointY; _zoneBefore = before; _zoneAfter = after; _zoneWeight = weight;
            _pointLinear = new double[points * 3];
            _pointValid = new bool[points];
            _layoutPoints = points;
            _layoutZones = zones;
        }

        /// Interpolates the ring in linear light, then the same gamut mapping,
        /// temporal smoothing and raw copy as a captured frame.
        static byte[] BuildSampledFrame(byte[] packet)
        {
            var targets = new double[_layoutZones * 3];
            for (int zone = 0; zone < _layoutZones; zone++)
            {
                int a = _zoneBefore[zone] * 3, b = _zoneAfter[zone] * 3;
                double w = _zoneWeight[zone];
                LinearRgb colour = HueGamut.Map(new LinearRgb(
                    _pointLinear[a] + (_pointLinear[b] - _pointLinear[a]) * w,
                    _pointLinear[a + 1] + (_pointLinear[b + 1] - _pointLinear[a + 1]) * w,
                    _pointLinear[a + 2] + (_pointLinear[b + 2] - _pointLinear[a + 2]) * w));
                targets[zone * 3] = colour.R;
                targets[zone * 3 + 1] = colour.G;
                targets[zone * 3 + 2] = colour.B;
            }
            ApplyTemporalSmoothing(targets, packet);
            var raw = new byte[targets.Length];
            for (int i = 0; i < raw.Length; i++)
                raw[i] = (byte)Clamp((int)Math.Round(LinearToSrgb(targets[i]) * 255.0), 0, 255);
            return raw;
        }

#if CAPTURE_MEASUREMENT
        /// Up to three lines for the diagnostic panel; null until a refusal was seen.
        static string[] ProtectedStatus()
        {
            if (!_colourSamplerTried) return null;
            if (_colourSampler == null) return new[] { "Protected fallback unavailable: " + _colourSamplerStatus };
            var colours = new StringBuilder("ring " + (_layoutPoints + 1) / 2 + "/" + _layoutPoints + " cw from top-left:");
            for (int p = 0; p < _layoutPoints; p += 2)
            {
                colours.Append(' ');
                for (int c = 0; c < 3; c++)
                    colours.Append(Clamp((int)Math.Round(LinearToSrgb(_pointLinear[p * 3 + c]) * 255.0), 0, 255).ToString("X2"));
            }
            return new[]
            {
                "Protected fallback: " + _colourSamplerStatus,
                "sampler frames " + _protectedFrames + " · episodes " + _protectedEpisodes + " · last pass "
                    + _lastPassMs.ToString("F0", CultureInfo.InvariantCulture) + "ms · failed rounds " + _failedRounds
                    + (_protectedActive ? " · active" : ""),
                colours.ToString(),
            };
        }

        /// Replaces the tail of the bounded panel report with the fallback's lines.
        static string MergePanel(string panel, string[] extra)
        {
            if (extra == null || extra.Length == 0 || panel == null) return panel;
            string[] report = panel.Split('\n');
            int keep = Math.Max(0, Math.Min(report.Length, CaptureMeasurement.PanelLines - extra.Length));
            var text = new StringBuilder();
            for (int i = 0; i < keep; i++) text.Append(report[i]).Append('\n');
            for (int i = 0; i < extra.Length; i++)
            {
                if (i > 0) text.Append('\n');
                text.Append(extra[i].Length <= CaptureMeasurement.PanelColumns
                    ? extra[i] : extra[i].Substring(0, CaptureMeasurement.PanelColumns - 1) + "…");
            }
            return text.ToString();
        }
#endif
    }
}
