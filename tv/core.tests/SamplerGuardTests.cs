using System;
using HueSyncProbe;
using Tizen.Applications;
using Xunit;
using Outcome = HueSyncProbe.SamplerGuard.Outcome;

namespace TizenHueSync.Core.Tests
{
    /// <summary>The sampler crash marker and its once-per-boot reset, against the preference stub.</summary>
    [Collection(SamplerState.Name)]
    public class SamplerGuardTests : IDisposable
    {
        const string Marker = "huesync.sampler.guard";
        const string Step = "ppi_ve_get_rgb_measure_condition";

        public SamplerGuardTests() { Clean(); }
        public void Dispose() { Clean(); }

        private static void Clean()
        {
            Preference.Remove(Marker);
            Preference.Remove(SamplerGuard.ClearedBootKey);
        }

        [Fact]
        public void AMarkedCallBlocksUntilItIsDone()
        {
            Assert.Null(SamplerGuard.Blocking());
            Assert.True(SamplerGuard.Mark(Step));
            Assert.Equal(Step, SamplerGuard.Blocking());
            Assert.Equal(Step, Preference.Get<string>(Marker));
            SamplerGuard.MarkDone();
            Assert.Null(SamplerGuard.Blocking());
            Assert.Equal("done", Preference.Get<string>(Marker));
        }

        [Fact]
        public void AnInterruptedCallIsClearedSoTheSamplerIsTriedAgain()
        {
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.Cleared, SamplerGuard.ResetOncePerBoot("boot-a", out string step));
            Assert.Equal(Step, step);
            Assert.False(Preference.Contains(Marker));
            Assert.Equal("boot-a", Preference.Get<string>(SamplerGuard.ClearedBootKey));
            // The guard no longer refuses: loading gets as far as the library.
            Assert.Null(ColourSampler.Load(out string status));
            Assert.DoesNotContain("not retried", status);
        }

        [Fact]
        public void ASecondFailureInTheSameBootIsKeptUntilTheNextBoot()
        {
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.Cleared, SamplerGuard.ResetOncePerBoot("boot-a", out _));
            // The retried call ended the service again in this boot.
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.AlreadyRetriedThisBoot, SamplerGuard.ResetOncePerBoot("boot-a", out string step));
            Assert.Equal(Step, step);
            Assert.Equal(Step, Preference.Get<string>(Marker));
            Assert.Equal(Outcome.Cleared, SamplerGuard.ResetOncePerBoot("boot-b", out _));
            Assert.False(Preference.Contains(Marker));
        }

        [Fact]
        public void WithoutABootTheMarkerIsLeftAlone()
        {
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.BootUnknown, SamplerGuard.ResetOncePerBoot(null, out string step));
            Assert.Equal(Step, step);
            Assert.Equal(Step, Preference.Get<string>(Marker));
            Assert.False(Preference.Contains(SamplerGuard.ClearedBootKey));
        }

        [Fact]
        public void ABootTimeIsRetriedOncePerBoot()
        {
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.Cleared, SamplerGuard.ResetOncePerBoot("boot-time:1795334400", out _));
            // Restarted later in the same boot.
            Preference.Set(Marker, Step);
            Assert.Equal(Outcome.AlreadyRetriedThisBoot, SamplerGuard.ResetOncePerBoot("boot-time:1795334400", out _));
            // The next boot, a few minutes later.
            Assert.Equal(Outcome.Cleared, SamplerGuard.ResetOncePerBoot("boot-time:1795334700", out _));
            Assert.False(Preference.Contains(Marker));
        }

        [Fact]
        public void ADoneOrMissingMarkerIsLeftAlone()
        {
            Assert.Equal(Outcome.NothingToClear, SamplerGuard.ResetOncePerBoot("boot-a", out string step));
            Assert.Null(step);
            Assert.False(Preference.Contains(Marker));
            Preference.Set(Marker, "done");
            Assert.Equal(Outcome.NothingToClear, SamplerGuard.ResetOncePerBoot("boot-a", out step));
            Assert.Null(step);
            Assert.Equal("done", Preference.Get<string>(Marker));
            Assert.False(Preference.Contains(SamplerGuard.ClearedBootKey));
        }

        [Theory]
        [InlineData((int)Outcome.Cleared, Step, "Sampler guard reset: cleared \"" + Step + "\" at service start")]
        [InlineData((int)Outcome.NothingToClear, null, "Sampler guard reset: nothing to clear at service start")]
        [InlineData((int)Outcome.AlreadyRetriedThisBoot, Step, "Sampler guard reset: \"" + Step
            + "\" ended the service again after this boot's retry; not cleared until the next boot")]
        [InlineData((int)Outcome.BootUnknown, Step, "Sampler guard reset: \"" + Step
            + "\" not cleared; the TV reports neither a boot ID nor its uptime")]
        public void TheResultIsDescribed(int outcome, string step, string expected)
        {
            Assert.Equal(expected, SamplerGuard.Describe((Outcome)outcome, step, null));
        }

        [Fact]
        public void AFailureIsDescribed()
        {
            Assert.Equal("Sampler guard reset: could not clear the marker (InvalidOperationException)",
                SamplerGuard.Describe(Outcome.NothingToClear, null, new InvalidOperationException()));
        }
    }
}
