using System;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    /// <summary>
    /// Keep a local edit through delayed polls and a quick BACK. Once the
    /// service acknowledges the request that carried it, follow the service
    /// again so a later paired-client edit survives the next poll and exit.
    /// </summary>
    internal class PanelSettingChoice
    {
        private readonly string _key;
        private readonly Func<string, bool> _valid;
        private string _reported, _wanted;

        protected PanelSettingChoice(string key, string initial, Func<string, bool> valid)
        { _key = key; _reported = initial; _valid = valid; }

        public string Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted != null && _wanted != _reported; } }
        public void Select(string value)
        {
            if (!_valid(value)) throw new ArgumentException("Unknown " + _key + " choice.");
            _wanted = value;
        }
        public void ReadStatus(string value, string sent = null)
        {
            if (!_valid(value)) return;
            _reported = value;
            if (_wanted == sent && sent == value) _wanted = null;
        }
        public void WriteRequest(Action<string, string> add) { if (_wanted != null) add(_key, _wanted); }
    }

    internal sealed class PanelColourChoice : PanelSettingChoice
    {
        public PanelColourChoice() : base("colour_mode", ColourModes.Average, ColourModes.IsValid) { }
        public string Label
        {
            get { return (Selected == ColourModes.Dominant ? "Dominant" : "Average")
                    + (Pending ? " — applying" : " — selected"); }
        }
    }

    internal sealed class PanelResponseChoice : PanelSettingChoice
    {
        public PanelResponseChoice() : base("response_mode", ResponseModes.Default, ResponseModes.IsValid) { }
    }

    internal sealed class PanelBrightnessChoice : PanelSettingChoice
    {
        public PanelBrightnessChoice() : base("brightness", BrightnessLevels.Default, BrightnessLevels.IsValid) { }
    }

    internal sealed class PanelArtChoice : PanelSettingChoice
    {
        public PanelArtChoice() : base("art_mode_policy", ArtMode.KeepSyncing, ArtMode.IsValid) { }
    }

    internal sealed class PanelAfterSyncChoice : PanelSettingChoice
    {
        public PanelAfterSyncChoice() : base("after_sync", RestoreMode.Automatic, RestoreMode.IsValid) { }
    }

    internal sealed class PanelWakeChoice
    {
        private bool _reported;
        private bool? _wanted;
        public bool Selected { get { return _wanted ?? _reported; } }
        public bool Pending { get { return _wanted.HasValue && _wanted.Value != _reported; } }
        public void Select(bool resume) { _wanted = resume; }
        public void ReadStatus(string resume, string sent = null)
        {
            if (resume != "true" && resume != "false") return;
            _reported = resume == "true";
            if (_wanted == _reported && sent == resume) _wanted = null;
        }
        public void WriteRequest(Action<string, string> add) { if (_wanted.HasValue) add("resume_on_wake", _wanted.Value ? "true" : "false"); }
    }
}
