using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    /// <summary>
    /// Preserve the user's latest choice through polling, retries and a quick BACK.
    /// Repeating an explicit choice is idempotent; old replies cannot undo it.
    /// Opening the panel without making a choice never overwrites saved settings.
    /// </summary>
    internal sealed class PanelColourChoice
    {
        private string _reported = ColourModes.Average;
        private string _wanted;
        public string Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted != null && _wanted != _reported; } }
        public string Label
        {
            get { return (Selected == ColourModes.Dominant ? "Dominant" : "Average")
                    + (_wanted != null && _wanted != _reported ? " — applying" : " — selected"); }
        }
        public void Select(string mode)
        {
            if (!ColourModes.IsValid(mode)) throw new ArgumentException("Unknown color choice.");
            _wanted = mode;
        }
        public void ReadStatus(string mode)
        { if (ColourModes.IsValid(mode)) _reported = mode; }
        public void WriteRequest(Action<string, string> add)
        { if (_wanted != null) add("colour_mode", _wanted); }
    }

    internal sealed class PanelResponseChoice
    {
        private string _reported = ResponseModes.Default, _wanted;
        public string Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted != null && _wanted != _reported; } }
        public void Select(string mode)
        {
            if (!ResponseModes.IsValid(mode)) throw new ArgumentException("Unknown response choice.");
            _wanted = mode;
        }
        public void ReadStatus(string mode) { if (ResponseModes.IsValid(mode)) _reported = mode; }
        public void WriteRequest(Action<string, string> add) { if (_wanted != null) add("response_mode", _wanted); }
    }

    /// <summary>The same latest-choice-wins contract for the brightness level.</summary>
    internal sealed class PanelBrightnessChoice
    {
        private string _reported = BrightnessLevels.Default, _wanted;
        public string Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted != null && _wanted != _reported; } }
        public void Select(string level)
        {
            if (!BrightnessLevels.IsValid(level)) throw new ArgumentException("Unknown brightness choice.");
            _wanted = level;
        }
        public void ReadStatus(string level) { if (BrightnessLevels.IsValid(level)) _reported = level; }
        public void WriteRequest(Action<string, string> add) { if (_wanted != null) add("brightness", _wanted); }
    }

    /// <summary>
    /// The same contract for resume on wake: whether sync starts again by
    /// itself when the TV's screen comes back. The lights are released when
    /// the screen turns off either way.
    /// </summary>
    internal sealed class PanelWakeChoice
    {
        private bool _reported;
        private bool? _wanted;
        public bool Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted.HasValue && _wanted.Value != _reported; } }
        public void Select(bool resume) { _wanted = resume; }
        public void ReadStatus(string resume) { if (resume == "true" || resume == "false") _reported = resume == "true"; }
        public void WriteRequest(Action<string, string> add) { if (_wanted.HasValue) add("resume_on_wake", _wanted.Value ? "true" : "false"); }
    }
}
