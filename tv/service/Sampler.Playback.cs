using System;
using System.Threading;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    static partial class Sampler
    {
        internal static volatile string LastSource;
        static volatile bool _usingAlternative;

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
                _samplerOnly = !useVideo;
                _usingAlternative = useVideo;
                _protectedActive = false;
                if (useVideo)
                    RunPlaybackFallback(publish, log, token, enabled, panelPaused, gatherPalette, health, openFrame, Selected);
                else
                    RunSamplerOnly(publish, log, token, enabled, health, Selected);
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
            string previousMode = null;
            bool Paused() => panelPaused != null && panelPaused();
            bool Active() => _running && !token.IsCancellationRequested && enabled() && !Paused() && (selected == null || selected());
            double Now() => MonotonicClock.Instance.Now;

            int Capture()
            {
                if (!Active()) return PlaybackSources.Interrupted;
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
                    if (!on || paused)
                    {
                        _protectedActive = false;
                        health?.Paused();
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
