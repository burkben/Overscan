using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class SessionTests
    {
        sealed class FakeBridge : IBridgeClient
        {
            public readonly List<string> Trace = new List<string>();
            public readonly List<string> AreaTrace = new List<string>();
            public Action<string, CancellationToken> OnStep;
            public JArray AvailableAreas = new JArray();
            public readonly Dictionary<string, string[]> AreaLights = new Dictionary<string, string[]>();
            public readonly List<JObject[]> Restorations = new List<JObject[]>();
            public readonly List<string[]> Snapshots = new List<string[]>();
            public Func<string, JObject> ReadState;
            private void Step(string name, CancellationToken token)
            { token.ThrowIfCancellationRequested(); Trace.Add(name); OnStep?.Invoke(name, token); }
            public void VerifyIdentity(CancellationToken token) { Step("verify", token); }
            public JArray Areas(CancellationToken token) { Step("areas", token); return AvailableAreas; }
            public JObject Area(string id, CancellationToken token)
            {
                Step("area", token);
                AreaTrace.Add("read:" + id);
                return (JObject)(AvailableAreas.FirstOrDefault(a => (string)a["id"] == id)
                    ?? NativeOracle.Data["parsed"][0]["area"]).DeepClone();
            }
            public IReadOnlyList<string> LightIdsFor(JObject area, CancellationToken token)
            { Step("lights", token); return AreaLights.TryGetValue((string)area["id"], out string[] ids) ? ids : new[] { "off", "white", "colour" }; }
            public IReadOnlyList<JObject> LightStates(IReadOnlyList<string> ids, CancellationToken token)
            {
                Step("snapshot", token); Snapshots.Add(ids.ToArray());
                return ids.Select(id => (JObject)(ReadState == null
                    ? NativeOracle.Data["states"].First(state => (string)state["id"] == id)
                    : ReadState(id)).DeepClone()).ToArray();
            }
            public void SetTransitionTimeZero(IReadOnlyList<string> ids, CancellationToken token) { Step("transition", token); }
            public void SetStreaming(string id, bool start, CancellationToken token)
            { AreaTrace.Add((start ? "start:" : "stop:") + id); Step(start ? "start" : "stop", token); }
            public void RestoreLightStates(IReadOnlyList<JObject> states, CancellationToken token)
            {
                Step("restore", token);
                Restorations.Add(states.Select(state => (JObject)state.DeepClone()).ToArray());
            }
            public void Dispose() { Trace.Add("dispose"); }
        }

        static NativeSyncService Make(VirtualClock clock, FrameMailbox mailbox, FakeBridge bridge,
            Func<BridgeSettings, CancellationToken, IDtlsSession> connect, Action<SyncConfiguration> save = null)
        {
            var cfg = NativeOracle.Config();
            cfg.Bridge.HttpsPort = 12345; // no real discovery in virtual-clock tests
            return new NativeSyncService(cfg, mailbox, save ?? (_ => { }), clock: clock,
                makeBridge: (_, trust) => bridge, connect: connect);
        }

        static void Publish(FrameMailbox mailbox, double at)
        { mailbox.Publish(1, 1, Enumerable.Repeat((byte)90, 12).ToArray(), at); }

        static JArray AreaOptions()
        {
            var first = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            first["metadata"] = new JObject { ["name"] = "Upstairs" };
            var second = (JObject)first.DeepClone();
            second["id"] = "00000000-0000-0000-0000-000000000099";
            second["metadata"] = new JObject { ["name"] = "Downstairs" };
            return new JArray(first, second);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OnceASessionHasReadTheRoomItSaysWhetherAnyLightSitsAlongTheBottomEdge(bool lightUnderTheTv)
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            // The fixture room has lights along the top, down the sides and behind
            // the viewer, none along the bottom edge.
            var area = (JObject)NativeOracle.Data["parsed"][0]["area"].DeepClone();
            if (lightUnderTheTv)
                ((JArray)area["channels"]).Add(new JObject { ["channel_id"] = 40,
                    ["position"] = new JObject { ["x"] = 0.1, ["y"] = 1.0, ["z"] = -0.95 } });
            var bridge = new FakeBridge { AvailableAreas = new JArray(area) };
            var whileStreaming = new List<bool>();
            NativeSyncService sync = null;
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { whileStreaming.Add(sync.NeedsBottomZones(16, 9)); sync.SetEnabled(false); };
                return transport;
            });
            // Both picture sources ask this for every frame. Before the room is
            // known the answer keeps the bottom edge, so nothing is skipped early.
            Assert.True(sync.NeedsBottomZones(16, 9));
            clock.At(1.5, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(new[] { lightUnderTheTv }, whileStreaming);
        }

        [Theory]
        [InlineData("start")]
        [InlineData("playback")]
        public void AreaChangeStopsTheOriginalAreaBeforeStartingTheSelectedOne(string when)
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            var areas = AreaOptions();
            string oldId = (string)areas[0]["id"], newId = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            var saves = new List<string>();
            var connections = new List<RecordingDtls>();
            NativeSyncService sync = null;
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                connections.Add(transport);
                transport.AfterSend = () =>
                {
                    if (sync.AreaId == oldId) sync.SelectArea(newId);
                    else sync.SetEnabled(false);
                };
                return transport;
            }, cfg => saves.Add(cfg.Area.Id));
            sync.RefreshAreas(CancellationToken.None);
            Assert.DoesNotContain("start", bridge.Trace); // browsing does not take lights
            if (when == "start")
                bridge.OnStep = (step, token) =>
                {
                    if (step == "start" && sync.AreaId == oldId) sync.SelectArea(newId);
                };
            clock.At(1.5, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(new[] { "read:"+oldId, "start:"+oldId, "stop:"+oldId,
                "read:"+newId, "start:"+newId, "stop:"+newId }, bridge.AreaTrace);
            Assert.Single(bridge.Snapshots);
            Assert.Single(bridge.Restorations);
            NativeOracle.EqualJson(new JArray(new[] { "off", "white", "colour" }
                .Select(id => NativeOracle.Data["states"].First(state => (string)state["id"] == id))), new JArray(bridge.Restorations[0]));
            Assert.True(bridge.Trace.IndexOf("restore") > bridge.Trace.LastIndexOf("start"));
            Assert.Equal(newId, sync.AreaId);
            Assert.Equal("Downstairs", sync.AreaName);
            Assert.All(saves, id => Assert.Equal(newId, id));
            Assert.All(connections, transport => Assert.True(transport.Disposed));
        }

        [Fact]
        public void DisplayColorsDisappearImmediatelyOnAreaChangeAndStop()
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            var areas = AreaOptions();
            string oldId = (string)areas[0]["id"], newId = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            NativeSyncService sync = null;
            int checkedSessions = 0;
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                Assert.Empty(sync.LightColours);
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () =>
                {
                    if (transport.Sends.Count != 2) return;
                    Assert.NotEmpty(sync.LightColours);
                    if (sync.AreaId == oldId) sync.SelectArea(newId);
                    else sync.SetEnabled(false);
                    Assert.Empty(sync.LightColours);
                    checkedSessions++;
                };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None);
            clock.At(2, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(2, checkedSessions);
            Assert.Empty(sync.LightColours);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AreaHandoverRetainsSharedOriginalsAndRestoresOnlyExcludedLights(bool removingLamp)
        {
            var clock = new VirtualClock(); using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox(); Publish(mailbox, 0);
            JArray areas = AreaOptions(); string first = (string)areas[0]["id"], second = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            bridge.AreaLights[first] = removingLamp ? new[] { "white", "colour" } : new[] { "white" };
            bridge.AreaLights[second] = removingLamp ? new[] { "white" } : new[] { "white", "colour" };
            bool alreadyStreaming = false;
            bridge.ReadState = id =>
            {
                var state = (JObject)NativeOracle.Data["states"].First(item => (string)item["id"] == id).DeepClone();
                if (alreadyStreaming && id == "white") state["brightness"] = 99;
                return state;
            };
            NativeSyncService sync = null; int sessions = 0;
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () =>
                {
                    sessions++; alreadyStreaming = true;
                    if (sessions == 1) sync.SelectArea(second);
                    else
                    {
                        Assert.DoesNotContain(bridge.Restorations.SelectMany(batch => batch), state => (string)state["id"] == "white");
                        if (removingLamp) Assert.Equal("colour", (string)Assert.Single(Assert.Single(bridge.Restorations))["id"]);
                        sync.SetEnabled(false);
                    }
                };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None); clock.At(2, stop.Cancel); sync.Run(stop.Token);
            Assert.Equal(2, sessions);
            Assert.Equal(1, bridge.Snapshots.Count(batch => batch.Contains("white")));
            JObject restoredStrip = Assert.Single(bridge.Restorations.SelectMany(batch => batch).Where(state => (string)state["id"] == "white"));
            NativeOracle.EqualJson(NativeOracle.Data["states"].First(state => (string)state["id"] == "white"), restoredStrip);
            Assert.Single(bridge.Restorations.SelectMany(batch => batch).Where(state => (string)state["id"] == "colour"));
            Assert.Equal(2, bridge.Trace.Count(step => step == "dispose"));
        }

        [Theory]
        [InlineData("area")]
        [InlineData("start")]
        [InlineData("dtls")]
        [InlineData("stop")]
        [InlineData("cancel")]
        public void InterruptedAreaHandoverReleasesEveryOriginalBeforeRetryOrExit(string interruption)
        {
            var clock = new VirtualClock(); using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox(); Publish(mailbox, 0);
            JArray areas = AreaOptions(); string second = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            NativeSyncService sync = null; bool switching = false;
            bridge.OnStep = (step, token) =>
            {
                if (!switching || step != (interruption == "stop" || interruption == "cancel" ? "area" : interruption)) return;
                if (interruption == "stop") sync.SetEnabled(false);
                else if (interruption == "cancel") stop.Cancel();
                else { throw new BridgeException("Target failed."); }
                token.ThrowIfCancellationRequested();
            };
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                if (switching && interruption == "dtls") { throw new DtlsException("Target handshake failed."); }
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { switching = true; sync.SelectArea(second); };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None); clock.At(interruption == "dtls" ? 2 : .9, stop.Cancel); sync.Run(stop.Token);
            Assert.Single(bridge.Restorations);
            NativeOracle.EqualJson(new JArray(new[] { "off", "white", "colour" }
                .Select(id => NativeOracle.Data["states"].First(state => (string)state["id"] == id))), new JArray(bridge.Restorations[0]));
            Assert.Single(bridge.Snapshots);
            Assert.Equal("dispose", bridge.Trace.Last());
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void RapidAreaChoiceRetainsOriginalsUntilTheLatestAreaStops(bool returnToFirst, bool duringOldStop)
        {
            var clock = new VirtualClock(); using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox(); Publish(mailbox, 0);
            JArray areas = AreaOptions(); string first = (string)areas[0]["id"], second = (string)areas[1]["id"];
            var third = (JObject)areas[1].DeepClone(); third["id"] = "00000000-0000-0000-0000-000000000098"; areas.Add(third);
            string last = returnToFirst ? first : (string)third["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            NativeSyncService sync = null; bool switchedAgain = false; int sent = 0;
            bridge.OnStep = (step, token) =>
            {
                if (step == (duringOldStop ? "stop" : "area") && sync.AreaId == second && !switchedAgain)
                { switchedAgain = true; sync.SelectArea(last); token.ThrowIfCancellationRequested(); }
            };
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { if (++sent == 1) sync.SelectArea(second); else sync.SetEnabled(false); };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None); clock.At(2, stop.Cancel); sync.Run(stop.Token);
            Assert.Equal(2, sent); Assert.Equal(last, sync.AreaId);
            Assert.Single(bridge.Snapshots); Assert.Single(bridge.Restorations);
            NativeOracle.EqualJson(new JArray(new[] { "off", "white", "colour" }
                .Select(id => NativeOracle.Data["states"].First(state => (string)state["id"] == id))), new JArray(bridge.Restorations[0]));
            Assert.True(bridge.Trace.IndexOf("restore") > bridge.Trace.LastIndexOf("start"));
        }

        [Fact]
        public void ImmediateRoundTripAndLampReentryPreserveOnlyContinuouslyOwnedOriginals()
        {
            var clock = new VirtualClock(); using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox(); Publish(mailbox, 0);
            JArray areas = AreaOptions(); string first = (string)areas[0]["id"], second = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            bridge.AreaLights[first] = new[] { "white", "colour" }; bridge.AreaLights[second] = new[] { "white" };
            bridge.ReadState = id =>
            {
                var state = (JObject)NativeOracle.Data["states"].First(item => (string)item["id"] == id).DeepClone();
                if (id == "colour" && bridge.Restorations.Count != 0) state["brightness"] = 19;
                return state;
            };
            NativeSyncService sync = null; int sent = 0;
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () =>
                {
                    sent++;
                    if (sent == 1) { sync.SelectArea(second); sync.SelectArea(first); }
                    else if (sent == 2) { Assert.Empty(bridge.Restorations); sync.SelectArea(second); }
                    else if (sent == 3) sync.SelectArea(first);
                    else sync.SetEnabled(false);
                };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None); clock.At(3, stop.Cancel); sync.Run(stop.Token);
            Assert.Equal(4, sent); Assert.Equal(2, bridge.Snapshots.Count);
            Assert.Equal(new[] { "colour" }, bridge.Snapshots[1]);
            Assert.Equal(2, bridge.Restorations.Count);
            NativeOracle.EqualJson(NativeOracle.Data["states"].First(state => (string)state["id"] == "colour"), Assert.Single(bridge.Restorations[0]));
            JObject strip = bridge.Restorations[1].Single(state => (string)state["id"] == "white");
            NativeOracle.EqualJson(NativeOracle.Data["states"].First(state => (string)state["id"] == "white"), strip);
            Assert.Equal(19, (int)bridge.Restorations[1].Single(state => (string)state["id"] == "colour")["brightness"]);
        }

        [Fact]
        public void PendingHandoverReleasesBeforeMenuWaitAndSnapshotsAgainAfterClosing()
        {
            var clock = new VirtualClock(); using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox(); Publish(mailbox, 0);
            JArray areas = AreaOptions(); string second = (string)areas[1]["id"];
            var bridge = new FakeBridge { AvailableAreas = areas };
            NativeSyncService sync = null; bool held = false; int sent = 0;
            bridge.OnStep = (step, token) =>
            {
                if (step == "transition" && sync.AreaId == second && !held)
                { held = true; sync.Hold(8); }
            };
            bridge.ReadState = id =>
            {
                var state = (JObject)NativeOracle.Data["states"].First(item => (string)item["id"] == id).DeepClone();
                if (bridge.Restorations.Count != 0) state["brightness"] = 23;
                return state;
            };
            sync = Make(clock, mailbox, bridge, (_, token) =>
            {
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { if (++sent == 1) sync.SelectArea(second); else sync.SetEnabled(false); };
                return transport;
            });
            sync.RefreshAreas(CancellationToken.None);
            clock.At(1, () =>
            {
                Assert.Single(bridge.Restorations); Assert.Single(bridge.Snapshots);
                sync.Hold(0); Publish(mailbox, clock.Now);
            });
            clock.At(2, stop.Cancel); sync.Run(stop.Token);
            Assert.Equal(2, sent); Assert.Equal(2, bridge.Snapshots.Count);
            Assert.Equal(2, bridge.Restorations.Count);
            NativeOracle.EqualJson(new JArray(new[] { "off", "white", "colour" }
                .Select(id => NativeOracle.Data["states"].First(state => (string)state["id"] == id))), new JArray(bridge.Restorations[0]));
            Assert.All(bridge.Restorations[1], state => Assert.Equal(23, (int)state["brightness"]));
        }

        [Fact]
        public void ConcurrentFirstUseReadersCannotOverwriteTheFirstPersistedPin()
        {
            var clock = new VirtualClock();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            var cfg = NativeOracle.Config();
            cfg.Bridge.CertificateSha256 = null;
            NativeSyncService sync = null;
            int clients = 0;
            var pins = new List<string>();
            sync = new NativeSyncService(cfg, mailbox, c => pins.Add(c.Bridge.CertificateSha256), clock: clock,
                makeBridge: (_, trust) =>
                {
                    bool first = ++clients == 1;
                    var bridge = new FakeBridge { AvailableAreas = AreaOptions() };
                    bridge.OnStep = (step, token) =>
                    {
                        if (step != "verify") return;
                        if (first) sync.RefreshAreas(token); // another initially unpinned reader wins the race
                        trust.Verify(NativeOracle.Certificate(first ? "changed" : "bridge"));
                    };
                    return bridge;
                }, connect: (_, token) => throw new InvalidOperationException("Must not connect"));
            sync.Run(CancellationToken.None);
            Assert.Single(pins);
            Assert.Equal(BridgeTrust.Sha256(NativeOracle.Certificate("bridge")), cfg.Bridge.CertificateSha256);
            Assert.Equal("error", sync.State);
        }

        [Fact]
        public void FailedAreaPersistenceLeavesTheOriginalAreaSelected()
        {
            var clock = new VirtualClock();
            using var mailbox = new FrameMailbox();
            var bridge = new FakeBridge { AvailableAreas = AreaOptions() };
            var sync = Make(clock, mailbox, bridge, (_, token) => new RecordingDtls(clock),
                _ => throw new InvalidOperationException());
            sync.RefreshAreas(CancellationToken.None);
            string oldId = sync.AreaId;
            Assert.Throws<ConfigurationException>(() => sync.SelectArea((string)bridge.AvailableAreas[1]["id"]));
            Assert.Equal(oldId, sync.AreaId);
            Assert.True(sync.Control.Enabled);
            Assert.DoesNotContain("start", bridge.Trace);
        }

        [Fact]
        public void UnknownAreaCannotBeSelectedAndARefreshFailureKeepsTheSavedChoice()
        {
            var clock = new VirtualClock();
            using var mailbox = new FrameMailbox();
            var bridge = new FakeBridge { AvailableAreas = AreaOptions() };
            int saves = 0;
            var sync = Make(clock, mailbox, bridge, (_, token) => new RecordingDtls(clock), _ => saves++);
            sync.RefreshAreas(CancellationToken.None);
            string oldId = sync.AreaId;
            Assert.Throws<ConfigurationException>(() => sync.SelectArea("unknown"));
            bridge.OnStep = (step, token) => { if (step == "areas") throw new BridgeConnectionException("Could not reach the bridge."); };
            sync.RefreshAreas(CancellationToken.None);
            Assert.Equal(oldId, sync.AreaId);
            Assert.Equal(0, saves);
            Assert.Equal("Could not reach the bridge.", sync.AreasError);
            Assert.Equal(2, EntertainmentArea.ReadList(sync.AreasJson).Length);
        }

        [Fact]
        public void ASelectedAreaAlreadyInUseIsNeverStoppedOrModified()
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            var areas = AreaOptions();
            areas[1]["status"] = "active";
            var bridge = new FakeBridge { AvailableAreas = areas };
            var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException("Must not connect"));
            sync.RefreshAreas(CancellationToken.None);
            sync.SelectArea((string)areas[1]["id"]);
            clock.At(.8, stop.Cancel);
            sync.Run(stop.Token);
            Assert.DoesNotContain("start", bridge.Trace);
            Assert.DoesNotContain("stop", bridge.Trace);
            Assert.DoesNotContain("transition", bridge.Trace);
            Assert.Contains("already in use", sync.Error);
        }

        [Fact]
        public void AnotherActiveAreaOnTheSameBridgeIsNotTakenOver()
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            Publish(mailbox, 0);
            var areas = AreaOptions();
            areas[1]["status"] = "active";
            var bridge = new FakeBridge { AvailableAreas = areas };
            var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException("Must not connect"));
            clock.At(.8, stop.Cancel);
            sync.Run(stop.Token);
            Assert.DoesNotContain("transition", bridge.Trace);
            Assert.DoesNotContain("start", bridge.Trace);
            Assert.DoesNotContain("stop", bridge.Trace);
            Assert.Contains("other TV or device", sync.Error);
        }

        [Fact]
        public void ChangingColourModeDuringStreamingPersistsWithoutRestartingTheSession()
        {
            var clock = new VirtualClock();
            using var stop = new CancellationTokenSource();
            using var mailbox = new FrameMailbox();
            var red = ColourComparisonTests.Palette((255, 0, 0, 1));
            mailbox.Publish(1, 1, Enumerable.Repeat((byte)90, 12).ToArray(), 0,
                palettes: Enumerable.Repeat(red, 4).ToArray());
            var bridge = new FakeBridge();
            var dtls = new RecordingDtls(clock);
            var savedModes = new List<string>();
            var sync = Make(clock, mailbox, bridge, (_, token) => dtls, cfg => savedModes.Add(cfg.Tv.ColourMode));
            dtls.AfterSend = () =>
            {
                if (dtls.Sends.Count == 1) sync.SetColourMode(ColourModes.Dominant);
                else if (dtls.Sends.Count == 2) sync.SetColourMode(ColourModes.Average);
                else sync.SetEnabled(false);
            };
            clock.At(1.1, stop.Cancel);
            sync.Run(stop.Token);
            Assert.Equal(3, dtls.Sends.Count);
            Assert.Equal(1, bridge.Trace.Count(s => s == "start"));
            Assert.Equal(1, bridge.Trace.Count(s => s == "stop"));
            Assert.Equal(1, bridge.Trace.Count(s => s == "snapshot"));
            Assert.Equal(new[] { ColourModes.Dominant, ColourModes.Average, ColourModes.Average }, savedModes);
            // Sequence byte changes each packet; compare only the channel payload.
            string Payload(int i) => ((string)dtls.Sends[i]["message"]).Substring(104);
            Assert.NotEqual(Payload(0), Payload(1));
            Assert.Equal(Payload(0), Payload(2));
        }

        [Fact]
        public void InvalidColourModeCannotChangeOrPersistTheActiveChoice()
        {
            var clock = new VirtualClock();
            using var mailbox = new FrameMailbox();
            int saves = 0;
            var sync = Make(clock, mailbox, new FakeBridge(), (_, token) => new RecordingDtls(clock), _ => saves++);
            Assert.Throws<ConfigurationException>(() => sync.SetColourMode("unknown"));
            Assert.Equal(ColourModes.Average, sync.Control.ColourMode);
            Assert.Equal(0, saves);
        }

        [Fact]
        public void UnsavedColourChoiceStillAppliesAndReportsThePersistenceFailure()
        {
            var clock = new VirtualClock();
            using var mailbox = new FrameMailbox();
            var sync = Make(clock, mailbox, new FakeBridge(), (_, token) => new RecordingDtls(clock),
                _ => throw new InvalidOperationException("synthetic failure"));
            sync.SetColourMode(ColourModes.Dominant);
            Assert.Equal(ColourModes.Dominant, sync.Control.ColourMode);
            Assert.Contains("color choice could not be saved", sync.SettingsWarning);
        }

        [Fact]
        public void CancellationClosesDtlsStopsTheAreaAndRestoresTheOriginalSnapshot()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                var dtls = new RecordingDtls(clock) { OnDispose = () => bridge.Trace.Add("dtls-close") };
                var sync = Make(clock, mailbox, bridge, (_, token) => { bridge.Trace.Add("dtls"); return dtls; });
                clock.At(.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(new[] { "verify", "area", "areas", "lights", "snapshot", "transition", "start", "dtls", "dtls-close", "stop", "restore", "dispose" }, bridge.Trace);
                Assert.Single(dtls.Sends);
                Assert.True(dtls.Disposed);
                Assert.Equal("stopped", sync.State);
            }
        }

        [Fact]
        public void SwitchingOffDuringPlaybackReleasesImmediatelyAndPersistsTheSetting()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                var dtls = new RecordingDtls(clock);
                bool? persisted = null;
                var sync = Make(clock, mailbox, bridge, (_, token) => dtls, c => persisted = c.Output.Enabled);
                dtls.AfterSend = () => sync.SetEnabled(false);
                double restoredAt = -1;
                bridge.OnStep = (step, token) => { if (step == "restore") restoredAt = clock.Now; };
                clock.At(.8, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(false, persisted);
                Assert.Single(dtls.Sends);
                Assert.Equal(.35, restoredAt, 9);
                Assert.Contains("stop", bridge.Trace);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OnlyWarmsTheConnectionWhileHeldAndDoesNothingWithoutFreshCapture(bool holding)
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                var bridge = new FakeBridge();
                if (holding) Publish(mailbox, 0);
                var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException());
                if (holding) sync.Hold(2);
                clock.At(1, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(holding ? new[] { "verify", "dispose" } : Array.Empty<string>(), bridge.Trace);
            }
        }

        [Fact]
        public void BridgeWarmupOverlapsThePanelAndTimingsEndAtTheFirstSuccessfulSend()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                double snapshotAt = -1;
                var bridge = new FakeBridge { OnStep = (step, token) =>
                {
                    if (step == "snapshot") snapshotAt = clock.Now;
                    double duration = step == "verify" ? .7 : step == "start" ? .25 : .1;
                    clock.Advance(clock.Now + duration);
                } };
                var dtls = new RecordingDtls(clock) { AfterSend = () => clock.Advance(clock.Now + .02) };
                var sync = Make(clock, mailbox, bridge, (_, token) =>
                {
                    clock.Advance(clock.Now + .4);
                    return dtls;
                });
                sync.Hold(8);
                clock.At(1.5, () =>
                {
                    Assert.Equal(new[] { "verify" }, bridge.Trace);
                    sync.Hold(0);
                });
                clock.At(3.05, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(1.8, snapshotAt, 9); // includes the bridge-wide busy-area read
                Assert.Single(dtls.Sends);
                Assert.Equal(3.0, (double)dtls.Sends[0]["at"], 9);
                Assert.Equal("Last start: bridge 0.7s, panel 0.8s, area read 0.3s, snapshot 0.1s, prepare 0.1s, area start 0.6s, DTLS 0.4s, first frame 0.0s",
                    sync.StartupReport);
                Assert.Equal("Last stop: DTLS close 0.0s, area stop 0.1s, restore 0.1s", sync.ShutdownReport);
            }
        }

        [Fact]
        public void PanelOpenedDuringSnapshotPreventsWritesAndTakesANewSnapshotAfterRelease()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                var dtls = new RecordingDtls(clock);
                var sync = Make(clock, mailbox, bridge, (_, token) => dtls);
                int snapshots = 0;
                bridge.OnStep = (step, token) =>
                {
                    if (step == "snapshot" && ++snapshots == 1) sync.Hold(8);
                    if (step == "transition") Assert.Equal(2, snapshots);
                };
                clock.At(.5, () =>
                {
                    Assert.Equal(new[] { "verify", "area", "areas", "lights", "snapshot" }, bridge.Trace);
                    sync.Hold(8); // a renewed lease must still block every write
                });
                clock.At(1, () => sync.Hold(0));
                clock.At(1.4, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(2, snapshots);
                Assert.Single(dtls.Sends);
                Assert.Equal(1.35, (double)dtls.Sends[0]["at"], 9);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OffDoesNotWriteToTheBridgeEvenWithFreshCapture(bool afterWarmup)
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException());
                sync.Hold(8);
                if (afterWarmup) clock.At(.2, () => sync.SetEnabled(false));
                else sync.SetEnabled(false);
                clock.At(.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(afterWarmup ? new[] { "verify", "dispose" } : Array.Empty<string>(), bridge.Trace);
            }
        }

        [Fact]
        public void LostCaptureDuringTransitionRestoresWithoutWaitingIndefinitely()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge { OnStep = (step, token) =>
                {
                    if (step == "transition") clock.Advance(4);
                    if (step == "restore") Assert.Equal(4, clock.Now);
                } };
                var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException());
                clock.At(4.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.DoesNotContain("start", bridge.Trace);
                Assert.Contains("restore", bridge.Trace);
                Assert.DoesNotContain("Last start:", sync.StartupReport);
            }
        }

        [Fact]
        public void HandshakeFailureStillReturnsTheLights()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                int attempts = 0;
                var sync = Make(clock, mailbox, bridge, (_, token) => { attempts++; throw new DtlsException("synthetic failure"); });
                clock.At(2.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(3, attempts);
                Assert.Equal(new[] { "stop", "restore", "dispose" }, bridge.Trace.TakeLast(3));
            }
        }

        [Fact]
        public void AmbiguousStartFailureIsStoppedAndRestored()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge { OnStep = (step, token) =>
                    { if (step == "start") throw new BridgeConnectionException("start response lost"); } };
                var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException());
                clock.At(.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.Equal(new[] { "stop", "restore", "dispose" }, bridge.Trace.TakeLast(3));
            }
        }

        [Fact]
        public void CancellationAfterTransitionWriteRestoresEvenWithoutStarting()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge { OnStep = (step, token) => { if (step == "transition") stop.Cancel(); } };
                Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException()).Run(stop.Token);
                Assert.DoesNotContain("start", bridge.Trace);
                Assert.DoesNotContain("stop", bridge.Trace);
                Assert.Contains("restore", bridge.Trace);
            }
        }

        [Fact]
        public void CertificateMismatchIsFatalAndNeverRetried()
        {
            var clock = new VirtualClock();
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge { OnStep = (step, token) =>
                    { if (step == "verify") throw new BridgeIdentityException("changed certificate"); } };
                var sync = Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException());
                sync.Run(CancellationToken.None);
                Assert.Equal(new[] { "verify", "dispose" }, bridge.Trace);
                Assert.Equal("error", sync.State);
            }
        }

        [Fact]
        public void IncomingVideoDoesNotBypassReconnectBackoff()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                for (int i = 1; i < 40; i++)
                { double at = i * .1; clock.At(at, () => Publish(mailbox, at)); }
                var attempts = new List<double>();
                var bridge = new FakeBridge { OnStep = (step, token) =>
                {
                    if (step == "verify") { attempts.Add(clock.Now); throw new BridgeException("synthetic failure"); }
                } };
                clock.At(3.1, stop.Cancel);
                Make(clock, mailbox, bridge, (_, token) => throw new InvalidOperationException()).Run(stop.Token);
                Assert.Equal(new[] { 0.0, 1.0, 3.0 }, attempts);
            }
        }

        [Fact]
        public void FailedPowerPersistenceStillSwitchesOffLikePython()
        {
            using (var mailbox = new FrameMailbox())
            {
                var sync = Make(new VirtualClock(), mailbox, new FakeBridge(), (_, token) => null,
                    _ => throw new InvalidOperationException());
                sync.SetEnabled(false);
                Assert.Equal((bool)NativeOracle.Data["power_persistence_failure"]["enabled"], sync.Control.Enabled);
                Assert.NotEmpty(sync.SettingsWarning);
            }
        }

        [Fact]
        public void OffCancelsTheNetworkBeforeEnteringPotentiallySlowPreferenceStorage()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                Publish(mailbox, 0);
                var bridge = new FakeBridge();
                var dtls = new RecordingDtls(clock);
                CancellationToken session = CancellationToken.None;
                bool saved = false;
                var sync = Make(clock, mailbox, bridge, (_, token) => { session = token; return dtls; }, config =>
                {
                    Assert.True(session.IsCancellationRequested);
                    saved = true;
                });
                dtls.AfterSend = () => sync.SetEnabled(false);
                clock.At(.5, stop.Cancel);
                sync.Run(stop.Token);
                Assert.True(saved);
                Assert.Contains("restore", bridge.Trace);
            }
        }
    }
}
