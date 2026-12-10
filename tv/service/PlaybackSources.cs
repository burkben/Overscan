using System;

namespace HueSyncProbe
{
    // One synchronous worker owns both sources. Re-check the same permission-aware
    // video provider between sampler windows; a refused call never supplies pixels.
    internal sealed class PlaybackSources
    {
        internal const int MissingProvider = int.MinValue;
        internal const int InvalidFrame = int.MinValue + 1;
        internal const int Interrupted = int.MinValue + 2;
        internal const int LateFrame = int.MinValue + 3;
        internal const int UnsupportedLayout = int.MinValue + 4;
        internal const int BufferCheckFailed = int.MinValue + 5;
        internal const int Guarded = int.MinValue + 6;
        internal const double VideoWait = 0.5, RetryWait = 2.0;
        double _nextAttempt;
        bool _enabled, _unavailable;
        internal string Mode { get; private set; } = "idle";
        internal bool ProviderUnavailable => _unavailable;

        internal int Tick(bool enabled, bool paused, Func<double> now,
                          Func<int> capture, Func<Func<bool>, bool> sample)
        {
            if (!enabled)
            {
                _enabled = false;
                return 100;
            }
            if (paused) return 100;
            if (!_enabled)
            {
                _enabled = true;
                _nextAttempt = 0;
            }
            double start = now();
            if (!_unavailable && start >= _nextAttempt)
            {
                int rc = capture();
                if (rc == Interrupted) return 50;
                if (rc == 0)
                {
                    Mode = "full frame";
                    return Math.Max(0, Config.FrameBudgetMs - (int)((now() - start) * 1000));
                }
                if (rc == -1 || rc == InvalidFrame)
                {
                    Mode = rc == -1 ? "edge colors (no video)" : "edge colors (incomplete frame)";
                    _nextAttempt = now() + VideoWait;
                }
                else if (rc == -4)
                {
                    Mode = "edge colors (video refused)";
                    _nextAttempt = now() + RetryWait;
                }
                else if (rc == LateFrame)
                {
                    Mode = "edge colors (late frame)";
                    _nextAttempt = now() + RetryWait;
                }
                else if (rc == UnsupportedLayout)
                {
                    // Source changes can temporarily return a different layout.
                    // Only a later frame that passes the usual checks can be used.
                    Mode = "edge colors (unsupported frame format, retrying)";
                    _nextAttempt = now() + RetryWait;
                }
                else
                {
                    switch (rc)
                    {
                        case MissingProvider: Mode = "edge colors (video provider unavailable)"; break;
                        case BufferCheckFailed: Mode = "edge colors (buffer check failed)"; break;
                        case Guarded: Mode = "edge colors (video reader not in use)"; break;
                        default: Mode = "edge colors (video provider stopped: " + rc + ")"; break;
                    }
                    _unavailable = true;
                }
            }
            // Bound a missing-provider pass as well, so stop and pause stay responsive.
            double end = _unavailable ? now() + RetryWait : _nextAttempt;
            bool available = sample(() => now() < end);
            return available ? 0 : 100;
        }
    }
}
