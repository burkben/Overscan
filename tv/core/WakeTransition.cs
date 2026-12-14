using System;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>
    /// Blend from the room as found at wake to the live, fully rendered
    /// picture. Work in the RGB values sent to Hue, after the user's brightness
    /// and response choices. Never feed the blend back into the color follower.
    /// </summary>
    internal sealed class WakeTransition
    {
        internal const double Duration = 1.5;
        private readonly double[][] _from, _mixed;
        private double? _last;
        private double _elapsed;

        internal WakeTransition(double[][] from)
        {
            _from = from;
            _mixed = new double[from.Length][];
            for (int i = 0; i < from.Length; i++) _mixed[i] = new double[3];
        }

        internal bool Complete { get { return _elapsed >= Duration; } }
        internal void Pause() { _last = null; }

        internal double[][] Blend(double[][] target, double? now)
        {
            if (now.HasValue && _last.HasValue) _elapsed += Math.Max(0, now.Value - _last.Value);
            _last = now;
            if (Complete) return target;
            double t = _elapsed / Duration;
            double weight = t * t * (3 - 2 * t);
            for (int i = 0; i < _mixed.Length; i++)
                for (int j = 0; j < 3; j++)
                    _mixed[i][j] = _from[i][j] + (target[i][j] - _from[i][j]) * weight;
            return _mixed;
        }

        // Resolve by ID, never list order. A gradient strip can have several
        // channels but only one light snapshot. Missing and off lamps start dark.
        internal static double[][] StartingColours(Channel[] channels, IReadOnlyList<string> ids,
            IReadOnlyList<JObject> states, IBridgeClient bridge, CancellationToken token)
        {
            var lit = new Dictionary<string, double[]>();
            foreach (var state in states)
            {
                if (state?["id"]?.Type != JTokenType.String || state["on"]?.Type != JTokenType.Boolean
                    || !(bool)state["on"]) continue;
                double level = Number(state["brightness"]) / 100;
                if (level > 0 && level <= 1) lit[(string)state["id"]] = LampColour(state, level);
            }
            var result = new double[channels.Length][];
            IReadOnlyDictionary<string, string> renderers = null;
            for (int i = 0; i < channels.Length; i++)
            {
                string id = ids.Count == 1 ? ids[0] : channels[i].Light;
                if (lit.Count > 0 && !string.IsNullOrEmpty(id) && !Contains(ids, id))
                {
                    if (renderers == null) renderers = bridge.RendererLights(token);
                    renderers.TryGetValue(id, out id);
                }
                result[i] = id != null && lit.TryGetValue(id, out var colour) ? colour : new double[3];
            }
            return result;
        }

        private static bool Contains(IReadOnlyList<string> ids, string id)
        {
            for (int i = 0; i < ids.Count; i++) if (ids[i] == id) return true;
            return false;
        }

        private static double Number(JToken value)
        {
            return value?.Type == JTokenType.Float || value?.Type == JTokenType.Integer ? (double)value : 0;
        }

        // Approximate the reported lamp state, never an optical measurement.
        // A valid color temperature takes precedence just as it does on restore.
        private static double[] LampColour(JObject state, double level)
        {
            var xy = state["xy"] as JObject;
            double x = Number(xy?["x"]), y = Number(xy?["y"]);
            double mirek = Number(state["mirek"]);
            if (mirek >= 40 && mirek <= 599)
            {
                // Kang et al. (2002) Planckian locus, u = 1000 / kelvin.
                double u = mirek / 1000;
                x = u >= .25 ? ((-.2661239 * u - .2343589) * u + .8776956) * u + .179910
                    : ((-3.0258469 * u + 2.1070379) * u + .2226347) * u + .240390;
                y = u >= 1000.0 / 2222 ? ((-1.1063814 * x - 1.3481102) * x + 2.18555832) * x - .20219683
                    : u >= .25 ? ((-.9549476 * x - 1.37418593) * x + 2.09137015) * x - .16748867
                    : ((3.081758 * x - 5.8733867) * x + 3.75112997) * x - .37001483;
            }
            if (!(x > 0 && y > 0 && x + y <= 1)) return new[] { level, level, level };
            var rgb = HueGamut.FromXyz(x, y, 1 - x - y);
            double peak = Math.Max(rgb.R, Math.Max(rgb.G, rgb.B));
            if (!(peak > 0)) return new double[3];
            return new[] { level * Colour.LinearToSrgb(rgb.R / peak), level * Colour.LinearToSrgb(rgb.G / peak),
                level * Colour.LinearToSrgb(rgb.B / peak) };
        }
    }
}
