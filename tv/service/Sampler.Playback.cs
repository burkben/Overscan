using System;
using System.Threading;
using Tizen.Applications;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    static partial class Sampler
    {
        internal static volatile string LastSource;
        static volatile bool _usingAlternative;

        /// <summary>
        /// True when the standard screen capture library or its entry point did
        /// not load. Only then can the alternative reader do anything, so only
        /// then is its switch offered.
        /// </summary>
        internal static volatile bool ScreenCaptureMissing;

        // The video call has only been tried on an S95F, and the guard bytes
        // around its buffers are checked only after it returns. So, like the
        // color sampler's first calls, the first call of each service start is
        // made with a stored marker naming it. If the call ends the service,
        // later starts find the marker and leave the reader alone until the
        // switch is turned on again by hand.
        const string VideoMarkerKey = "huesync.video.guard", VideoMarkerDone = "done";
        const string VideoCallName = "secvideo_api_capture_video_main";
        static bool _videoCallReturned;
        static volatile string _videoGuardStatus = "";
        static volatile int _videoRearmed;

        /// <summary>Why the alternative reader is not in use; "" when nothing stopped it.</summary>
        internal static string VideoGuardReport
        {
            get
            {
                string status = _videoGuardStatus;
                return status.Length == 0 ? "" : "Alternative video capture not in use: " + status;
            }
        }

        /// <summary>The switch was turned on by hand: allow one more guarded attempt.</summary>
        internal static void RearmVideoReader()
        {
            try { Preference.Set(VideoMarkerKey, VideoMarkerDone); } catch (Exception) { }
            _videoGuardStatus = "";
            _videoRearmed++;
        }

        // False when the reader must be left alone; _videoGuardStatus then says why.
        static bool MarkVideoCall()
        {
            if (_videoCallReturned) return true;
            string earlier;
            try { earlier = Preference.Contains(VideoMarkerKey) ? Preference.Get<string>(VideoMarkerKey) : null; }
            catch (Exception) { _videoGuardStatus = "its crash marker could not be read"; return false; }
            if (earlier != null && earlier != VideoMarkerDone)
            {
                _videoGuardStatus = "an earlier read ended the service at \"" + earlier
                    + "\"; turn the switch off and on to try again";
                return false;
            }
            try { Preference.Set(VideoMarkerKey, VideoCallName); }
            catch (Exception) { _videoGuardStatus = "its crash marker could not be written"; return false; }
            _videoGuardStatus = "";
            return true;
        }

        // The call came back, or failed in managed code: the service survived it.
        static void VideoCallReturned()
        {
            if (_videoCallReturned) return;
            _videoCallReturned = true;
            try { Preference.Set(VideoMarkerKey, VideoMarkerDone); } catch (Exception) { }
        }

        internal static string SourceReport(bool enabled, bool receiving, bool menuOpen)
        {
            string last = LastSource;
            if (!enabled) return "Capture source: off";
            if (last == null) return "Capture source: waiting for picture";
            return ((_usingAlternative && menuOpen) || !receiving ? "Last capture source: " : "Capture source: ") + last;
        }

        // Called only when the normal screen-capture library or entry point cannot load.
        // A change to the preference takes effect on this worker, between reads.
        internal static void RunWithoutScreenCapture(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> enabled, Func<bool> panelPaused,
            Func<bool> gatherPalette, CaptureHealth health, Func<bool> alternativeEnabled,
            Func<IPlaybackFrame> openFrame = null)
        {
            while (_running && !token.IsCancellationRequested)
            {
                bool useVideo = alternativeEnabled();
                bool Selected() => alternativeEnabled() == useVideo;
                // A cold auto-resume can have enabled=true immediately. Give
                // the sampler the same initial eight-second hold as the sender.
                // A real panel launch can still check availability right away.
                bool ReadyForSampler() => enabled() && (_menuOpened || panelPaused == null || !panelPaused());
                _samplerOnly = !useVideo;
                _usingAlternative = useVideo;
                _protectedActive = false;
                if (useVideo)
                    RunPlaybackFallback(publish, log, token, enabled, panelPaused, gatherPalette, health, openFrame, Selected);
                else
                    RunSamplerOnly(publish, log, token, ReadyForSampler, health, Selected);
                if (Selected()) return;
            }
        }

        internal static void RunPlaybackFallback(Func<int, int, byte[], ColourPalette[], byte[], double, double, bool, bool> publish,
            Action<string, string> log, CancellationToken token, Func<bool> enabled, Func<bool> panelPaused,
            Func<bool> gatherPalette, CaptureHealth health, Func<IPlaybackFrame> openFrame = null, Func<bool> selected = null)
        {
            const int w = S95fFrame.Width, h = S95fFrame.Height;
            int hc = Config.HorizontalZones, vc = Config.VerticalZones;
            var packet = new byte[(hc + vc) * 2 * 3];
            ResetTemporalState((hc + vc) * 2);
            _protectedActive = false;
            IPlaybackFrame frame = null;
            openFrame = openFrame ?? (() => new S95fFrame());
            var sources = new PlaybackSources();
            int rearmed = _videoRearmed;
            string previousMode = null;
            bool Paused() => panelPaused != null && panelPaused();
            bool Active() => _running && !token.IsCancellationRequested && enabled() && !Paused() && (selected == null || selected());
            double Now() => MonotonicClock.Instance.Now;

            int Capture()
            {
                if (!Active()) return PlaybackSources.Interrupted;
                if (!MarkVideoCall())
                {
                    log("Sampler", VideoGuardReport);
                    return PlaybackSources.Guarded;
                }
                double start = Now();
                int rc;
                try
                {
                    frame = frame ?? openFrame();
                    rc = frame.Read();
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException ||
                                           ex is BadImageFormatException || ex is PlatformNotSupportedException)
                {
                    log("Sampler", "S95F video provider unavailable: " + ex.GetType().Name);
                    return PlaybackSources.MissingProvider;
                }
                finally { VideoCallReturned(); }
                double end = Now();
                if (rc == PlaybackSources.BufferCheckFailed)
                {
                    log("Sampler", "Alternative video capture stopped after a buffer check failed");
                    return rc;
                }
                if (!Active()) return PlaybackSources.Interrupted;
                if (rc != 0) return rc;
                // A cold scaler may answer late. Discard the old picture and keep
                // the edge sampler available until a fresh frame can be requested.
                if (end - start > 2) return PlaybackSources.LateFrame;
                int top = FindContentTop(frame.Y, w, h), bottom = FindContentBottom(frame.Y, w, h);
                if (bottom - top < h / 8) { top = 0; bottom = h; }
                var palettes = gatherPalette() ? new ColourPalette[(hc + vc) * 2] : null;
                byte[] raw = BuildFrameWithMatrix(frame.Y, frame.UV, w, h, top, bottom, hc, vc, packet, palettes, true);
                if (!Active()) return PlaybackSources.Interrupted;
                bool sent = publish(hc, vc, packet, palettes, raw, start, end, CaptureUsesBottom(hc, vc, log));
                health?.Attempt(true, sent, end);
                if (sent) LastSource = "alternative video frames (" + S95fFrame.Library + ")";
                _protectedActive = false;
                return 0;
            }

            bool Sample(Func<bool> inWindow)
            {
                bool available = FollowProtectedPicture(publish, log, token, () => Active() && inWindow(),
                                                        hc, vc, packet, health);
                if (!available && Active())
                {
                    if (sources.ProviderUnavailable && _colourSampler == null) health?.MarkUnavailable();
                    else health?.Attempt(false, false, Now());
                }
                return available;
            }

            try
            {
                while (_running && !token.IsCancellationRequested && (selected == null || selected()))
                {
                    bool on = enabled(), paused = Paused();
                    if (!on) LastSource = null;
                    if (!on || paused) _protectedActive = false;
                    // Only sync being off means no picture is expected. While the
                    // menu is open nothing is read, and a report already showing
                    // must stay: CaptureHealth ignores captures taken under the menu.
                    if (!on) health?.Paused();
                    if (rearmed != _videoRearmed)
                    {
                        // The switch was turned on again by hand: try the reader afresh.
                        rearmed = _videoRearmed;
                        sources = new PlaybackSources();
                    }
                    int wait = sources.Tick(on, paused, Now, Capture, Sample);
                    if (previousMode != sources.Mode)
                    {
                        log("Sampler", sources.Mode);
                        previousMode = sources.Mode;
                    }
                    if (wait > 0) token.WaitHandle.WaitOne(wait);
                }
            }
            finally { frame?.Dispose(); }
        }
    }
}
