using System;
using System.Globalization;
using System.Threading;
using TizenHueSync.Core;

namespace HueSyncProbe
{
    /// <summary>One bridge's workers. Replacement requires a complete stop.</summary>
    sealed class NativeRuntime
    {
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly FrameMailbox _frames = new FrameMailbox();
        private readonly Thread _capture, _sender;
        private readonly object _stopGate = new object();
        private volatile string _captureTiming = "";
        public NativeSyncService Sync { get; }
        public CancellationToken Token { get { return _stop.Token; } }
        public string CaptureTiming { get { return _captureTiming; } }
        public CaptureHealth CaptureHealth { get; }
#if CAPTURE_MEASUREMENT
        private volatile string _captureReport = "";
        public string CaptureReport { get { return _captureReport; } }
#endif

        public NativeRuntime(SyncConfiguration config, Action<SyncConfiguration> save, Action<string> log,
            Func<bool> displayReady)
        {
            Sync = new NativeSyncService(config, _frames, save, log);
            Sync.SetCaptureZones(Config.HorizontalZones, Config.VerticalZones);
            CaptureHealth = new CaptureHealth(() => Sync.Control.HoldUntil > MonotonicClock.Instance.Now);
            Sync.Hold(8);
            _sender = new Thread(() => Sync.Run(_stop.Token)) { IsBackground = true, Name = "huesync-stream" };
            _capture = new Thread(() =>
            {
                double started = MonotonicClock.Instance.Now;
                bool first = true;
                while (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        Sampler.Run((h, v, rgb, palettes, raw, captureStarted, captureReturned, hasBottom) =>
                        {
                            bool usable = _frames.Publish(h, v, rgb, captureStarted,
                                config.Input.RepairUnwrittenZones, palettes, raw,
                                captureReturned, MonotonicClock.Instance.Now, hasBottom);
                            if (usable && first)
                            {
                                first = false;
                                _captureTiming = "capture wait " + (MonotonicClock.Instance.Now - started)
                                    .ToString("F1", CultureInfo.InvariantCulture) + "s";
                                log("Startup " + _captureTiming);
                            }
                            return usable;
#if CAPTURE_MEASUREMENT
                        }, (kind, message) =>
                        {
                            // The bundled panel reads this bounded text; nothing is sent elsewhere.
                            if (kind == CaptureMeasurement.PanelKind) _captureReport = message;
                            log(kind + ": " + message);
                        }, _stop.Token,
#else
                        }, (kind, message) => log(kind + ": " + message), _stop.Token,
#endif
                            () => displayReady() && Sync.Control.Enabled && !Sync.Standby && !Sync.CalibrationActive && Sync.State != "error",
                            () => Sync.Control.ColourMode == ColourModes.Dominant, CaptureHealth,
                            Sync.NeedsBottomZones, () => Sync.Control.HoldUntil > MonotonicClock.Instance.Now,
                            () => Sync.AlternativeVideoCapture);
                    }
                    catch (Exception ex)
                    {
                        // For example the loader itself is missing or refused.
                        CaptureHealth.MarkUnavailable();
                        log("Capture failed (" + ex.GetType().Name + ").");
                    }
                    if (_stop.Token.WaitHandle.WaitOne(5000)) break;
                }
            }) { IsBackground = true, Name = "huesync-capture" };
        }

        // Start only after the service has applied the screen state and wake preference.
        public void Start()
        {
            _sender.Start(); _capture.Start();
        }

        public bool Stop(bool persistOff = true)
        {
            lock (_stopGate)
            {
                if (persistOff) Sync.SetEnabled(false);
                _stop.Cancel(); Sync.PreviewCalibration(false); _frames.Wake(); Sampler.Stop();
                bool senderStopped = _sender.Join(11000);
                bool captureStopped = _capture.Join(1000);
                // Never dispose a mailbox beneath a still-blocked native call.
                return senderStopped && captureStopped;
            }
        }
    }
}
