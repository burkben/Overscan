using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class AreaSelectionTests
    {
        static JArray Cases => (JArray)JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "fixtures", "area-listing.json")))["cases"];

        [Fact]
        public void ListingMatchesPythonRequestsResponsesAndErrors()
        {
            foreach (JToken fixture in Cases)
            {
                var handler = new ScriptedHttp { Respond = _ => ScriptedHttp.Json(fixture["payload"].ToString()) };
                using var client = new BridgeClient(NativeOracle.Config().Bridge, handler);
                if ((bool)fixture["failed"]) Assert.Throws<BridgeException>(() => client.Areas(CancellationToken.None));
                else NativeOracle.EqualJson(fixture["result"], client.Areas(CancellationToken.None));
                NativeOracle.EqualJson(fixture["requests"], new JArray(handler.Requests));
                Assert.Equal(new[] { true }, handler.Authenticated);
            }
        }

        [Fact]
        public void PickerSortsUsableAreasAndOnlyPublishesAnonymousDisplayData()
        {
            var resources = (JArray)Cases[0]["result"].DeepClone();
            resources.Add(new JObject { ["id"] = "invalid-id", ["metadata"] = new JObject { ["name"] = "Broken" } });
            resources.Add(new JObject { ["id"] = Guid.NewGuid().ToString(), ["channels"] = new JArray() });
            resources.Add(resources[0].DeepClone());
            var options = EntertainmentArea.FromBridge(resources);
            Assert.Equal(new[] { "Downstairs", "Upstairs" }, options.Select(a => a.Name));
            var json = JArray.Parse(EntertainmentArea.WriteList(options));
            Assert.All(json.Cast<JObject>(), obj => Assert.Equal(new[] { "id", "name", "lights", "layout" }, obj.Properties().Select(p => p.Name)));
            Assert.Equal(options.Select(a => a.Id), EntertainmentArea.ReadList(json.ToString()).Select(a => a.Id));
        }

        static string Seed(SyncConfiguration cfg) => new JObject { ["provisioning_id"] = Guid.NewGuid().ToString(),
            ["configuration"] = JObject.Parse(cfg.Serialize()) }.ToString();

        [Fact]
        public void EachTvKeepsItsAreaAcrossRestartAndPackageUpdates()
        {
            string upstairs = null, downstairs = null;
            var first = new ConfigurationStore(() => upstairs, s => upstairs = s);
            var second = new ConfigurationStore(() => downstairs, s => downstairs = s);
            var config = NativeOracle.Config();
            string initialSeed = Seed(config);
            first.Load(initialSeed);
            var selected = second.Load(initialSeed);
            selected.Area = new AreaSettings { Id = "00000000-0000-0000-0000-000000000099", Name = "Downstairs" };
            selected.Tv.AreaSelectedOnTv = true;
            second.Save(selected);
            string newSeed = Seed(config);
            Assert.Equal(config.Area.Id, first.Load(newSeed).Area.Id);
            Assert.Equal(selected.Area.Id, second.Load(newSeed).Area.Id);
            Assert.Equal("Downstairs", new ConfigurationStore(() => downstairs, s => downstairs = s).Load().Area.Name);
        }

        [Fact]
        public void PairingADifferentBridgeDoesNotCarryOverAnUnrelatedArea()
        {
            string saved = null;
            var store = new ConfigurationStore(() => saved, s => saved = s);
            var config = NativeOracle.Config();
            var selected = store.Load(Seed(config));
            selected.Area.Id = "00000000-0000-0000-0000-000000000099";
            selected.Tv.AreaSelectedOnTv = true;
            store.Save(selected);
            config.Bridge.Id = "001788fffe000002";
            var updated = store.Load(Seed(config));
            Assert.Equal(config.Area.Id, updated.Area.Id);
            Assert.False(updated.Tv.AreaSelectedOnTv);
        }

        [Fact]
        public void PanelCyclesInBothDirectionsAndKeepsLatestChoiceThroughOldReplies()
        {
            var areas = EntertainmentArea.FromBridge((JArray)Cases[0]["result"]);
            string json = EntertainmentArea.WriteList(areas);
            var choice = new PanelAreaChoice();
            choice.ReadStatus(areas[1].Id, areas[1].Name, json);
            var request = new Dictionary<string, string>();
            choice.WriteRequest(request.Add);
            Assert.Empty(request); // merely opening the panel changes nothing
            Assert.True(choice.Move(1));
            choice.ReadStatus(areas[1].Id, areas[1].Name, json); // stale poll reply
            choice.WriteRequest(request.Add);
            Assert.Equal(areas[0].Id, request["area_id"]); // quick BACK/retry retains intent
            Assert.Contains("Downstairs", choice.Label);
            Assert.True(choice.Move(-1));
            Assert.Equal(areas[1].Id, choice.Selected);
        }

        [Fact]
        public void EmptyListAndMissingSelectedAreaCanRecover()
        {
            var choice = new PanelAreaChoice();
            choice.ReadStatus(Guid.NewGuid().ToString(), "Removed", "[]");
            Assert.False(choice.Move(1));
            var areas = EntertainmentArea.FromBridge((JArray)Cases[0]["result"]);
            choice.ReadStatus(Guid.NewGuid().ToString(), "Removed", EntertainmentArea.WriteList(areas));
            Assert.True(choice.Move(1));
            Assert.Equal(areas[0].Id, choice.Selected);
        }
    }
}
