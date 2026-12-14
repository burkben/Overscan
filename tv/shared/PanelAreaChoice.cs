using System;
using System.Collections.Generic;
using TizenHueSync.Core;

namespace TizenHueSync.Panel
{
    internal sealed class PanelAreaChoice
    {
        private EntertainmentArea[] _areas = new EntertainmentArea[0];
        private string _reported, _reportedName = "Entertainment area", _wanted;
        public bool HasAreas { get { return _areas.Length > 0; } }
        public string Selected { get { return _wanted ?? _reported; } }
        public IReadOnlyList<EntertainmentArea> Areas { get { return _areas; } }
        public bool Pending { get { return _wanted != null && _wanted != _reported; } }
        public string SelectedName
        {
            get { return Array.Find(_areas, a => a.Id == Selected)?.Name ?? _reportedName; }
        }
        public bool Select(string id)
        {
            if (!Array.Exists(_areas, a => a.Id == id)) return false;
            _wanted = id;
            return true;
        }
        public string Label
        {
            get
            {
                int index = Array.FindIndex(_areas, a => a.Id == Selected);
                string name = index >= 0 ? _areas[index].Name : _reportedName;
                if (name.Length > 38) name = name.Substring(0, 37) + "…";
                return "Area: " + name + (index >= 0 ? "  (" + (index + 1) + "/" + _areas.Length + ")" : "")
                    + (_wanted != null && _wanted != _reported ? " — applying" : "");
            }
        }
        public bool Move(int direction)
        {
            if (!HasAreas) return false;
            int index = Array.FindIndex(_areas, a => a.Id == Selected);
            index = index < 0 ? (direction < 0 ? _areas.Length - 1 : 0)
                : (index + (direction < 0 ? -1 : 1) + _areas.Length) % _areas.Length;
            _wanted = _areas[index].Id;
            return true;
        }
        public void ReadStatus(string id, string name, string json, string sent = null)
        {
            var areas = EntertainmentArea.ReadList(json);
            if (Array.Exists(areas, a => a == null || !Guid.TryParseExact(a.Id, "D", out _) || string.IsNullOrEmpty(a.Name)))
                throw new ArgumentException("Invalid entertainment area list.");
            _areas = areas;
            _reported = id;
            if (_wanted == sent && sent == id) _wanted = null;
            _reportedName = string.IsNullOrEmpty(name) ? "Entertainment area" : name;
            // A refreshed list may remove a deleted area. Stop re-sending that
            // stale choice so the user can select an available replacement.
            if (_wanted != null && HasAreas && !Array.Exists(_areas, a => a.Id == _wanted)) _wanted = null;
        }
        public void WriteRequest(Action<string, string> add)
        { if (_wanted != null) add("area_id", _wanted); }
    }
}
