using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TizenHueSync.Core
{
    /// <summary>Only public area identity/name crosses to the TV panel.</summary>
    public sealed class EntertainmentArea
    {
        [JsonProperty("id")] public string Id { get; }
        [JsonProperty("name")] public string Name { get; }
        [JsonConstructor]
        public EntertainmentArea(string id, string name) { Id = id; Name = name; }

        internal static EntertainmentArea[] FromBridge(JArray resources)
        {
            var result = new List<EntertainmentArea>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken resource in resources)
            {
                if (!(resource is JObject area)) continue;
                string id = (string)area["id"];
                if (!Guid.TryParseExact(id, "D", out _) || ids.Contains(id)) continue;
                try { BridgeClient.ParseChannels(area); }
                catch (BridgeException) { continue; }
                string name = (string)area["metadata"]?["name"];
                name = string.IsNullOrWhiteSpace(name) ? "Unnamed area" : name.Replace('\n', ' ').Replace('\r', ' ').Trim();
                if (name.Length > 64) name = name.Substring(0, 64);
                ids.Add(id);
                result.Add(new EntertainmentArea(id, name));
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
