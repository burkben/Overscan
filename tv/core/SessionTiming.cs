using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TizenHueSync.Core
{
    // Used only on the sender thread. Publish immutable strings for the panel;
    // never include bridge responses, addresses or configuration values.
    internal sealed class SessionTiming
    {
        private readonly ISyncClock _clock;
        private readonly Action<string> _report, _log;
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, double> _seconds = new Dictionary<string, double>();
        private string _stage;
        private double _since;
        private readonly string _operation;

        public SessionTiming(ISyncClock clock, Action<string> report, Action<string> log, string operation = "start")
        { _clock = clock; _report = report; _log = log; _operation = operation; }

        public void Begin(string stage)
        {
            FinishStage();
            _stage = stage;
            _since = _clock.Now;
            _report((_operation == "start" ? "Starting: " : "Stopping: ") + stage);
        }

        public void Complete()
        {
            FinishStage();
            string report = "Last " + _operation + ": " + string.Join(", ", _order.Select(name =>
                name + " " + _seconds[name].ToString("F1", CultureInfo.InvariantCulture) + "s"));
            _report(report);
            _log(report);
        }

        private void FinishStage()
        {
            if (_stage == null) return;
            double seconds = Math.Max(0, _clock.Now - _since);
            if (!_seconds.ContainsKey(_stage)) { _order.Add(_stage); _seconds[_stage] = 0; }
            _seconds[_stage] += seconds;
            _log(_operation + " " + _stage + ": " + seconds.ToString("F3", CultureInfo.InvariantCulture) + "s");
            _stage = null;
        }
    }
}
