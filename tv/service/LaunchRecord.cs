using System;
using System.Globalization;
using Tizen.Applications;

namespace HueSyncProbe
{
    /// <summary>
    /// Records what started the service: the menu, or Tizen at boot through
    /// the manifest's on-boot attribute (reported as "system"); and the boot
    /// in which sync was last active.
    /// </summary>
    sealed class LaunchRecord
    {
        internal const string SyncActiveBootKey = "huesync.sync.active-boot";
        private const string BootTimePrefix = "boot-time:";
        public const string LaunchOnEvent = "http://tizen.org/appcontrol/operation/launch_on_event";
        private const string SystemEventPrefix = "event://tizen.system.event.";
        private readonly object _gate = new object();
        private readonly string _menuId;
        private string _first;
        private int _events;

        /// <summary>Seconds the system had been up when the service started, if known.</summary>
        public double? StartedAfterBoot { get; }

        public LaunchRecord(string menuId, double? startedAfterBoot)
        {
            _menuId = menuId;
            StartedAfterBoot = startedAfterBoot;
        }

        /// <summary>The first launch request's origin, or null before any arrives.</summary>
        public string First { get { lock (_gate) return _first; } }
        public int Events { get { lock (_gate) return _events; } }

        public void Record(string operation, string uri, string caller)
        {
            string origin = Describe(operation, uri, caller);
            lock (_gate)
            {
                if (_first == null) _first = origin;
                if (operation == LaunchOnEvent) _events++;
            }
        }

        public static string Describe(string operation, string uri, string caller)
        {
            if (operation == LaunchOnEvent)
            {
                string name = uri ?? "";
                if (name.StartsWith(SystemEventPrefix, StringComparison.Ordinal)) name = name.Substring(SystemEventPrefix.Length);
                return "event " + (name.Length == 0 ? "(unnamed)" : name);
            }
            if (string.IsNullOrEmpty(caller)) return "system";
            return caller;
        }

        /// <summary>One line for Help &amp; details.</summary>
        public string Summary
        {
            get
            {
                string first = First;
                string started = StartedAfterBoot.HasValue
                    ? "service started " + LocalApi.Json(StartedAfterBoot) + "s after boot"
                    : "service start time unknown";
                return started + ", first launched by " + (first == null ? "nothing yet" : MenuName(first));
            }
        }

        private string MenuName(string origin) { return origin == _menuId ? "the menu" : origin; }

        /// <summary>
        /// Notes that sync is active in <paramref name="boot"/> (a <see cref="CurrentBoot"/>).
        /// Called after sync is saved active, so a failed note only leaves an older boot.
        /// </summary>
        public static void SyncActiveIn(string boot)
        {
            if (boot == null || SyncWasActiveIn(boot)) return;
            try { Preference.Set(SyncActiveBootKey, boot); }
            catch (Exception) { }
        }

        /// <summary>Whether sync was active in <paramref name="boot"/>; false when the boot is unknown.</summary>
        public static bool SyncWasActiveIn(string boot)
        {
            if (boot == null) return false;
            try { return Preference.Contains(SyncActiveBootKey) && Preference.Get<string>(SyncActiveBootKey) == boot; }
            catch (Exception) { return false; }
        }

        /// <summary>This boot: the kernel's boot ID, or else the boot time; null when neither can be read.</summary>
        public static string CurrentBoot() { return GetBootId() ?? GetBootTime(); }

        /// <summary>This boot's ID from the kernel; null where it can't be read.</summary>
        private static string GetBootId()
        {
            try
            {
                string id = System.IO.File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
                return id.Length == 0 ? null : id;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// When the TV booted, in whole seconds since 1970: the clock minus the
        /// uptime; null where the uptime can't be read. The uptime isn't affected
        /// by setting the clock, so if a TV were to set its clock between two
        /// starts in one boot, the second start would work out a different boot
        /// time and be taken for a new boot.
        /// </summary>
        private static string GetBootTime()
        {
            double? uptime = ReadSystemUptime();
            if (!uptime.HasValue) return null;
            double booted = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds - uptime.Value;
            return BootTimePrefix + Math.Round(booted).ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>Reads the first field of /proc/uptime; null where it is unavailable.</summary>
        public static double? ReadSystemUptime(string path = "/proc/uptime")
        {
            try
            {
                string text = System.IO.File.ReadAllText(path).Trim();
                int space = text.IndexOf(' ');
                if (space > 0) text = text.Substring(0, space);
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : (double?)null;
            }
            catch (Exception) { return null; }
        }
    }
}
