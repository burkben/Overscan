using System;
using System.Collections.Generic;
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
    /// When the room has no light along the bottom edge (see
    /// ZoneMap.NeedsBottom), the ring's bottom points are not read at all, so
    /// each frame takes fewer reads. Those frames are published without a
    /// bottom edge, and the mapping leaves it out.
    ///
    /// A sampled frame counts as a picture for the menu's capture status, so
    /// "No picture" is shown only when neither source is giving one.
    ///
    /// While the sampler's readings report low input lag (taken to be Game
    /// Mode), each slot is given at least ColourSampler.LowInputLagSettleMs
    /// before it is read: with Game Mode on, the lights flickered at the settle
    /// time the TV reports. Otherwise the TV's own settle time is kept.
    ///
    /// A point is not one fixed block. Each visit reads the next of
    /// JitterSpots spots spread over the stretch of edge the point stands for,
    /// and the point's colour is the median of the reads it holds, one per
    /// spot. A fixed block that happened to sit on a small bright detail (a
    /// rating badge in a menu, public issue 6) gave that detail's colour to a
    /// fifth of an edge; now it is one read in four and the median drops it.
    /// The number of reads per frame is unchanged.
    ///
    /// The median alone would follow a change only after about three visits.
    /// So each read is compared with the last one at the same spot, which on
    /// a still picture is identical however detailed the picture is. When
    /// half or more of a frame's compared reads differ sharply the picture
    /// has changed, and every point falls back to its latest read alone. A
    /// slow drift is followed about two visits late.
    ///
    /// While the picture keeps changing, a point stays at the spot it read
    /// last. Moving on while every point showed its latest read alone turned
    /// the detail between spots into flicker: scrolling a page of thumbnails
    /// flashed the lights (public issue 6, on 1.2.10). A moving picture is
    /// therefore read as it was before the spots, one fixed block per point.
    /// Once the reads at those blocks have agreed for QuietFrames frames,
    /// every other visit reads one of the point's other spots again, without
    /// using it yet. When all are read and the picture has still not changed,
    /// the points go back to the median of their spots. A point's one spot
    /// and its median can differ in colour, so that return is a fade over
    /// BlendFrames frames; made at once, it showed as the lights dimming a
    /// couple of seconds after a film came to rest (2022 Frame, test build).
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
        /// Spots each point is read at in turn; its colour is the median of them.
        const int JitterSpots = 4;
        /// How far in from the insets the spots reach, as a share of the picture.
        const double TopBottomDepth = 0.12, SideDepth = 0.10;
        /// Where each spot sits in its point's cell: along the edge (-0.5..0.5 of
        /// the spacing between points) and inward (0..1 of the depth). No two
        /// share a row or a column.
        static readonly double[] JitterAlong = { -0.375, 0.125, -0.125, 0.375 };
        static readonly double[] JitterInward = { 0.125, 0.625, 0.875, 0.375 };
        /// Frames in a row without a change before a moving picture's other spots are read again.
        const int QuietFrames = 8;
        /// Frames over which the points fade from their one spot back to the median: about two seconds.
        const int BlendFrames = 24;
        /// Spots: each visit reads the next spot and a point is the median of them.
        /// Held: the picture is changing and each point keeps to one spot.
        /// Refilling: it has stopped, and the other spots are being read again.
        const int Spots = 0, Held = 1, Refilling = 2;
        const int RoundFailuresBeforeRest = 24, RestSeconds = 30;

        static ColourSampler _colourSampler;
        static bool _colourSamplerTried, _protectedActive;
        /// True once RunSamplerOnly has started: the sampler is the only source.
        static bool _samplerOnly;
        static string _colourSamplerStatus = "";
        static int _nextRound, _roundFailures;
        static long _restUntil, _protectedFrames, _protectedEpisodes, _failedRounds;
        static double _lastPassMs;
        /// Whether low input lag was last logged as on; each switch is logged once.
        static bool _lowInputLagLogged;

        static int _layoutZones, _layoutPoints;
        static bool _layoutBottom = true;
        /// Whether the room needs the bottom edge of an h x v capture; set by Run.
        static Func<int, int, bool> _needsBottom = (h, v) => true;
        /// Block positions, JitterSpots per point: index point * JitterSpots + spot.
        static int[] _pointX, _pointY;
        static int[] _zoneBefore, _zoneAfter;
        /// _pointLinear is each point's colour: the median of its spots in use.
        static double[] _zoneWeight, _pointLinear;
        static bool[] _pointValid;
        /// The last read at every spot, kept to tell a changed picture from a
        /// detailed one, and whether that read counts toward the point's colour.
        static double[] _spotLinear;
        static bool[] _spotRead, _spotUsed;
        /// Per point: the spot the next visit reads, the one being read, and the last one read.
        static int[] _pointNext, _pointSpot, _pointLatest;
        /// The spot each point keeps to while the picture changes, and whether
        /// its next visit while refilling reads that spot or another.
        static int[] _pointHeld;
        static bool[] _pointRefill;
        static int _spotMode, _quietFrames;
        /// Each point's colour when the points went back to the median, and how
        /// far the fade from it has got: 0 is that colour, 1 the median alone.
        static double[] _pointFrom;
        static double _blend = 1;
        static long _heldFrames;

        /// <summary>
        /// Publishes sampler frames for a while. True when the caller should go
        /// straight back to one full-frame attempt; false when this TV cannot
        /// follow a protected picture and the normal backoff applies.
        /// </summary>
        static bool FollowProtectedPicture(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> shouldCapture, int hc, int vc, byte[] packet,
            CaptureHealth status = null)
        {
            if (!_running || token.IsCancellationRequested || !shouldCapture()) return true;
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
                bool bottom = _needsBottom(hc, vc);
                // Layout rebuilds the ring for the new value.
                if (bottom != _layoutBottom)
                    log("Sampler", bottom ? "measuring the bottom edge" : "no light along the bottom edge; not measuring it");
                Layout(sampler, hc, vc, bottom);
                if (!_protectedActive)
                {
                    // Never carry colours over from an earlier protected stream.
                    _protectedActive = true;
                    _protectedEpisodes++;
                    _nextRound = 0;
                    ForgetReads();
                }
                int slots = Math.Min(sampler.Slots, 4);
                int rounds = (_layoutPoints + slots - 1) / slots;
                while (_running && !token.IsCancellationRequested && shouldCapture())
                {
                    // The room was read or changed: go round again with the new ring.
                    if (_needsBottom(hc, vc) != _layoutBottom) break;
                    long started = Stopwatch.GetTimestamp();
                    // Read every point before the first frame; afterwards refresh half the ring per frame.
                    int pass = AllPointsValid() ? Math.Max(1, rounds / 2) : rounds;
                    int compared = 0, changed = 0;
                    for (int n = 0; n < pass; n++)
                    {
                        int round = _nextRound;
                        _nextRound = (round + 1) % rounds;
                        bool failed = false;
                        // Slots in one round read points from opposite sides of the ring.
                        for (int slot = 0; slot < slots; slot++)
                        {
                            if (!_running || token.IsCancellationRequested || !shouldCapture()) return true;
                            int point = round + slot * rounds;
                            if (point >= _layoutPoints) continue;
                            int spot = NextSpot(point);
                            _pointSpot[point] = spot;
                            int at = point * JitterSpots + spot;
                            if (sampler.Set(slot, _pointX[at], _pointY[at]) != 0) failed = true;
                        }
                        if (token.WaitHandle.WaitOne(sampler.SettleMs)) return true;
                        for (int slot = 0; slot < slots; slot++)
                        {
                            if (!_running || token.IsCancellationRequested || !shouldCapture()) return true;
                            int point = round + slot * rounds;
                            if (point >= _layoutPoints) continue;
                            if (sampler.Get(slot, out int r, out int g, out int b) != 0) { failed = true; continue; }
                            StoreRead(point, Colour.SrgbToLinear((byte)r), Colour.SrgbToLinear((byte)g),
                                Colour.SrgbToLinear((byte)b), ref compared, ref changed);
                        }
                        if ((sampler.LowInputLag != 0) != _lowInputLagLogged)
                        {
                            _lowInputLagLogged = sampler.LowInputLag != 0;
                            log("Sampler", (_lowInputLagLogged ? "low input lag (Game Mode) reported (" + sampler.LowInputLag + ")"
                                : "low input lag no longer reported") + "; waiting " + sampler.SettleMs + " ms per read");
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
                    FollowChange(compared, changed);
                    if (_spotMode != Spots) _heldFrames++;
                    long returned = Stopwatch.GetTimestamp();
                    _lastPassMs = (returned - started) * 1000.0 / Stopwatch.Frequency;
                    if (AllPointsValid())
                    {
                        byte[] raw = BuildSampledFrame(packet);
                        if (token.IsCancellationRequested || !_running || !shouldCapture()) return true;
                        bool published = publish(hc, vc, packet, null, raw, started / (double)Stopwatch.Frequency,
                            returned / (double)Stopwatch.Frequency, _layoutBottom);
                        if (published)
                        {
                            _protectedFrames++;
                            LastSource = sampler.SourceLabel;
                        }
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
        static void RunSamplerOnly(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> shouldCapture, CaptureHealth status, Func<bool> selected = null)
        {
            _samplerOnly = true;
            // A service started at boot reached the sampler before the TV was
            // ready and ended inside it. Wait until the menu opens or sync is
            // requested, by which time the TV is up. Loading on the menu lets it
            // say before the first Start when this TV has no usable sampler.
            if (!_colourSamplerTried)
            {
                bool waited = false;
                while (_running && !token.IsCancellationRequested && !shouldCapture() && !_menuOpened)
                {
                    if (!waited) { waited = true; log("Sampler", "color sampler deferred until the menu opens or sync is on"); }
                    status?.Paused();
                    token.WaitHandle.WaitOne(250);
                }
                if (!_running || token.IsCancellationRequested) return;
            }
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
            bool Selected() => selected == null || selected();
            while (_running && !token.IsCancellationRequested && Selected())
            {
                if (!shouldCapture())
                {
                    LastSource = null;
                    status?.Paused();
                    _protectedActive = false;
                    token.WaitHandle.WaitOne(100);
                    continue;
                }
                // FollowProtectedPicture hands back control every RetryFullFrameMs;
                // with no full-frame path there is nothing to retry, so just go again.
                if (FollowProtectedPicture(publish, log, token, () => Selected() && shouldCapture(), hc, vc, packet, status)) continue;
                if (_colourSampler == null) { status?.MarkUnavailable(); return; }
                // Resting after repeated failed rounds, or the sampler was not ready yet.
                // A stop during the wait is not a capture fault.
                if (_running && !token.IsCancellationRequested)
                    status?.Attempt(false, false, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                token.WaitHandle.WaitOne(1000);
            }
        }

        /// <summary>
        /// One line for Technical details → Timings: why the sampler is used,
        /// what the TV reports for it (slots, block size, settle time) and the
        /// ring in use. Empty until the sampler has been tried.
        /// </summary>
        internal static string SamplerReport
        {
            get
            {
                if (!_colourSamplerTried) return "";
                if (_colourSampler == null) return "Color sampler not in use: " + _colourSamplerStatus;
                string text = "Color sampler (" + (_samplerOnly ? "no full-frame capture" : _usingAlternative ? "alternative video fallback" : "copy-protected picture") + "): "
                    + _colourSamplerStatus;
                if (_pointX != null)
                {
                    text += "; " + _layoutPoints + " points, " + JitterSpots + " spots each"
                        + (_layoutBottom ? "" : ", bottom edge not read");
                    long held = _heldFrames, frames = _protectedFrames;
                    if (held > 0 && frames > 0)
                        text += "; one spot each while the picture moves (" + Math.Min(100, held * 100 / frames) + "% of frames)";
                }
                ColourSampler sampler = _colourSampler;
                if (sampler != null && sampler.LowInputLag != 0)
                    text += "; Game Mode (low input lag " + sampler.LowInputLag + "), waiting " + sampler.SettleMs + " ms per read";
                return text;
            }
        }

        static bool AllPointsValid()
        {
            foreach (bool valid in _pointValid) if (!valid) return false;
            return true;
        }

        /// Starts every point again: no reads held, and the spots taken from the
        /// first. Neighbouring points start on different spots, so they do not
        /// all move the same way at once.
        static void ForgetReads()
        {
            Array.Clear(_pointValid, 0, _pointValid.Length);
            Array.Clear(_spotRead, 0, _spotRead.Length);
            Array.Clear(_spotUsed, 0, _spotUsed.Length);
            for (int point = 0; point < _pointNext.Length; point++)
            {
                _pointNext[point] = point % JitterSpots;
                _pointLatest[point] = -1;
                _pointHeld[point] = -1;
            }
            _spotMode = Spots;
            _quietFrames = 0;
            _blend = 1;
        }

        /// The spot this visit to <paramref name="point"/> reads.
        static int NextSpot(int point)
        {
            int held = _pointHeld[point];
            if (_spotMode == Spots || held < 0)
            {
                int spot = _pointNext[point];
                _pointNext[point] = (spot + 1) % JitterSpots;
                return spot;
            }
            if (_spotMode == Held) return held;
            // Refilling: the held spot and a spot not read since the picture
            // moved take turns, so the held one can still tell a new change.
            _pointRefill[point] = !_pointRefill[point];
            if (_pointRefill[point])
                for (int n = 1; n < JitterSpots; n++)
                {
                    int other = (held + n) % JitterSpots;
                    if (!_spotRead[point * JitterSpots + other]) return other;
                }
            return held;
        }

        /// After a frame's reads, of which <paramref name="compared"/> could be
        /// set against an earlier read at the same spot and <paramref name="changed"/>
        /// differed sharply: decides how the next frames are read.
        static void FollowChange(int compared, int changed)
        {
            if (_spotMode == Spots)
            {
                // The picture changed under at least half of the reads that could
                // tell: follow it at once instead of waiting for the medians.
                if (compared >= 2 && changed * 2 >= compared) HoldSpots();
                else if (_blend < 1) _blend = Math.Min(1, _blend + 1.0 / BlendFrames);
                return;
            }
            // One odd read in a frame is not the picture moving.
            if (changed > 0 && changed * 4 >= compared)
            {
                if (_spotMode == Refilling) HoldSpots();
                _quietFrames = 0;
                return;
            }
            if (compared == 0) return;
            if (_spotMode == Held)
            {
                if (++_quietFrames < QuietFrames) return;
                _spotMode = Refilling;
                for (int point = 0; point < _layoutPoints; point++) _pointRefill[point] = point % 2 == 0;
                return;
            }
            for (int at = 0; at < _layoutPoints * JitterSpots; at++) if (!_spotRead[at]) return;
            // Every spot has been read since the picture last changed.
            _spotMode = Spots;
            Array.Copy(_pointLinear, _pointFrom, _pointLinear.Length);
            _blend = 0;
            for (int point = 0; point < _layoutPoints; point++)
            {
                for (int spot = 0; spot < JitterSpots; spot++) _spotUsed[point * JitterSpots + spot] = true;
                _pointNext[point] = (_pointHeld[point] + 1) % JitterSpots;
                CombineSpots(point);
            }
        }

        /// Keeps one read of <paramref name="point"/> at the spot it was pointed
        /// at and works out the point's colour again. When that spot was read
        /// before, the two reads are compared: <paramref name="compared"/> counts
        /// the pair and <paramref name="changed"/> a sharp difference.
        static void StoreRead(int point, double r, double g, double b, ref int compared, ref int changed)
        {
            int spot = _pointSpot[point], at = point * JitterSpots + spot, i = at * 3;
            if (_spotRead[at])
            {
                compared++;
                double delta = Math.Max(Math.Abs(LinearToSrgb(r) - LinearToSrgb(_spotLinear[i])),
                    Math.Max(Math.Abs(LinearToSrgb(g) - LinearToSrgb(_spotLinear[i + 1])),
                        Math.Abs(LinearToSrgb(b) - LinearToSrgb(_spotLinear[i + 2]))));
                if (delta >= Config.SceneCutThreshold) changed++;
            }
            _spotLinear[i] = r; _spotLinear[i + 1] = g; _spotLinear[i + 2] = b;
            _spotRead[at] = true;
            // A spot read again while refilling is not used until all of them are.
            bool used = _spotMode == Spots || spot == _pointHeld[point] || _pointHeld[point] < 0;
            _spotUsed[at] = used;
            if (used) _pointLatest[point] = spot;
            _pointValid[point] = true;
            CombineSpots(point);
        }

        /// After a changed picture: every point's colour is its latest read
        /// alone, and it keeps to that spot. What the other spots last showed
        /// is of an earlier picture and is forgotten.
        static void HoldSpots()
        {
            _spotMode = Held;
            _quietFrames = 0;
            // A changed picture is followed at once, whatever fade was under way.
            _blend = 1;
            for (int point = 0; point < _layoutPoints; point++)
            {
                int held = _pointLatest[point];
                _pointHeld[point] = held;
                if (held < 0) continue;
                for (int spot = 0; spot < JitterSpots; spot++)
                {
                    int at = point * JitterSpots + spot;
                    _spotUsed[at] = spot == held;
                    if (spot != held) _spotRead[at] = false;
                }
                CombineSpots(point);
            }
        }

        /// The point's colour: per component, the median of its spots in use
        /// (the mean of the middle two when their number is even).
        static void CombineSpots(int point)
        {
            var values = new double[JitterSpots];
            for (int component = 0; component < 3; component++)
            {
                int count = 0;
                for (int spot = 0; spot < JitterSpots; spot++)
                {
                    int at = point * JitterSpots + spot;
                    if (_spotUsed[at]) values[count++] = _spotLinear[at * 3 + component];
                }
                if (count == 0) return;
                Array.Sort(values, 0, count);
                _pointLinear[point * 3 + component] = (values[(count - 1) / 2] + values[count / 2]) / 2;
            }
        }

        /// Zone centres in the published order (top L-R, right T-B, bottom R-L,
        /// left B-T), a ring of sample points on some of them, and for every
        /// zone the two ring points it lies between. Without
        /// <paramref name="bottom"/>, the points that fall on bottom zones are
        /// left out of the ring; the others keep their places.
        ///
        /// Each point gets JitterSpots block positions. They spread along its
        /// edge over the spacing between points, and inward from the inset by up
        /// to TopBottomDepth or SideDepth, so no spot is nearer the screen's
        /// edge than the single block used to be.
        static void Layout(ColourSampler sampler, int hc, int vc, bool bottom = true)
        {
            int zones = (hc + vc) * 2;
            if (_pointX != null && _layoutZones == zones && _layoutBottom == bottom) return;
            int bottomFrom = hc + vc, bottomTo = 2 * hc + vc;
            int ring = Math.Min(SamplePoints, zones);
            var kept = new List<int>();
            for (int p = 0; p < ring; p++)
            {
                int at = (int)((p + 0.5) * zones / ring);
                if (bottom || at < bottomFrom || at >= bottomTo) kept.Add(at);
            }
            int points = kept.Count;
            var u = new double[zones];
            var v = new double[zones];
            double span = 1 - 2 * TopBottomInset;
            int zone = 0;
            for (int i = 0; i < hc; i++, zone++) { u[zone] = (i + 0.5) / hc; v[zone] = TopBottomInset; }
            for (int i = 0; i < vc; i++, zone++) { u[zone] = 1 - SideInset; v[zone] = TopBottomInset + (i + 0.5) / vc * span; }
            for (int i = 0; i < hc; i++, zone++) { u[zone] = 1 - (i + 0.5) / hc; v[zone] = 1 - TopBottomInset; }
            for (int i = 0; i < vc; i++, zone++) { u[zone] = SideInset; v[zone] = 1 - TopBottomInset - (i + 0.5) / vc * span; }

            var pointZone = new int[points];
            var pointX = new int[points * JitterSpots];
            var pointY = new int[points * JitterSpots];
            // The spacing between ring points, as a share of the width and of the height.
            double cellU = (double)zones / ring / Math.Max(1, hc), cellV = (double)zones / ring / Math.Max(1, vc) * span;
            for (int p = 0; p < points; p++)
            {
                int at = kept[p];
                pointZone[p] = at;
                bool top = at < hc, right = !top && at < bottomFrom, low = !top && !right && at < bottomTo;
                for (int spot = 0; spot < JitterSpots; spot++)
                {
                    double along = JitterAlong[spot], inward = JitterInward[spot], su, sv;
                    if (top || low)
                    {
                        su = Clamp(u[at] + along * cellU, SideInset, 1 - SideInset);
                        sv = top ? TopBottomInset + inward * TopBottomDepth : 1 - TopBottomInset - inward * TopBottomDepth;
                    }
                    else
                    {
                        su = right ? 1 - SideInset - inward * SideDepth : SideInset + inward * SideDepth;
                        sv = Clamp(v[at] + along * cellV, TopBottomInset, 1 - TopBottomInset);
                    }
                    pointX[p * JitterSpots + spot] = Clamp((int)(su * sampler.FullWidth) - sampler.BlockWidth / 2, 0,
                        Math.Max(0, sampler.FullWidth - sampler.BlockWidth));
                    pointY[p * JitterSpots + spot] = Clamp((int)(sv * sampler.FullHeight) - sampler.BlockHeight / 2, 0,
                        Math.Max(0, sampler.FullHeight - sampler.BlockHeight));
                }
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
                // Never blend across the skipped bottom: the right side keeps its
                // lowest point and the left side its own.
                if (!bottom && pointZone[a] < bottomFrom && pointZone[b] >= bottomTo)
                    weight[zone] = zone < bottomFrom ? 0 : 1;
            }
            // Unmeasured bottom zones copy the top zone above them. No light reads
            // them; this only keeps the shared smoothing's scene-cut statistics
            // from seeing them frozen.
            if (!bottom)
                for (int i = 0; i < hc; i++)
                {
                    int below = bottomFrom + i, above = hc - 1 - i;   // bottom runs right to left
                    before[below] = before[above]; after[below] = after[above]; weight[below] = weight[above];
                }

            _pointX = pointX; _pointY = pointY; _zoneBefore = before; _zoneAfter = after; _zoneWeight = weight;
            _pointLinear = new double[points * 3];
            _pointFrom = new double[points * 3];
            _pointValid = new bool[points];
            _spotLinear = new double[points * JitterSpots * 3];
            _spotRead = new bool[points * JitterSpots];
            _spotUsed = new bool[points * JitterSpots];
            _pointNext = new int[points];
            _pointSpot = new int[points];
            _pointLatest = new int[points];
            _pointHeld = new int[points];
            _pointRefill = new bool[points];
            ForgetReads();
            _layoutPoints = points;
            _layoutZones = zones;
            _layoutBottom = bottom;
            // The ring changed size: start its rounds again from the first.
            _nextRound = 0;
        }

        /// Interpolates the ring in linear light, then the same gamut mapping,
        /// temporal smoothing and raw copy as a captured frame.
        static byte[] BuildSampledFrame(byte[] packet)
        {
            var targets = new double[_layoutZones * 3];
            // While the points fade back to their medians, a frame shows the mix.
            double[] points = _pointLinear;
            if (_blend < 1)
            {
                points = new double[_pointLinear.Length];
                for (int i = 0; i < points.Length; i++) points[i] = _pointFrom[i] + (_pointLinear[i] - _pointFrom[i]) * _blend;
            }
            for (int zone = 0; zone < _layoutZones; zone++)
            {
                int a = _zoneBefore[zone] * 3, b = _zoneAfter[zone] * 3;
                double w = _zoneWeight[zone];
                LinearRgb colour = HueGamut.Map(new LinearRgb(
                    points[a] + (points[b] - points[a]) * w,
                    points[a + 1] + (points[b + 1] - points[a + 1]) * w,
                    points[a + 2] + (points[b + 2] - points[a + 2]) * w));
                targets[zone * 3] = colour.R;
                targets[zone * 3 + 1] = colour.G;
                targets[zone * 3 + 2] = colour.B;
            }
            GuardStillPicture(targets, null);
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
