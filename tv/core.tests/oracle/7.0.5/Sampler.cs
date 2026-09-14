using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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
    ///     ordered top L-R, right T-B, bottom R-L, left B-T.
    /// </summary>
    static class Sampler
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

        struct LinearRgb
        {
            public double R, G, B;
            public LinearRgb(double r, double g, double b) { R = r; G = g; B = b; }
        }

        struct XyPoint
        {
            public double X, Y;
            public XyPoint(double x, double y) { X = x; Y = y; }
        }

        public static void Stop() => _running = false;

        public static void Run(Action<int, int, byte[]> publish, Action<string, string> log,
                               CancellationToken token, Func<bool> shouldCapture)
        {
            _running = true;

            IntPtr lib = IntPtr.Zero;
            string usedPath = null;
            foreach (var p in LibPaths)
            {
                lib = dlopen(p, RTLD_NOW);
                if (lib != IntPtr.Zero) { usedPath = p; break; }
            }
            if (lib == IntPtr.Zero) { log("Sampler", "FAIL: libsec-video-capture not loadable"); return; }

            IntPtr fn = dlsym(lib, "secvideo_api_capture_screen");
            if (fn == IntPtr.Zero) { log("Sampler", "FAIL: secvideo_api_capture_screen not exported"); return; }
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

            IntPtr yPtr = Marshal.AllocHGlobal(ySize);
            IntPtr uvPtr = Marshal.AllocHGlobal(uvSize);
            IntPtr info = Marshal.AllocHGlobal(23 * 4);
            var y = new byte[ySize];
            var uv = new byte[uvSize];

            int hc = Config.HorizontalZones, vc = Config.VerticalZones;
            var packet = new byte[(hc + vc) * 2 * 3];
            ResetTemporalState((hc + vc) * 2);

            long frames = 0, failures = 0;
            var swStart = DateTime.UtcNow;
            var lastReport = DateTime.UtcNow;

            try
            {
                var frameClock = new System.Diagnostics.Stopwatch();
                var stageClock = new System.Diagnostics.Stopwatch();
                long busyTotalMs = 0, capTotal = 0, copyTotal = 0, analyseTotal = 0;

                while (_running && !token.IsCancellationRequested)
                {
                    if (!shouldCapture())
                    {
                        token.WaitHandle.WaitOne(100);
                        continue;
                    }
                    frameClock.Restart();
                    if (Config.ResolutionSweepFrames > 0 && frames > 0
                        && frames % Config.ResolutionSweepFrames == 0)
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

                    long tCapture, tCopy, tAnalyse;
                    stageClock.Restart();
                    bool useVo = captureVideoOnly != null && Config.CompareVideoOnly
                                 && (frames / Math.Max(1, Config.ResolutionSweepFrames)) % 2 == 1;
                    int ret;
                    try { ret = useVo ? captureVideoOnly(w, h, info) : capture(w, h, info); }
                    catch (Exception ex) { log("Sampler", $"capture threw {ex.GetType().Name}"); break; }
                    if (useVo && ret != 0) voFail++;

                    if (ret != 0)
                    {
                        failures++;
                        if (failures % 50 == 1) log("Sampler", $"capture ret={ret} (failures={failures})");
                        Thread.Sleep(Config.FrameBudgetMs);
                        continue;
                    }

                    tCapture = stageClock.ElapsedMilliseconds;
                    sweepMs[sweepIdx] += tCapture; sweepN[sweepIdx]++;
                    if (useVo) { voMs += tCapture; voN++; } else { scrMs += tCapture; scrN++; }

                    // Two bulk copies beat ~25k individual Marshal.ReadByte calls.
                    stageClock.Restart();
                    Marshal.Copy(yPtr, y, 0, w * h);
                    Marshal.Copy(uvPtr, uv, 0, w * h / 2);
                    tCopy = stageClock.ElapsedMilliseconds;

                    stageClock.Restart();
                    int rawTop = FindContentTopRaw(y, w, h);
                    int rawBot = FindContentBottomRaw(y, w, h);
                    int top = FindContentTop(y, w, h);
                    int bot = FindContentBottom(y, w, h);
                    if (bot - top < h / 8) { top = 0; bot = h; }   // implausible, use full frame

                    BuildFrame(y, uv, w, h, top, bot, hc, vc, packet);
                    tAnalyse = stageClock.ElapsedMilliseconds;
                    capTotal += tCapture; copyTotal += tCopy; analyseTotal += tAnalyse;

                    // Publish copies this reusable buffer before returning.
                    if (!token.IsCancellationRequested) publish(hc, vc, packet);

                    frames++;
                    var now = DateTime.UtcNow;
                    if ((now - lastReport).TotalSeconds >= Config.StatsIntervalSec)
                    {
                        double fps = frames / Math.Max(0.001, (now - swStart).TotalSeconds);
                        double busyMs = frames > 0 ? (double)busyTotalMs / frames : 0;
                        double headroom = Config.FrameBudgetMs > 0
                            ? 100.0 * busyMs / Config.FrameBudgetMs : 0;
                        log("Stats", $"fps={fps:F1} target={1000.0 / Math.Max(1, Config.FrameBudgetMs):F0} " +
                                     $"busy={busyMs:F1}ms/frame ({headroom:F0}% of budget) " +
                                     $"[capture={(double)capTotal / frames:F1} copy={(double)copyTotal / frames:F1} " +
                                     $"analyse={(double)analyseTotal / frames:F1}] res={w}x{h} " +
                                     $"frames={frames} failures={failures} " +
                                     $"letterbox=[{top},{bot}) raw=[{rawTop},{rawBot}) zones={hc}x{vc}");
                        var sw = new StringBuilder();
                        for (int i = 0; i < sweepW.Length; i++)
                            if (sweepN[i] > 0)
                                sw.Append($"{sweepW[i]}x{sweepH[i]}={sweepMs[i] / sweepN[i]:F1}ms ");
                        if (sw.Length > 0) log("CaptureCost", sw.ToString().Trim());
                        if (voN > 0 || scrN > 0)
                            log("EntryPoint", $"capture_screen={(scrN > 0 ? scrMs / scrN : 0):F1}ms/n={scrN} " +
                                              $"video_only={(voN > 0 ? voMs / voN : 0):F1}ms/n={voN} voFail={voFail}");
                        if (rawBot != bot || rawTop != top)
                            log("Letterbox", $"run-filter changed the result: raw=[{rawTop},{rawBot}) filtered=[{top},{bot}) " +
                                             $"-> {RowProfile(y, w, h, Math.Min(rawBot, bot) - 4, Math.Max(rawBot, bot) + 4)}");
                        lastReport = now;
                    }

                    // Pace to a target rate rather than padding a fixed sleep after
                    // unknown work: sleep only the remainder of the frame budget, so the
                    // configured fps is what you actually get (until the work exceeds the
                    // budget, at which point Stats reports the real rate).
                    busyTotalMs += frameClock.ElapsedMilliseconds;
                    int remaining = Config.FrameBudgetMs - (int)frameClock.ElapsedMilliseconds;
                    if (remaining > 0) Thread.Sleep(remaining);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(yPtr);
                Marshal.FreeHGlobal(uvPtr);
                Marshal.FreeHGlobal(info);
                log("Sampler", $"stopped after {frames} frames");
            }
        }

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

        static void BuildFrame(byte[] y, byte[] uv, int w, int h,
                                int contentTop, int contentBottom,
                                int hc, int vc, byte[] packet)
        {
            int ch = contentBottom - contentTop;
            int depthY = Math.Max(2, ch * Config.EdgeDepthPercent / 100);
            int depthX = Math.Max(2, w * Config.EdgeDepthPercent / 100);
            int zone = 0;
            var targets = new double[(hc + vc) * 2 * 3];

            // Top, left to right
            for (int i = 0; i < hc; i++)
                zone = SampleZone(y, uv, w, i * w / hc, (i + 1) * w / hc,
                                  contentTop, contentTop + depthY, targets, zone);

            // Right, top to bottom
            for (int i = 0; i < vc; i++)
                zone = SampleZone(y, uv, w, w - depthX, w,
                                  contentTop + i * ch / vc, contentTop + (i + 1) * ch / vc,
                                  targets, zone);

            // Bottom, right to left
            for (int i = 0; i < hc; i++)
            {
                int sourceZone = hc - 1 - i;
                zone = SampleZone(y, uv, w, sourceZone * w / hc, (sourceZone + 1) * w / hc,
                                  contentBottom - depthY, contentBottom, targets, zone);
            }

            // Left, bottom to top
            for (int i = 0; i < vc; i++)
            {
                int sourceZone = vc - 1 - i;
                zone = SampleZone(y, uv, w, 0, depthX,
                                  contentTop + sourceZone * ch / vc,
                                  contentTop + (sourceZone + 1) * ch / vc, targets, zone);
            }

            ApplyTemporalSmoothing(targets, packet);
        }

        /// Convert every sampled pixel to sRGB and then linear light before averaging.
        /// A saturation/brightness salience weight stops large dull areas from washing
        /// small vivid highlights grey, while the non-zero base weight preserves neutral
        /// and dark scenes. The final linear-light mean is clipped to Hue Gamut C.
        static int SampleZone(byte[] y, byte[] uv, int w,
                              int x0, int x1, int y0, int y1,
                              double[] targets, int zone)
        {
            double sumR = 0, sumG = 0, sumB = 0, sumWeight = 0;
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
                    int r8 = Clamp((298 * c + 409 * e + 128) >> 8, 0, 255);
                    int g8 = Clamp((298 * c - 100 * d - 208 * e + 128) >> 8, 0, 255);
                    int b8 = Clamp((298 * c + 516 * d + 128) >> 8, 0, 255);

                    double sr = r8 / 255.0;
                    double sg = g8 / 255.0;
                    double sb = b8 / 255.0;
                    double hi = Math.Max(sr, Math.Max(sg, sb));
                    double lo = Math.Min(sr, Math.Min(sg, sb));
                    double saturation = hi > 0.000001 ? (hi - lo) / hi : 0;
                    double weight = Config.SalienceBaseWeight
                                  + Config.SalienceBrightnessWeight * hi * hi
                                  + Config.SalienceSaturationWeight * saturation * saturation * hi;

                    sumR += SrgbToLinear(sr) * weight;
                    sumG += SrgbToLinear(sg) * weight;
                    sumB += SrgbToLinear(sb) * weight;
                    sumWeight += weight;
                }
            }

            LinearRgb color = sumWeight > 0
                ? new LinearRgb(sumR / sumWeight, sumG / sumWeight, sumB / sumWeight)
                : new LinearRgb(0, 0, 0);
            color = MapToHueGamutC(color);

            int target = zone * 3;
            targets[target] = color.R;
            targets[target + 1] = color.G;
            targets[target + 2] = color.B;
            return zone + 1;
        }

        /// Hue Gamut C primaries in CIE 1931 xy. Conversion uses the wide-RGB D65
        /// matrix from Hue's RGB-to-xy guidance. Points outside the lamp triangle are
        /// projected to the nearest edge, preserving luminance and then chromaticity
        /// if the reconstructed RGB needs scaling back below 1.0.
        static LinearRgb MapToHueGamutC(LinearRgb rgb)
        {
            double xValue = 0.664511 * rgb.R + 0.154324 * rgb.G + 0.162028 * rgb.B;
            double yValue = 0.283881 * rgb.R + 0.668433 * rgb.G + 0.047685 * rgb.B;
            double zValue = 0.000088 * rgb.R + 0.072310 * rgb.G + 0.986039 * rgb.B;
            double sum = xValue + yValue + zValue;
            if (sum <= 0.000000001) return new LinearRgb(0, 0, 0);

            var point = new XyPoint(xValue / sum, yValue / sum);
            var red = new XyPoint(0.6915, 0.3083);
            var green = new XyPoint(0.1700, 0.7000);
            var blue = new XyPoint(0.1532, 0.0475);
            if (IsInsideTriangle(point, red, green, blue)) return rgb;

            XyPoint rg = ClosestPointOnSegment(point, red, green);
            XyPoint gb = ClosestPointOnSegment(point, green, blue);
            XyPoint br = ClosestPointOnSegment(point, blue, red);
            XyPoint clipped = rg;
            double best = DistanceSquared(point, rg);
            double distance = DistanceSquared(point, gb);
            if (distance < best) { best = distance; clipped = gb; }
            distance = DistanceSquared(point, br);
            if (distance < best) clipped = br;

            // Keep the original linear luminance (Y) while changing chromaticity.
            double mappedX = clipped.X * yValue / clipped.Y;
            double mappedZ = (1.0 - clipped.X - clipped.Y) * yValue / clipped.Y;
            // Full-precision inverse of the matrix above keeps boundary projections
            // inside the gamut instead of drifting out through rounded coefficients.
            double r = 1.656493646741 * mappedX - 0.354852231613 * yValue - 0.255037806750 * mappedZ;
            double g = -0.707195833688 * mappedX + 1.655398667801 * yValue + 0.036152567055 * mappedZ;
            double b = 0.051713531912 * mappedX - 0.121365027826 * yValue + 1.011530224670 * mappedZ;

            double peak = Math.Max(r, Math.Max(g, b));
            if (peak > 1.0) { r /= peak; g /= peak; b /= peak; }
            return new LinearRgb(Clamp(r, 0, 1), Clamp(g, 0, 1), Clamp(b, 0, 1));
        }

        static bool IsInsideTriangle(XyPoint p, XyPoint a, XyPoint b, XyPoint c)
        {
            double d1 = Cross(p, a, b);
            double d2 = Cross(p, b, c);
            double d3 = Cross(p, c, a);
            bool hasNegative = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPositive = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNegative && hasPositive);
        }

        static double Cross(XyPoint p, XyPoint a, XyPoint b)
        {
            return (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        }

        static XyPoint ClosestPointOnSegment(XyPoint p, XyPoint a, XyPoint b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared <= 0.000000001) return a;
            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared;
            t = Clamp(t, 0, 1);
            return new XyPoint(a.X + t * dx, a.Y + t * dy);
        }

        static double DistanceSquared(XyPoint a, XyPoint b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        static void ResetTemporalState(int zoneCount)
        {
            _smoothedZones = new double[zoneCount * 3];
            _previousTargets = new double[zoneCount * 3];
            _lastSmoothAt = DateTime.MinValue;
            _fastSmoothUntil = DateTime.MinValue;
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
