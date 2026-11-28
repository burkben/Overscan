using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelDisplayDataTests
    {
        private const string Area = "00000000-0000-0000-0000-000000000001";
        [Fact]
        public void OldAreaRepliesAndMalformedOptionalGeometryDegradeToNoMap()
        {
            var old = EntertainmentArea.ReadList("[{\"id\":\"" + Area + "\",\"name\":\"Room\"}]")[0];
            Assert.Null(old.Lights); Assert.Null(old.Layout);
            Assert.Null(new EntertainmentArea(Area, "Room", -1, new[] { new[] { double.NaN, 0.0 } }).Layout);
            Assert.Null(new EntertainmentArea(Area, "Room", 22, new[] { new[] { 0.0 } }).Lights);
            Assert.Null(new EntertainmentArea(Area, "Room", 2, Enumerable.Range(0,21).Select(_ => new[] { 0.0, 0.0 }).ToArray()).Layout);
            var clamped = new EntertainmentArea(Area,"Room",2,new[] { new[] { -2.0, .12345 }, new[] { .998, 3.0 } });
            Assert.Equal(new[] { -1.0, .12 }, clamped.Layout[0]); Assert.Equal(new[] { 1.0, 1.0 }, clamped.Layout[1]);
        }
        [Fact]
        public void AreaLayoutSortsChannelsAndDoesNotIncludeBridgeResourceIdentifiers()
        {
            var resource = JObject.Parse(@"{""id"":""00000000-0000-0000-0000-000000000001"",""metadata"":{""name"":""Room""},
                ""light_services"":[{""rid"":""private-light-resource""},{""rid"":""another-private-resource""}],
                ""channels"":[{""channel_id"":9,""position"":{""x"":0.5,""y"":-1}}, {""channel_id"":2,""position"":{""x"":-0.75,""y"":1}}]}");
            var area = EntertainmentArea.FromBridge(new JArray(resource))[0];
            Assert.Equal(2,area.Lights); Assert.Equal(new[] { -.75, 1.0 }, area.Layout[0]);
            string json = EntertainmentArea.WriteList(new[] { area });
            Assert.DoesNotContain("private",json); Assert.DoesNotContain("channel_id",json);
            Assert.Equal(area.Layout[1],EntertainmentArea.ReadList(json)[0].Layout[1]);
            var many = Enumerable.Range(0,12).Select(i => new EntertainmentArea(Area,new string('W',64),20,
                Enumerable.Range(0,20).Select(n => new[] { n / 20.0, -n / 20.0 }).ToArray())).ToArray();
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(EntertainmentArea.WriteList(many)) < 8192);
        }
        [Fact]
        public void HeldColorsExpireAndNeverCrossAreasOrAllowMalformedPayloads()
        {
            var state = new PanelLightColours();
            state.Read("FF0000,00FF00", Area, 1);
            Assert.Equal(new[] { "FF0000", "00FF00" }, state.Current(2));
            state.Current(2)[0] = "broken"; Assert.Equal("FF0000",state.Current(2)[0]);
            state.Read("",Area,3); state.Read("oops",Area,4);
            state.Read(" FFFF ",Area,5); // six characters, but not six hex digits
            Assert.Equal(new[] { "FF0000", "00FF00" }, state.Current(5));
            Assert.Equal(2,state.Current(10.99).Length); Assert.Empty(state.Current(11));
            state.Read("FFFFFF",Area,12); state.Read("","other-area",13); Assert.Empty(state.Current(13));
            state.Read(string.Join(",",Enumerable.Repeat("FFFFFF",21)),"other-area",14); Assert.Empty(state.Current(14));
            state.Read("FFFFFF","other-area",15); state.Clear(); Assert.Empty(state.Current(15));
        }
        [Fact]
        public void OptionalColorKeyDoesNotChangeOlderStatusReplies()
        {
            var fields = new Dictionary<string,string>();
            PanelProtocol.WriteStatus(fields.Add,true,true,"streaming","Room","",null,null);
            Assert.False(fields.ContainsKey("light_colours")); fields.Clear();
            PanelProtocol.WriteStatus(fields.Add,true,true,"streaming","Room","",null,null,lightColours:"FF0000,00FF00");
            Assert.Equal("FF0000,00FF00",fields["light_colours"]);
        }
        [Fact]
        public void SenderSnapshotsMatchSentPacketsAndAreRateLimitedEvenDuringHold()
        {
            var clock = new VirtualClock(); var control = new StreamControl(true);
            using var mailbox = new FrameMailbox();
            mailbox.Publish(1,1,Enumerable.Repeat((byte)180,12).ToArray(),0);
            var transport = new RecordingDtls(clock); var samples = new List<Tuple<double,string,string>>();
            transport.AfterSend = () => { if (transport.Sends.Count == 30) control.SetEnabled(false); };
            clock.At(.3,()=>control.Hold(clock.Now,.4));
            var cfg = NativeOracle.Config();
            new SenderLoop(clock).Run(transport,mailbox,new[] { new Channel(9,-.5,1,0),new Channel(2,.5,1,0) },cfg.Area.Id,cfg.Output,control,CancellationToken.None,
                lightColours: colors => samples.Add(Tuple.Create(clock.Now,colors,(string)transport.Sends.Last()["message"])));
            Assert.InRange(samples.Count,4,5);
            for(int i=0;i<samples.Count;i++)
            {
                if(i>0) Assert.True(samples[i].Item1-samples[i-1].Item1 >= .25-1e-9);
                string packet=samples[i].Item3;
                // Packet order is 9,2; display order is ascending ID 2,9.
                string ColorAt(int channel) { int at=(52+channel*7+1)*2; return (packet.Substring(at,2)+packet.Substring(at+4,2)+packet.Substring(at+8,2)).ToUpperInvariant(); }
                Assert.Equal(ColorAt(1)+","+ColorAt(0),samples[i].Item2);
            }
        }
        [Fact]
        public void HomeOrderPlacesRetryAfterStopAndBeforeSettings()
        {
            var state=new PanelViewState { Enabled=true };
            Assert.Equal(new[] { PanelNavigation.Start,PanelNavigation.Stop,PanelNavigation.Retry,PanelNavigation.Room,PanelNavigation.Colour,PanelNavigation.Brightness,PanelNavigation.Calibration,PanelNavigation.Help },new PanelNavigation().HomeItems(state));
        }
        [Fact]
        public void MotionTimingsMatchTheDesignAndSetupUsesDistinctWaitingAndIdleRipples()
        {
            Assert.Equal(3200, PanelMotionTiming.Duration(PanelMotion.Breathe));
            Assert.Equal(1800, PanelMotionTiming.Duration(PanelMotion.Ignite));
            Assert.Equal(4000, PanelMotionTiming.Duration(PanelMotion.Restore));
            Assert.Equal(2400, PanelMotionTiming.Duration(PanelMotion.Ripple));
            Assert.Equal(2400, PanelMotionTiming.Duration(PanelMotion.Press));
            Assert.Equal(1800, PanelMotionTiming.Duration(PanelMotion.Led));
            Assert.Equal(3200, PanelMotionTiming.Duration(PanelMotion.Sweep));
            Assert.Equal(1000, PanelMotionTiming.Duration(PanelMotion.Spin));
            Assert.Equal(2400, PanelMotionTiming.Duration(PanelMotion.Pulse));
            Assert.Equal(1600, PanelMotionTiming.Duration(PanelMotion.Blink));
            Assert.Equal(1400, PanelMotionTiming.Duration(PanelMotion.Caret));
            var state = new PanelViewState { Reached = true };
            var fields = new Dictionary<string,string> { ["setup_context"] = Area, ["setup_stage"] = "button", ["setup_busy"] = "false" };
            state.Setup.ReadStatus(k => fields.TryGetValue(k, out var v) ? v : "");
            var scene = PanelScene.Create(new PanelNavigation(),state);
            Assert.Equal(PanelMotion.Press, scene.Elements.Single(e => e.Id == "bridge-button").Motion);
            var idle = scene.Elements.Single(e => e.Id == "bridge-ripple-1");
            Assert.Equal(PanelMotion.Ripple,idle.Motion); Assert.Equal(1200,idle.MotionDelay);
            Assert.Equal(new[] { 0, 300, 600 }, scene.Elements.Where(e => e.Motion == PanelMotion.Led).Select(e => e.MotionDelay));
            fields["setup_busy"] = "true"; state.Setup.ReadStatus(k => fields.TryGetValue(k, out var v) ? v : "");
            var busy = PanelScene.Create(new PanelNavigation(),state).Elements.Single(e => e.Id == "bridge-ripple-1");
            Assert.Equal(1600,PanelMotionTiming.Duration(busy.Motion)); Assert.Equal(800,busy.MotionDelay);
        }
    }
}
