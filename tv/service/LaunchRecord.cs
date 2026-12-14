using System;
using System.Globalization;

namespace HueSyncProbe
{
    /// <summary>
    /// Records service startup and the first request separately. The menu
    /// may contact the service long after Tizen started it at boot.
    /// </summary>
    sealed class LaunchRecord
    {
        private const string BootTimePrefix = "boot-time:";
        public const string LaunchOnEvent = "http://tizen.org/appcontrol/operation/launch_on_event";
        private const string SystemEventPrefix = "event://tizen.system.event.";
        private readonly object _gate = new object();
        private readonly string _menuId;
        private string _first;
        private double? _firstMenuAt;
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

        public void Record(string operation, string uri, string caller, double? serviceSeconds = null)
        {
            string origin = Describe(operation, uri, caller);
            lock (_gate)
            {
                if (_first == null) _first = origin;
                if (caller == _menuId && !_firstMenuAt.HasValue && serviceSeconds >= 0)
                    _firstMenuAt = serviceSeconds;
                if (operation == LaunchOnEvent) _events++;
            }
        }

        // The first request can be from the menu even if the service has
        // already been running for minutes. Keep the actual interval.
        public string MenuTiming
        {
            get
            {
                lock (_gate)
                    return _firstMenuAt.HasValue
                        ? "First menu request " + _firstMenuAt.Value.ToString("F1", CultureInfo.InvariantCulture) + "s after service start"
                        : "";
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

        /// <summary>One line for Help.</summary>
        public string Summary
        {
            get
            {
                string first = First;
                string started = StartedAfterBoot.HasValue
                    ? "service started " + LocalApi.Json(StartedAfterBoot) + "s after boot"
                    : "service start time unknown";
                return started + (first == null ? ", no launch request yet" : ", first request from " + MenuName(first));
            }
        }

        private string MenuName(string origin) { return origin == _menuId ? "the menu" : origin; }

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
