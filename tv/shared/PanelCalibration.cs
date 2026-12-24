using System;
using System.Linq;
using Newtonsoft.Json;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    /// <summary>Local alignment draft and explicit save acknowledgment for the strip screen.</summary>
    internal sealed class PanelCalibration
    {
        private StripCalibration _reported;
        private string _pending;
        public StripCalibration Draft { get; private set; }
        public bool Active { get; private set; }
        public bool Saved { get; private set; }
        public bool Available { get { return _reported != null; } }
        public bool Saving { get { return _pending != null; } }

        public bool ReadStatus(string json, bool active, string areaId, string sentSave = null, bool success = true)
        {
            StripCalibration profile = null;
            if (!string.IsNullOrEmpty(json))
            {
                profile = JsonConvert.DeserializeObject<StripCalibration>(json,
                    new JsonSerializerSettings { MaxDepth = 8, TypeNameHandling = TypeNameHandling.None });
                profile?.Validate();
                if (profile != null && !string.Equals(profile.AreaId, areaId, StringComparison.OrdinalIgnoreCase)) profile = null;
            }
            if (!SameIdentity(Draft ?? _reported, profile)) Cancel();
            _reported = profile;
            Active = active;
            if (_pending == null || sentSave != _pending) return false;
            if (!success || profile == null || !SameProfile(Draft, profile))
            {
                if (success || profile != null && SameProfile(Draft, profile)) return false;
                // The service answered this save with an error and still reports
                // another alignment: it was refused. Stop resending it, and give
                // the remote back so the user can try again or leave.
                _pending = null;
                return false;
            }
            _pending = null; Draft = null; Saved = true;
            return true;
        }

        private static bool SameIdentity(StripCalibration a, StripCalibration b)
        {
            return a == null && b == null || a != null && b != null && string.Equals(a.AreaId, b.AreaId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.LightId, b.LightId, StringComparison.OrdinalIgnoreCase) && a.ChannelIds.SequenceEqual(b.ChannelIds);
        }
        private static bool SameProfile(StripCalibration a, StripCalibration b)
        { return SameIdentity(a, b) && a != null && a.Positions.SequenceEqual(b.Positions)
                && a.HorizontalZones == b.HorizontalZones && a.VerticalZones == b.VerticalZones; }

        public void Begin()
        {
            if (_reported == null) throw new InvalidOperationException("No strip is available to calibrate.");
            Draft = _reported.Clone(); _pending = null; Saved = false;
        }
        public void Cancel() { Draft = null; _pending = null; Saved = false; }
        public void Move(int section, double amount)
        {
            if (Draft == null || Saving) return;
            var positions = Draft.Positions.Select((p, i) => section < 0 || section == i ? StripCalibration.Wrap(p + amount) : p).ToArray();
            Draft = new StripCalibration(Draft.AreaId, Draft.LightId, Draft.ChannelIds, positions, Draft.HorizontalZones, Draft.VerticalZones);
        }
        public void Reverse()
        {
            if (Draft == null || Saving) return;
            Draft = new StripCalibration(Draft.AreaId, Draft.LightId, Draft.ChannelIds,
                Draft.Positions.Select(p => StripCalibration.Wrap(2 * Draft.Positions[0] - p)).ToArray(),
                Draft.HorizontalZones, Draft.VerticalZones);
        }
        public void Save()
        {
            if (Draft == null) return;
            Draft.Validate();
            _pending = JsonConvert.SerializeObject(Draft);
        }
        public string WriteRequest(Action<string, string> add, bool preview)
        {
            if (preview && Draft != null) add("calibration_preview", "true");
            if (_pending != null) add("calibration_save", _pending);
            return _pending;
        }
    }

    internal sealed partial class PanelNavigation
    {
        public int CalibrationFocus { get; private set; }
        public int CalibrationSection { get; private set; } = -1;
        public void CalibrationSaved()
        { if (Page == PanelPage.Calibration) { Page = PanelPage.Help; HelpFocus = HelpCalibration; } }
        public void CalibrationUnavailable()
        { if (Page == PanelPage.Calibration) { Page = PanelPage.Help; HelpFocus = HelpCalibration; } }

        private PanelAction HandleCalibration(PanelKey key, PanelViewState state)
        {
            if (key == PanelKey.Back)
            {
                state.Calibration.Cancel(); Page = PanelPage.Help; HelpFocus = HelpCalibration;
                return new PanelAction(PanelActionKind.Preview);
            }
            if (state.Calibration.Draft == null) { CalibrationUnavailable(); return new PanelAction(PanelActionKind.Preview); }
            if (state.Calibration.Saving) return new PanelAction();
            if (key == PanelKey.Up || key == PanelKey.Down)
                CalibrationFocus = Clamp(CalibrationFocus + (key == PanelKey.Up ? -1 : 1), 3);
            else if (key == PanelKey.Left || key == PanelKey.Right)
            {
                int direction = key == PanelKey.Left ? -1 : 1;
                if (CalibrationFocus == 0)
                    CalibrationSection = Math.Max(-1, Math.Min(state.Calibration.Draft.ChannelIds.Length - 1, CalibrationSection + direction));
                else if (CalibrationFocus == 1) state.Calibration.Move(CalibrationSection, direction * .005);
            }
            else if (key == PanelKey.Accept)
            {
                if (CalibrationFocus == 0) CalibrationFocus = 1;
                else if (CalibrationFocus == 2) state.Calibration.Reverse();
                else if (CalibrationFocus == 3 && state.CanConfigure)
                { state.Calibration.Save(); return new PanelAction(PanelActionKind.CalibrationSave); }
            }
            return new PanelAction();
        }
    }
}
