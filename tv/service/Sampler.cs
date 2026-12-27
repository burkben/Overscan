using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>
    /// Continuous ambilight edge sampler.
    ///
    /// The probe (Capture.cs) established the capture path on this TV:
    ///   /usr/lib/libsec-video-capture.so.0
    ///   int secvideo_api_capture_screen(int w, int h, Info_t *info)  -> 0 on success
    ///   Info_t { ySize, uvSize, width, height, *pImageY, *pImageUV, colorFormat, _, mode }
    ///   colorFormat 0 = YUV420, chroma is NV12 (interleaved UV), verified two ways.
    /// It works for built-in apps and for HDCP-protected HDMI sources alike.
    ///
    /// This class is the production path. Differences from the probe:
    ///   - runs continuously instead of one sweep a minute;
    ///   - bulk-copies the planes once per frame instead of marshalling per pixel;
    ///   - reads only border regions, not the whole buffer;
    ///   - detects letterbox bars and samples inside them, so bars do not wash the
    ///     colours to black;
    ///   - publishes sRGB triples directly to the local Hue sender's mailbox,
    ///     ordered top L-R, right T-B, bottom R-L, left B-T;
    ///   - tells the mapping to leave the bottom edge out when the room has no
    ///     light along it (see CaptureUsesBottom), so subtitles and other
    ///     bottom-of-picture detail do not reach lights that sit elsewhere.
    /// </summary>
    static partial class Sampler
    {
        [DllImport("libdl.so.2")] static extern IntPtr dlopen(string filename, int flags);
        [DllImport("libdl.so.2")] static extern IntPtr dlsym(IntPtr handle, string symbol);
        const int RTLD_NOW = 2;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int CaptureScreenFunc(int w, int h, IntPtr info);

        static readonly string[] LibPaths =
        {
            "/usr/lib/libsec-video-capture.so.0",
            "/usr/lib/libsec-video-capture.so.0.1.0",
        };

        static volatile bool _running;
        static double[] _smoothedZones;
        static double[] _previousTargets;
        static DateTime _lastSmoothAt;
        static DateTime _fastSmoothUntil;
        // Holds brief wrong readings of a still picture back from both sources.
        static readonly StillPictureGuard _stillPicture = new StillPictureGuard();
        static ColourPalette[] _stillPalettes;
        static Func<double> _frameClock = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        public static void Stop() => _running = false;

        // Set once the menu has been opened since the service started: the TV is
        // up, so the color sampler may be loaded before sync is on.
        static volatile bool _menuOpened;
        public static void MenuOpened() => _menuOpened = true;

        // Written by the capture thread, read when the menu asks for its report.
        static volatile bool _captureBottom = true, _capturePublished;
        private static long _longestCaptureTicks;
        internal static string LongestCaptureReport
        {
            get
            {
                long ticks = Interlocked.Read(ref _longestCaptureTicks);
                return ticks == 0 ? "" : "Longest screen capture call: "
                    + Math.Round(ticks * 1000.0 / Stopwatch.Frequency) + " ms";
            }
        }

        /// <summary>
        /// Whether lights may draw on the bottom edge of a full captured frame.
        /// The frame always contains that edge, but when the room has no light
        /// along it the frame is published as having none, and the mapping then
        /// leaves it out exactly as it does for a colour-sampler frame. A strip
        /// up the sides and across the top then follows the lowest side zones
        /// at its ends instead of mixing in the bottom of the picture, where
        /// subtitles sit. Until a session has read the room, the bottom is used.
        /// </summary>
        internal static bool CaptureUsesBottom(int hCount, int vCount, Action<string, string> log)
        {
            bool bottom = _needsBottom(hCount, vCount);
            if (bottom != _captureBottom || !_capturePublished)
            {
                // Logged when the bottom is first left out, and on every later change.
                if (!bottom || _capturePublished)
                    log("Sampler", bottom ? "a light sits along the bottom edge; captured frames use it"
                        : "no light along the bottom edge; captured frames leave it out");
                _captureBottom = bottom;
                _capturePublished = true;
            }
            return bottom;
        }

        /// <summary>
        /// One line for Technical details → Timings once a captured frame has
        /// been published. Empty before that and on a TV whose only source is
        /// the colour sampler, which reports its own ring.
        /// </summary>
        internal static string CaptureEdgeReport
        {
            get
            {
                return !_capturePublished ? ""
                    : _captureBottom ? "Screen capture: bottom edge in use"
                    : "Screen capture: bottom edge left out; no light sits along it";
            }
        }

        /// <summary>
        /// One line for Technical details → Timings once a flash away from a
        /// still picture has been kept from the lights. Empty until then.
        /// </summary>
        internal static string StillPictureReport
        {
            get
            {
                long flashes = _stillPicture.Flashes;
                return flashes == 0 ? "" : "Still picture: " + flashes + (flashes == 1 ? " brief flash" : " brief flashes")
                    + " kept from the lights (" + _stillPicture.HeldFrames + " frames held)";
            }
        }

        /// <summary>
        /// Runs the still-picture guard on one frame's zone colours before
        /// they are smoothed. A held frame also gets the still picture's
        /// palettes, so Dominant color does not show the flash either.
        /// </summary>
        static void GuardStillPicture(double[] targets, ColourPalette[] palettes)
        {
            if (!_stillPicture.Filter(targets, _frameClock())) { _stillPalettes = palettes; return; }
            if (palettes != null && _stillPalettes != null && _stillPalettes.Length == palettes.Length)
                Array.Copy(_stillPalettes, palettes, palettes.Length);
        }

        /// <param name="publish">Takes the frame and whether lights may draw on its
        /// bottom edge. The colour sampler does not measure an unused bottom;
        /// screen capture always measures it and only marks it unused.</param>
        /// <param name="needsBottom">Whether the room has a light along the bottom
        /// edge of an hCount x vCount capture. Null means always.</param>
        public static void Run(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish, Action<string, string> log,
                               CancellationToken token, Func<bool> shouldCapture, Func<bool> gatherPalette,
                               CaptureHealth status = null, Func<int, int, bool> needsBottom = null, Func<bool> panelPaused = null,
                               Func<bool> alternativeEnabled = null)
        {
            _running = true;
            LastSource = null;
            _samplerOnly = false;
            _usingAlternative = false;
            _needsBottom = needsBottom ?? ((hCount, vCount) => true);
            _captureBottom = true; _capturePublished = false;
            Interlocked.Exchange(ref _longestCaptureTicks, 0);

            // A background service launch alone must not load video libraries.
            while (_running && !token.IsCancellationRequested && !_menuOpened && !shouldCapture())
                token.WaitHandle.WaitOne(250);
            if (!_running || token.IsCancellationRequested) return;

            IntPtr lib = IntPtr.Zero;
            string usedPath = null;
            foreach (var p in LibPaths)
            {
                lib = dlopen(p, RTLD_NOW);
                if (lib != IntPtr.Zero) { usedPath = p; break; }
            }
            IntPtr fn = lib == IntPtr.Zero ? IntPtr.Zero : dlsym(lib, "secvideo_api_capture_screen");
            ScreenCaptureMissing = fn == IntPtr.Zero;
            if (fn == IntPtr.Zero)
            {
                log("Sampler", lib == IntPtr.Zero ? "FAIL: libsec-video-capture not loadable"
                    : "FAIL: secvideo_api_capture_screen not exported");
                RunWithoutScreenCapture(publish, log, token, shouldCapture, panelPaused, gatherPalette,
                    status, alternativeEnabled ?? (() => false));
                return;
            }
            string screenSource = "standard screen capture (" + System.IO.Path.GetFileName(usedPath) + ")";
            var capture = (CaptureScreenFunc)Marshal.GetDelegateForFunctionPointer(fn, typeof(CaptureScreenFunc));

            // The resolution sweep showed capture cost is fixed, not per-pixel, so the
            // only remaining lever is a different entry point. video_only may skip the
            // graphics-plane composite and return sooner. Alternate between the two and
            // compare, rather than assuming.
            CaptureScreenFunc captureVideoOnly = null;
            IntPtr fnVo = dlsym(lib, "secvideo_api_capture_screen_video_only");
            if (fnVo != IntPtr.Zero)
                captureVideoOnly = (CaptureScreenFunc)Marshal.GetDelegateForFunctionPointer(fnVo, typeof(CaptureScreenFunc));
            // "geometry=" is emitted only by builds from 5.7.0 onward. PLAN section 2
            // warns that timestamps do not tell you which build is running; a field
            // the previous build cannot produce does.
            string geometry = Config.ResolutionSweepFrames > 0
                ? $"sweeping/{Config.ResolutionSweepFrames}f"
                : $"pinned {Config.ResolutionSweepWidths[0]}x{Config.ResolutionSweepHeights[0]}";
            log("Sampler", $"using {usedPath} video_only={(captureVideoOnly != null ? "yes" : "no")} " +
                           $"geometry={geometry}");

            double voMs = 0, scrMs = 0; long voN = 0, scrN = 0;
            long voFail = 0;

            // Resolution sweep: is the 65ms capture cost per-pixel or fixed? Rotating
            // the requested geometry answers it in one run. Buffers are sized for the
            // largest candidate and reused.
            int[] sweepW = Config.ResolutionSweepWidths;
            int[] sweepH = Config.ResolutionSweepHeights;
            int sweepIdx = 0;
            var sweepMs = new double[sweepW.Length];
            var sweepN = new long[sweepW.Length];

            int maxW = 0, maxH = 0;
            for (int i = 0; i < sweepW.Length; i++)
            { if (sweepW[i] > maxW) maxW = sweepW[i]; if (sweepH[i] > maxH) maxH = sweepH[i]; }

            int w = sweepW[0], h = sweepH[0];
            int ySize = maxW * maxH, uvSize = maxW * maxH / 2;

            IntPtr yPtr = IntPtr.Zero, uvPtr = IntPtr.Zero, info = IntPtr.Zero;
            var health = new CaptureResultGate();
            long beginning = Stopwatch.GetTimestamp(), lastReport = beginning;
            long busyTicks = 0, copyTicks = 0, analyseTicks = 0, publishTicks = 0;
#if CAPTURE_MEASUREMENT
            // Opt-in diagnostic build. Observes the loop below; never changes
            // which call is made, its arguments, pacing or what is published.
            var measure = new CaptureMeasurement(beginning);
            ReportMeasurement(measure, log, beginning);
#endif
            int refusals = 0;

            try
            {
                // Each successful allocation is covered even if a later one fails.
                yPtr = Marshal.AllocHGlobal(ySize);
                uvPtr = Marshal.AllocHGlobal(uvSize);
                info = Marshal.AllocHGlobal(23 * 4);
                var y = new byte[ySize];
                var uv = new byte[uvSize];
                int hc = Config.HorizontalZones, vc = Config.VerticalZones;
                var packet = new byte[(hc + vc) * 2 * 3];
                ResetTemporalState((hc + vc) * 2);
                var frameClock = new Stopwatch();
                var stageClock = new Stopwatch();

                while (_running && !token.IsCancellationRequested)
                {
                    if (!shouldCapture())
                    {
                        refusals = 0;
                        _protectedActive = false;
                        _stillPicture.Restart();
                        _contentArea.Restart();
                        LastSource = null;
                        status?.Paused();
#if CAPTURE_MEASUREMENT
                        // Paused time ends the active window instead of diluting it.
                        if (measure.Active && measure.Pause(Stopwatch.GetTimestamp()))
                            ReportMeasurement(measure, log, Stopwatch.GetTimestamp());
#endif
                        token.WaitHandle.WaitOne(100);
                        continue;
                    }
                    frameClock.Restart();
                    if (Config.ResolutionSweepFrames > 0 && health.Accepted > 0
                        && health.Accepted % Config.ResolutionSweepFrames == 0)
                    {
                        sweepIdx = (sweepIdx + 1) % sweepW.Length;
                        w = sweepW[sweepIdx]; h = sweepH[sweepIdx];
                    }
                    for (int i = 0; i < 23; i++) Marshal.WriteInt32(info, i * 4, 0);
                    Marshal.WriteInt32(info, 0, w * h);
                    Marshal.WriteInt32(info, 4, w * h / 2);
                    Marshal.WriteInt32(info, 8, w);
                    Marshal.WriteInt32(info, 12, h);
                    Marshal.WriteInt32(info, 16, yPtr.ToInt32());
                    Marshal.WriteInt32(info, 20, uvPtr.ToInt32());

                    bool useVo = captureVideoOnly != null && Config.CompareVideoOnly
                                 && (health.Accepted / Math.Max(1, Config.ResolutionSweepFrames)) % 2 == 1;
                    int ret;
                    long captureStarted = Stopwatch.GetTimestamp();
                    try { ret = useVo ? captureVideoOnly(w, h, info) : capture(w, h, info); }
                    catch (Exception ex) { log("Sampler", $"capture threw {ex.GetType().Name}"); break; }
                    long captureReturned = Stopwatch.GetTimestamp();
                    long callTicks = captureReturned - captureStarted;
                    if (callTicks > Interlocked.Read(ref _longestCaptureTicks))
                        Interlocked.Exchange(ref _longestCaptureTicks, callTicks);
                    // A screen transition may have occurred inside the native
                    // call. Discard the result before processing or falling back.
                    if (!_running || token.IsCancellationRequested || !shouldCapture()) continue;
                    if (useVo && ret != 0) voFail++;
                    int returnedWidth = Marshal.ReadInt32(info, 8), returnedHeight = Marshal.ReadInt32(info, 12);
                    int format = Marshal.ReadInt32(info, 24);
                    int top = 0, bot = 0, rawTop = 0, rawBot = 0;
                    long publishedBefore = health.Published;

                    bool accepted = health.Process(ret, returnedWidth, returnedHeight, format, w, h,
                        captureStarted, captureReturned, () =>
                        {
                            if (token.IsCancellationRequested || !_running) return false;
                            double captureMs = health.Milliseconds(captureReturned - captureStarted);
                            sweepMs[sweepIdx] += captureMs; sweepN[sweepIdx]++;
                            if (useVo) { voMs += captureMs; voN++; } else { scrMs += captureMs; scrN++; }

                            // Invalid metadata never reaches these copies or the mailbox.
                            stageClock.Restart();
                            Marshal.Copy(yPtr, y, 0, w * h);
                            Marshal.Copy(uvPtr, uv, 0, w * h / 2);
                            copyTicks += stageClock.ElapsedTicks;

                            stageClock.Restart();
                            rawTop = FindContentTopRaw(y, w, h);
                            rawBot = FindContentBottomRaw(y, w, h);
                            FindContentArea(y, w, h, out top, out bot);
                            ColourPalette[] palettes = gatherPalette() ? new ColourPalette[(hc + vc) * 2] : null;
                            byte[] raw = BuildFrame(y, uv, w, h, top, bot, hc, vc, packet, palettes);
                            analyseTicks += stageClock.ElapsedTicks;

                            if (token.IsCancellationRequested || !_running || !shouldCapture()) return false;
                            // The consumer owns a copy before returning. Call start is
                            // observable; the actual source presentation time is unknown.
                            stageClock.Restart();
                            bool published = publish(hc, vc, packet, palettes, raw,
                                captureStarted / (double)Stopwatch.Frequency,
                                captureReturned / (double)Stopwatch.Frequency, CaptureUsesBottom(hc, vc, log));
                            publishTicks += stageClock.ElapsedTicks;
                            if (published) LastSource = screenSource;
                            return published;
                        });
                    if (!accepted)
                    {
                        long rejected = health.NativeErrors + health.InvalidMetadata;
                        if (rejected % 50 == 1)
                            log("Sampler", $"capture rejected ret={ret} output={returnedWidth}x{returnedHeight} format={format} (rejected={rejected})");
                    }
                    // A stop during the call is not a capture fault.
                    if (_running && !token.IsCancellationRequested)
                        status?.Attempt(accepted, health.Published != publishedBefore, captureReturned / (double)Stopwatch.Frequency);
                    busyTicks += frameClock.ElapsedTicks;
#if CAPTURE_MEASUREMENT
                    long measureFrom = Stopwatch.GetTimestamp();
                    measure.Attempt(captureStarted, captureReturned, ret, returnedWidth, returnedHeight, format, accepted,
                        health.Published, copyTicks, analyseTicks, publishTicks, y, w, h);
#endif
                    long now = Stopwatch.GetTimestamp();
#if CAPTURE_MEASUREMENT
                    measure.Overhead(now - measureFrom);
#endif
                    // This report also runs during continuous invalid output.
                    if ((now - lastReport) / (double)Stopwatch.Frequency >= Config.StatsIntervalSec)
                    {
                        double samples = Math.Max(1, health.Accepted);
                        log("Stats", health.Describe(now, beginning)
                            + $" busy={health.Milliseconds(busyTicks) / Math.Max(1, health.Attempts):F3}ms/call"
                            + $" [copy={health.Milliseconds(copyTicks) / samples:F3} analyse={health.Milliseconds(analyseTicks) / samples:F3}"
                            + $" publish={health.Milliseconds(publishTicks) / samples:F3}]ms/accepted res={w}x{h}");
                        var costs = new StringBuilder();
                        for (int i = 0; i < sweepW.Length; i++)
                            if (sweepN[i] > 0) costs.Append($"{sweepW[i]}x{sweepH[i]}={sweepMs[i] / sweepN[i]:F3}ms ");
                        if (costs.Length > 0) log("CaptureCost", costs.ToString().Trim());
                        if (voN > 0 || scrN > 0)
                            log("EntryPoint", $"capture_screen={(scrN > 0 ? scrMs / scrN : 0):F3}ms/n={scrN} "
                                + $"video_only={(voN > 0 ? voMs / voN : 0):F3}ms/n={voN} voFail={voFail}");
                        if (accepted && (rawBot != bot || rawTop != top))
                            log("Letterbox", $"run-filter changed the result: raw=[{rawTop},{rawBot}) filtered=[{top},{bot}) "
                                + $"-> {RowProfile(y, w, h, Math.Min(rawBot, bot) - 4, Math.Max(rawBot, bot) + 4)}");
#if CAPTURE_MEASUREMENT
                        ReportMeasurement(measure, log, now);
#endif
                        lastReport = now;
                    }

                    // Copy-protected video: the full-frame call is refused, so follow the
                    // picture through the TV's own colour sampler until it is allowed again.
                    // Returning true means "ask for a full frame now", without the backoff.
                    if (ret != CopyProtected) { refusals = 0; _protectedActive = false; }
                    else if (++refusals >= RefusalsBeforeSampler
                             && FollowProtectedPicture(publish, log, token, shouldCapture, hc, vc, packet, status))
                        continue;

                    int remaining = health.DelayMs(_stillPicture.IsStill, (int)frameClock.ElapsedMilliseconds);
                    if (remaining > 0 && token.WaitHandle.WaitOne(remaining)) break;
                }
            }
            finally
            {
                if (yPtr != IntPtr.Zero) Marshal.FreeHGlobal(yPtr);
                if (uvPtr != IntPtr.Zero) Marshal.FreeHGlobal(uvPtr);
                if (info != IntPtr.Zero) Marshal.FreeHGlobal(info);
                log("Sampler", "stopped " + health.Describe(Stopwatch.GetTimestamp(), beginning));
#if CAPTURE_MEASUREMENT
                long ended = Stopwatch.GetTimestamp();
                measure.Pause(ended);
                ReportMeasurement(measure, log, ended);
#endif
            }
        }

#if CAPTURE_MEASUREMENT
        /// Runs at the statistics interval and when a window closes, never per frame.
        static void ReportMeasurement(CaptureMeasurement measure, Action<string, string> log, long now)
        {
            log(CaptureMeasurement.PanelKind, MergePanel(measure.Panel(now), ProtectedStatus()));
            measure.Detail(now, line => log(CaptureMeasurement.DetailKind, line));
        }
#endif

        /// First row from the top starting a run of lit rows. A single-row test is
        /// defeated by subtitles sitting inside the bottom bar, which is exactly what
        /// was observed: the detected content area jumped between 268 and 298 rows
        /// frame to frame. Requiring a run ignores isolated bright bands.
        static int FindContentTop(byte[] y, int w, int h)
        {
            int run = 0;
            for (int row = 0; row < h / 2; row++)
            {
                if (RowMean(y, w, row) > Config.LetterboxLumaThreshold)
                {
                    if (++run >= Config.LetterboxRunRows) return row - run + 1;
                }
                else run = 0;
            }
            return 0;
        }

        /// One past the last row from the bottom ending a run of lit rows.
        static int FindContentBottom(byte[] y, int w, int h)
        {
            int run = 0;
            for (int row = h - 1; row > h / 2; row--)
            {
                if (RowMean(y, w, row) > Config.LetterboxLumaThreshold)
                {
                    if (++run >= Config.LetterboxRunRows) return row + run;
                }
                else run = 0;
            }
            return h;
        }


        /// Luma from which a point in the first or last rows of picture is clearly
        /// brighter than a bar. An edge is sharp when at least half of those rows'
        /// points are: picture across the width, not a fade into black, and not a
        /// logo or a line of text on black.
        const int SharpEdgeLuma = 24;
        static readonly ContentAreaHold _contentArea = new ContentAreaHold();

        /// <summary>
        /// The rows of picture between letterbox bars, held steady from frame
        /// to frame (see ContentAreaHold). A reading with no lit run on a side,
        /// or with almost no picture between the bars, changes nothing.
        /// </summary>
        static void FindContentArea(byte[] y, int w, int h, out int top, out int bottom)
        {
            top = FindContentTop(y, w, h);
            bottom = FindContentBottom(y, w, h);
            int run = Config.LetterboxRunRows;
            bool topSharp = false, bottomSharp = false;
            bool known = bottom - top >= h / 8 && EdgeLit(y, w, top, run, out topSharp) && EdgeLit(y, w, bottom - run, run, out bottomSharp);
            _contentArea.Apply(ref top, ref bottom, h, known, known && topSharp && bottomSharp, _frameClock());
        }

        /// Whether every one of <paramref name="rows"/> rows from <paramref name="from"/>
        /// is lit, and whether at least half of their points are clearly bright.
        static bool EdgeLit(byte[] y, int w, int from, int rows, out bool sharp)
        {
            int bright = 0, points = 0;
            sharp = false;
            for (int row = from; row < from + rows; row++)
            {
                if (RowMean(y, w, row) <= Config.LetterboxLumaThreshold) return false;
                // The same points RowMean reads.
                for (int column = 0, at = row * w; column < w; column += 8, points++)
                    if (y[at + column] >= SharpEdgeLuma) bright++;
            }
            sharp = points > 0 && bright * 2 >= points;
            return true;
        }

        /// Unfiltered single-row detection, kept so the run filter cannot mask whatever
        /// is actually lighting rows inside the bar.
        static int FindContentTopRaw(byte[] y, int w, int h)
        {
            for (int row = 0; row < h / 2; row++)
                if (RowMean(y, w, row) > Config.LetterboxLumaThreshold) return row;
            return 0;
        }

        static int FindContentBottomRaw(byte[] y, int w, int h)
        {
            for (int row = h - 1; row > h / 2; row--)
                if (RowMean(y, w, row) > Config.LetterboxLumaThreshold) return row + 1;
            return h;
        }

        /// Per-row mean luma across a row range, so we can see exactly which rows are
        /// lit and by how much rather than inferring a cause.
        static string RowProfile(byte[] y, int w, int h, int from, int to)
        {
            from = Math.Max(0, from); to = Math.Min(h, to);
            var sb = new StringBuilder();
            sb.Append($"rows {from}..{to - 1}: ");
            for (int row = from; row < to; row++) sb.Append(RowMean(y, w, row)).Append(' ');
            return sb.ToString().Trim();
        }
        static int RowMean(byte[] y, int w, int row)
        {
            long sum = 0;
            int n = 0;
            int b = row * w;
            for (int c = 0; c < w; c += 8) { sum += y[b + c]; n++; }
            return n == 0 ? 0 : (int)(sum / n);
        }

        static byte[] BuildFrame(byte[] y, byte[] uv, int w, int h,
                                int contentTop, int contentBottom,
                                int hc, int vc, byte[] packet, ColourPalette[] palettes = null)
            => BuildFrameWithMatrix(y, uv, w, h, contentTop, contentBottom, hc, vc, packet, palettes, false);

        static byte[] BuildFrameWithMatrix(byte[] y, byte[] uv, int w, int h,
                                int contentTop, int contentBottom,
                                int hc, int vc, byte[] packet, ColourPalette[] palettes, bool bt709)
        {
            int ch = contentBottom - contentTop;
            int depthY = Math.Max(2, ch * Config.EdgeDepthPercent / 100);
            int depthX = Math.Max(2, w * Config.EdgeDepthPercent / 100);
            int zone = 0;
            var targets = new double[(hc + vc) * 2 * 3];

            // Top, left to right
            for (int i = 0; i < hc; i++)
                zone = SampleZone(y, uv, w, i * w / hc, (i + 1) * w / hc,
                                  contentTop, contentTop + depthY, targets, zone, palettes, bt709);

            // Right, top to bottom
            for (int i = 0; i < vc; i++)
                zone = SampleZone(y, uv, w, w - depthX, w,
                                  contentTop + i * ch / vc, contentTop + (i + 1) * ch / vc,
                                  targets, zone, palettes, bt709);

            // Bottom, right to left
            for (int i = 0; i < hc; i++)
            {
                int sourceZone = hc - 1 - i;
                zone = SampleZone(y, uv, w, sourceZone * w / hc, (sourceZone + 1) * w / hc,
                                  contentBottom - depthY, contentBottom, targets, zone, palettes, bt709);
            }

            // Left, bottom to top
            for (int i = 0; i < vc; i++)
            {
                int sourceZone = vc - 1 - i;
                zone = SampleZone(y, uv, w, 0, depthX,
                                  contentTop + sourceZone * ch / vc,
                                  contentTop + (sourceZone + 1) * ch / vc, targets, zone, palettes, bt709);
            }

            GuardStillPicture(targets, palettes);
            ApplyTemporalSmoothing(targets, packet);
            // Carry both responses from the same capture. Switching in the sender
            // cannot accidentally consume a frame processed in the old mode.
            var raw = new byte[targets.Length];
            for (int i = 0; i < raw.Length; i++)
                raw[i] = (byte)Clamp((int)Math.Round(LinearToSrgb(targets[i]) * 255.0), 0, 255);
            return raw;
        }

        /// Convert every sampled pixel to sRGB and then linear light before averaging.
        /// A saturation/brightness salience weight stops large dull areas from washing
        /// small vivid highlights grey, while the non-zero base weight preserves neutral
        /// and dark scenes. The final linear-light mean is clipped to Hue Gamut C.
        static int SampleZone(byte[] y, byte[] uv, int w,
                              int x0, int x1, int y0, int y1,
                              double[] targets, int zone, ColourPalette[] palettes, bool bt709)
        {
            double sumR = 0, sumG = 0, sumB = 0, sumWeight = 0;
            var palette = palettes == null ? null : new ColourPalette.Builder();
            int step = Config.ZoneSampleStep;

            for (int row = y0; row < y1; row += step)
            {
                int rowBase = row * w;
                for (int col = x0; col < x1; col += step)
                {
                    // NV12 indexing is measured-correct: interleaved U,V, one pair per
                    // 2x2 luma block, with a chroma row stride of exactly w bytes.
                    int cBase = (row / 2) * w;
                    int ci = cBase + (col / 2) * 2;
                    int u = ci + 1 < uv.Length ? uv[ci] : 128;
                    int v = ci + 1 < uv.Length ? uv[ci + 1] : 128;

                    int c = y[rowBase + col] - 16;
                    int d = u - 128;
                    int e = v - 128;
                    int r8 = Clamp((298 * c + (bt709 ? 459 : 409) * e + 128) >> 8, 0, 255);
                    int g8 = Clamp((298 * c - (bt709 ? 55 : 100) * d - (bt709 ? 136 : 208) * e + 128) >> 8, 0, 255);
                    int b8 = Clamp((298 * c + (bt709 ? 541 : 516) * d + 128) >> 8, 0, 255);

                    double sr = r8 / 255.0;
                    double sg = g8 / 255.0;
                    double sb = b8 / 255.0;
                    double hi = Math.Max(sr, Math.Max(sg, sb));
                    double lo = Math.Min(sr, Math.Min(sg, sb));
                    double saturation = hi > 0.000001 ? (hi - lo) / hi : 0;
                    double weight = Config.SalienceBaseWeight
                                  + Config.SalienceBrightnessWeight * hi * hi
                                  + Config.SalienceSaturationWeight * saturation * saturation * hi;

                    double lr = Colour.SrgbToLinear((byte)r8), lg = Colour.SrgbToLinear((byte)g8), lb = Colour.SrgbToLinear((byte)b8);
                    sumR += lr * weight;
                    sumG += lg * weight;
                    sumB += lb * weight;
                    palette?.Add(sr, sg, sb, lr, lg, lb, weight);
                    sumWeight += weight;
                }
            }

            LinearRgb color = sumWeight > 0
                ? new LinearRgb(sumR / sumWeight, sumG / sumWeight, sumB / sumWeight)
                : new LinearRgb(0, 0, 0);
            color = HueGamut.Map(color);
            if (palettes != null) palettes[zone] = palette.Build();

            int target = zone * 3;
            targets[target] = color.R;
            targets[target + 1] = color.G;
            targets[target + 2] = color.B;
            return zone + 1;
        }

        static void ResetTemporalState(int zoneCount)
        {
            _smoothedZones = new double[zoneCount * 3];
            _previousTargets = new double[zoneCount * 3];
            _lastSmoothAt = DateTime.MinValue;
            _fastSmoothUntil = DateTime.MinValue;
            _stillPicture.Restart();
            _contentArea.Restart();
            _stillPalettes = null;
        }

        /// Smooth in linear light so interpolation does not reintroduce the gamma bug.
        /// A broad abrupt change is treated as a scene cut and gets a short time constant;
        /// ordinary drift deliberately settles slowly to keep the wall light from strobing.
        static void ApplyTemporalSmoothing(double[] targets, byte[] packet)
        {
            DateTime now = DateTime.UtcNow;
            if (_lastSmoothAt == DateTime.MinValue || _smoothedZones.Length != targets.Length)
            {
                if (_smoothedZones.Length != targets.Length) ResetTemporalState(targets.Length / 3);
                Array.Copy(targets, _smoothedZones, targets.Length);
                Array.Copy(targets, _previousTargets, targets.Length);
                _lastSmoothAt = now;
            }
            else
            {
                int zoneCount = targets.Length / 3;
                int abruptlyChanged = 0;
                double frameDelta = 0;
                for (int zone = 0; zone < zoneCount; zone++)
                {
                    int i = zone * 3;
                    double delta = DisplayDelta(targets, _previousTargets, i);
                    frameDelta += delta;
                    if (delta >= Config.SceneCutThreshold) abruptlyChanged++;
                }

                int requiredZones = Math.Max(1, zoneCount * Config.SceneCutZonePercent / 100);
                if (frameDelta / zoneCount >= Config.SceneCutThreshold
                    && abruptlyChanged >= requiredZones)
                    _fastSmoothUntil = now.AddMilliseconds(Config.SceneCutHoldMs);

                double dt = (now - _lastSmoothAt).TotalSeconds;
                dt = Clamp(dt, 0.010, 0.250);
                bool sceneCutResponse = now <= _fastSmoothUntil;
                for (int zone = 0; zone < zoneCount; zone++)
                {
                    int i = zone * 3;
                    double localDelta = DisplayDelta(targets, _smoothedZones, i);
                    double urgency = Clamp(localDelta / 0.50, 0, 1);
                    double localTimeMs = Config.SmoothSlowTimeMs
                                       - (Config.SmoothSlowTimeMs - Config.SmoothUrgentTimeMs) * urgency * urgency;
                    double timeMs = sceneCutResponse ? Config.SmoothFastTimeMs : localTimeMs;
                    double alpha = 1.0 - Math.Exp(-dt / (timeMs / 1000.0));
                    _smoothedZones[i] += (targets[i] - _smoothedZones[i]) * alpha;
                    _smoothedZones[i + 1] += (targets[i + 1] - _smoothedZones[i + 1]) * alpha;
                    _smoothedZones[i + 2] += (targets[i + 2] - _smoothedZones[i + 2]) * alpha;
                }

                Array.Copy(targets, _previousTargets, targets.Length);
                _lastSmoothAt = now;
            }

            int packetIndex = 0;
            for (int i = 0; i < _smoothedZones.Length; i++)
                packet[packetIndex++] = (byte)Clamp(
                    (int)Math.Round(LinearToSrgb(_smoothedZones[i]) * 255.0), 0, 255);
        }

        static double DisplayDelta(double[] a, double[] b, int i)
        {
            double dr = Math.Abs(LinearToSrgb(a[i]) - LinearToSrgb(b[i]));
            double dg = Math.Abs(LinearToSrgb(a[i + 1]) - LinearToSrgb(b[i + 1]));
            double db = Math.Abs(LinearToSrgb(a[i + 2]) - LinearToSrgb(b[i + 2]));
            return Math.Max(dr, Math.Max(dg, db));
        }

        static double SrgbToLinear(double value)
        {
            return value <= 0.04045
                ? value / 12.92
                : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        static double LinearToSrgb(double value)
        {
            value = Clamp(value, 0, 1);
            return value <= 0.0031308
                ? value * 12.92
                : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
        }

        static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
        static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
