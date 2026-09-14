namespace HueSyncProbe
{
    /// <summary>Device capture constants. Hue settings live in Tizen Preference.</summary>
    public static class Config
    {
        // ---- Sampler (production path) ----
        // 640x360 is what the probe validated; it is also cheap to scan and already
        // far finer than the number of light zones we emit.
        public const int CaptureWidth = 640;
        public const int CaptureHeight = 360;

        // The sweep has served its purpose and is now off. It established that
        // capture cost is fixed pipeline latency rather than per-pixel work --
        // 640x360=73.9ms, 320x180=74.9ms, 960x540=73.0ms, 1280x720=71.1ms, so
        // quartering the pixels made it slightly *slower*. Resolution is a dead
        // lever and there is nothing further to learn by rotating it.
        //
        // Leaving it on was actively harmful. One geometry in four comes back
        // with its buffer only partly written while still returning success, and
        // the unwritten tail is not black: Y=U=V=0 is chroma of -128, which
        // clamps red and blue to zero and drives green hard positive, so the
        // zones sampled from it transmit RGB(0,135,0). The lights went vivid
        // green for about five seconds in every eighteen -- 60 frames at 13fps
        // is 4.6s per geometry, 18.5s for all four.
        //
        // Index 0 is pinned deliberately rather than by accident. The logged
        // letterbox readings show which geometries return a complete buffer:
        //
        //     640x360   letterbox=[0,360)    full height
        //     320x180   letterbox=[0,180)    full height
        //     1280x720  letterbox=[35,720)   full height
        //     960x540   letterbox=[6,418)    stops at 418 of 540
        //
        // 960x540 is the one that comes back short. 640x360 is both clean and
        // the geometry the original probe validated.
        public static readonly int[] ResolutionSweepWidths  = { 640, 320, 960, 1280 };
        public static readonly int[] ResolutionSweepHeights = { 360, 180, 540,  720 };
        public const int ResolutionSweepFrames = 0;

        // Settled: the entry-point comparison is done, so this stays off.
        //
        // It must also stay off while ResolutionSweepFrames is 0, because
        // Sampler derives the alternation from it:
        //     (frames / Math.Max(1, Config.ResolutionSweepFrames)) % 2 == 1
        // With the sweep pinned that divisor becomes 1 and the entry point would
        // flip on every single frame rather than every 60.
        public const bool CompareVideoOnly = false;

        // Zone counts follow the 16:9 panel and match tools/server.py's renderer.
        public const int HorizontalZones = 16;
        public const int VerticalZones = 9;

        // Border thickness as a percentage of the *content* area (letterbox excluded).
        public const int EdgeDepthPercent = 12;

        // Pixel stride inside a zone. 2 keeps the per-frame cost low while still
        // averaging hundreds of pixels per zone.
        public const int ZoneSampleStep = 2;

        // Salience weighting keeps small, vivid highlights from being averaged into
        // large dull regions. Every pixel retains a base weight, so genuinely dark or
        // neutral scenes still reproduce faithfully; brightness and saturation then
        // add influence without allowing a single hot pixel to own a whole zone.
        public const double SalienceBaseWeight = 0.20;
        public const double SalienceBrightnessWeight = 0.80;
        public const double SalienceSaturationWeight = 4.00;

        // Exponential temporal smoothing in linear light. Time constants are
        // not settling times: 95% of a step takes about three time constants.
        // The 350/120 ms profile felt delayed on-device. Use a more responsive
        // 160/65 ms range; retain the existing scene-cut fast path.
        public const int SmoothSlowTimeMs = TizenHueSync.Core.ColourResponse.SlowMs;
        public const int SmoothUrgentTimeMs = TizenHueSync.Core.ColourResponse.UrgentMs;
        public const int SmoothFastTimeMs = TizenHueSync.Core.ColourResponse.FastMs;
        public const int SceneCutHoldMs = TizenHueSync.Core.ColourResponse.SceneCutHoldMs;
        public const double SceneCutThreshold = TizenHueSync.Core.ColourResponse.SceneCutThreshold;
        public const int SceneCutZonePercent = TizenHueSync.Core.ColourResponse.SceneCutPercent;

        // Rows whose mean luma is at or below this count as letterbox bars.
        public const int LetterboxLumaThreshold = 6;

        // Consecutive lit rows required before a bar is considered ended. Guards
        // against subtitles inside the bar being mistaken for picture content.
        public const int LetterboxRunRows = 8;

        // Total budget per frame, including the capture itself -- not a sleep added
        // after it. 33ms = 30fps.
        //
        // 30 rather than 60 because the ceiling is downstream, not here: Hue
        // Entertainment streaming runs around 25-50Hz and the bulbs transition slower
        // still, and film content is 24fps, so past ~30 we would be computing frames
        // nothing can show. Raise it only if Stats reports low "% of budget".
        public const int FrameBudgetMs = 33;

        // Seconds between fps/health reports to the Mac receiver.
        public const int StatsIntervalSec = 10;
    }
}
