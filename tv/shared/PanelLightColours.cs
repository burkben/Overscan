using System;
using System.Globalization;

namespace TizenHueSync.Panel
{
    // UI-only retention, bounded to one area and ten monotonic seconds.
    internal sealed class PanelLightColours
    {
        private string[] _colours = new string[0];
        private string _area;
        private double _expires;
        public void Clear() { _colours = new string[0]; _area = null; _expires = 0; }
        public void Read(string value, string area, double now)
        {
            if (_area != area) { Clear(); _area = area; }
            if (string.IsNullOrEmpty(value) || value.Length > 139) return;
            string[] colours = value.Split(',');
            if (colours.Length > 20) return;
            foreach (string colour in colours)
            {
                uint parsed;
                if (colour.Length != 6 || !uint.TryParse(colour, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed)) return;
            }
            _colours = colours; _expires = now + 10;
        }
        public string[] Current(double now) { return now < _expires ? (string[])_colours.Clone() : new string[0]; }
    }
}
