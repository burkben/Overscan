using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    /// <summary>
    /// Preserve the user's latest choice through polling, retries and a quick BACK.
    /// A matching reply retires the choice so later phone changes remain authoritative.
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
        {
            if (!ColourModes.IsValid(mode)) return;
            _reported = mode;
            if (_wanted == mode) _wanted = null;
        }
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
        public void ReadStatus(string mode)
        {
            if (!ResponseModes.IsValid(mode)) return;
            _reported = mode;
            if (_wanted == mode) _wanted = null;
        }
        public void WriteRequest(Action<string, string> add) { if (_wanted != null) add("response_mode", _wanted); }
    }

    /// <summary>Keep a brightness choice pending until acknowledged, then follow shared TV/phone state.</summary>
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
        public void ReadStatus(string level)
        {
            if (!BrightnessLevels.IsValid(level)) return;
            _reported = level;
            if (_wanted == level) _wanted = null;
        }
        public void WriteRequest(Action<string, string> add) { if (_wanted != null) add("brightness", _wanted); }
    }
}
