using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>Public area identity and bounded, anonymous channel geometry for the panel.</summary>
    public sealed class EntertainmentArea
    {
        [JsonProperty("id")] public string Id { get; }
        [JsonProperty("name")] public string Name { get; }
        [JsonProperty("lights", NullValueHandling = NullValueHandling.Ignore)] public int? Lights { get; }
        [JsonProperty("layout", NullValueHandling = NullValueHandling.Ignore)] public double[][] Layout { get; }
        [JsonIgnore] internal StripCalibration Calibration { get; private set; }
        [JsonConstructor]
        public EntertainmentArea(string id, string name, int? lights = null, double[][] layout = null)
        {
            Id = id; Name = name;
            if (lights >= 0 && lights <= HueStreamEncoder.MaxChannels) Lights = lights;
            if (layout != null && layout.Length > 0 && layout.Length <= HueStreamEncoder.MaxChannels
                && layout.All(p => p != null && p.Length == 2 && p.All(SyncConfiguration.Finite)))
                Layout = layout.Select(p => p.Select(v => Math.Round(Math.Max(-1, Math.Min(1, v)), 2)).ToArray()).ToArray();
        }

        internal static EntertainmentArea[] FromBridge(JArray resources, string calibrationFit = null,
            int hCount = StripCalibration.LegacyHorizontalZones, int vCount = StripCalibration.LegacyVerticalZones)
        {
            var result = new List<EntertainmentArea>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken resource in resources)
            {
                if (!(resource is JObject area)) continue;
                string id = (string)area["id"];
                if (!Guid.TryParseExact(id, "D", out _) || ids.Contains(id)) continue;
                Channel[] channels;
                try { channels = BridgeClient.ParseChannels(area); }
                catch (BridgeException) { continue; }
                string name = (string)area["metadata"]?["name"];
                name = string.IsNullOrWhiteSpace(name) ? "Unnamed area" : name.Replace('\n', ' ').Replace('\r', ' ').Trim();
                if (name.Length > 64) name = name.Substring(0, 64);
                ids.Add(id);
                result.Add(new EntertainmentArea(id, name, (area["light_services"] as JArray)?.Count,
                    channels.OrderBy(c => c.ChannelId).Select(c => new[] { c.X, c.Y }).ToArray())
                {
                    Calibration = calibrationFit == null ? null : StripCalibration.FromChannels(id, channels, calibrationFit, hCount, vCount)
                });
            }
            result.Sort((a, b) =>
            {
                int order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                return order != 0 ? order : StringComparer.Ordinal.Compare(a.Id, b.Id);
            });
            return result.ToArray();
        }

        public static EntertainmentArea[] ReadList(string json)
        {
            if (string.IsNullOrEmpty(json)) return new EntertainmentArea[0];
            return JsonConvert.DeserializeObject<EntertainmentArea[]>(json,
                new JsonSerializerSettings { MaxDepth = 8, TypeNameHandling = TypeNameHandling.None }) ?? new EntertainmentArea[0];
        }
        internal static string WriteList(EntertainmentArea[] areas) { return JsonConvert.SerializeObject(areas); }
    }
}
