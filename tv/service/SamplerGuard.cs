using System;
using Tizen.Applications;

namespace HueSyncProbe
{
    /// <summary>
    /// The color sampler's crash marker. Until one whole pass of the TV's
    /// sampler has returned, the marker names the native call in progress. If
    /// that call ends the service, the name stays behind and later starts leave
    /// the sampler alone. The marker lives in app data, so it survives updates.
    ///
    /// A service started too early at boot can leave it behind although the
    /// sampler is safe once the TV is up. So at service start, the marker is
    /// cleared at most once per boot. If the retried call ends the service again
    /// in the same boot, the marker stays until the next boot, so a relaunching
    /// service (auto-restart) cannot crash-loop. A boot is recognized by the
    /// kernel's boot ID, or else by the boot time worked out from the uptime;
    /// when neither can be read, the marker is left alone.
    /// </summary>
    static class SamplerGuard
    {
        internal const string Key = "huesync.sampler.guard", Done = "done";
        internal const string ClearedBootKey = "huesync.sampler.guard.reset-boot";

        internal enum Outcome { NothingToClear, Cleared, AlreadyRetriedThisBoot, BootUnknown }

        /// <summary>
        /// The native call an earlier start ended inside, or null when the
        /// sampler may be tried. Throws when the marker cannot be read.
        /// </summary>
        public static string Blocking()
        {
            if (!Preference.Contains(Key)) return null;
            string step = Preference.Get<string>(Key);
            return step == Done ? null : step;
        }

        /// <summary>Names the native call about to run. False when the marker cannot be written.</summary>
        public static bool Mark(string step)
        {
            try { Preference.Set(Key, step); return true; }
            catch (Exception) { return false; }
        }

        /// <summary>The sampler returned or was ruled out without ending the service.</summary>
        public static void MarkDone() { Mark(Done); }

        /// <summary>
        /// Clears a marker left by an interrupted call, once per boot. Must run
        /// before the capture thread loads the sampler. <paramref name="boot"/> is
        /// <see cref="LaunchRecord.CurrentBoot"/>; without one the marker stays:
        /// clearing it on every start would let auto-restart loop on a call that
        /// ends the service every time. <paramref name="step"/> is the call the
        /// marker named.
        /// </summary>
        public static Outcome ResetOncePerBoot(string boot, out string step)
        {
            step = Blocking();
            if (step == null) return Outcome.NothingToClear;
            if (boot == null) return Outcome.BootUnknown;
            if (Preference.Contains(ClearedBootKey) && Preference.Get<string>(ClearedBootKey) == boot)
                return Outcome.AlreadyRetriedThisBoot;
            Preference.Set(ClearedBootKey, boot);
            Preference.Remove(Key);
            return Outcome.Cleared;
        }

        /// <summary>One line for Help &amp; details.</summary>
        public static string Describe(Outcome outcome, string step, Exception failure)
        {
            if (failure != null) return "Sampler guard reset: could not clear the marker (" + failure.GetType().Name + ")";
            switch (outcome)
            {
                case Outcome.Cleared: return "Sampler guard reset: cleared \"" + step + "\" at service start";
                case Outcome.AlreadyRetriedThisBoot:
                    return "Sampler guard reset: \"" + step + "\" ended the service again after this boot's retry; "
                        + "not cleared until the next boot";
                case Outcome.BootUnknown:
                    return "Sampler guard reset: \"" + step + "\" not cleared; the TV reports neither a boot ID nor its uptime";
                default: return "Sampler guard reset: nothing to clear at service start";
            }
        }
    }
}
