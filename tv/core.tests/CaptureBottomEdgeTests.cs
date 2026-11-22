using System;
using System.Collections.Generic;
using HueSyncProbe;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    /// <summary>
    /// Screen capture always reads the bottom edge. From 1.2.5 it asks the room,
    /// as the colour sampler does, whether any light sits along that edge, and
    /// publishes its frames without it when none does. The native capture call
    /// cannot run on a laptop, so this drives the decision the loop makes for
    /// each frame it publishes.
    /// </summary>
    [Collection(SamplerState.Name)]
    public class CaptureBottomEdgeTests
    {
        const int Hc = 16, Vc = 9;

        private static void Fresh(Func<int, int, bool> needsBottom)
        {
            ProtectedFallbackTests.Field("_needsBottom", needsBottom);
            ProtectedFallbackTests.Field("_captureBottom", true);
            ProtectedFallbackTests.Field("_capturePublished", false);
        }

        [Fact]
        public void CapturedFramesUseTheBottomEdgeOnlyWhileTheRoomHasALightAlongIt()
        {
            bool needed = true;
            var log = new List<string>();
            Action<string, string> write = (kind, message) => log.Add(kind + ": " + message);
            try
            {
                Fresh((h, v) => { Assert.Equal(Hc, h); Assert.Equal(Vc, v); return needed; });
                Assert.Equal("", Sampler.CaptureEdgeReport);              // nothing captured yet

                // Before a session has read the room, nothing is left out.
                Assert.True(Sampler.CaptureUsesBottom(Hc, Vc, write));
                Assert.Empty(log);
                Assert.Equal("Screen capture: bottom edge in use", Sampler.CaptureEdgeReport);

                // The room turns out to be a strip up the sides and across the top.
                needed = false;
                for (int frame = 0; frame < 3; frame++) Assert.False(Sampler.CaptureUsesBottom(Hc, Vc, write));
                Assert.Equal(new[] { "Sampler: no light along the bottom edge; captured frames leave it out" }, log);
                Assert.Equal("Screen capture: bottom edge left out; no light sits along it", Sampler.CaptureEdgeReport);

                // Another room, with a light under the TV.
                needed = true;
                for (int frame = 0; frame < 3; frame++) Assert.True(Sampler.CaptureUsesBottom(Hc, Vc, write));
                Assert.Equal(2, log.Count);
                Assert.Equal("Sampler: a light sits along the bottom edge; captured frames use it", log[1]);
                Assert.Equal("Screen capture: bottom edge in use", Sampler.CaptureEdgeReport);
            }
            finally { Fresh((h, v) => true); }
        }

        [Fact]
        public void AStripOnlyRoomKnownFromTheFirstFrameIsReportedOnce()
        {
            var log = new List<string>();
            try
            {
                Fresh((h, v) => false);
                for (int frame = 0; frame < 5; frame++)
                    Assert.False(Sampler.CaptureUsesBottom(Hc, Vc, (kind, message) => log.Add(message)));
                Assert.Single(log);
                Assert.Contains("leave it out", log[0]);
            }
            finally { Fresh((h, v) => true); }
        }
    }
}
