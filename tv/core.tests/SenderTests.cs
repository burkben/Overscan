using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TizenHueSync.Core;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class SenderTests
    {
        public static IEnumerable<object[]> Cases => NativeOracle.Data["sender"].Select(c => new object[] { (string)c["name"] });

        [Theory]
        [MemberData(nameof(Cases))]
        public void ActualSenderLoopMatchesPythonTimelineAndWholePackets(string name)
        {
            JToken fixture = NativeOracle.Data["sender"].Single(c => (string)c["name"] == name);
            var output = fixture["output"].ToObject<OutputSettings>();
            var clock = new VirtualClock();
            var control = new StreamControl(true, responseMode: ResponseModes.Current);
            using (var mailbox = new FrameMailbox())
            {
                foreach (JToken frame in fixture["frames"])
                    clock.At((double)frame["at"], () => mailbox.Publish((int)frame["h"], (int)frame["v"],
                        NativeOracle.Rgb(frame["zones"]), (double)frame["at"], repair: false));
                if (fixture["hold"].Type != JTokenType.Null)
                    clock.At((double)fixture["hold"][0], () => control.Hold(clock.Now,
                        (double)fixture["hold"][1] - clock.Now));
                clock.Advance(0);
                var transport = new RecordingDtls(clock);
                int expectedCount = fixture["sends"].Count();
                transport.AfterSend = () =>
                {
                    clock.Advance(clock.Now + (double)fixture["send_cost"]);
                    if (transport.Sends.Count == expectedCount) control.SetEnabled(false);
                };
                var area = (JObject)fixture["area"];
                new SenderLoop(clock).Run(transport, mailbox, BridgeClient.ParseChannels(area),
                    (string)area["id"], output, control, CancellationToken.None);
                Assert.Equal(expectedCount, transport.Sends.Count);
                for (int i = 0; i < expectedCount; i++)
                {
                    Assert.InRange(Math.Abs((double)fixture["sends"][i]["at"] - (double)transport.Sends[i]["at"]), 0, 1e-9);
                    Assert.Equal((string)fixture["sends"][i]["message"], (string)transport.Sends[i]["message"]);
                    if (i > 0) Assert.True((double)transport.Sends[i]["at"] - (double)transport.Sends[i - 1]["at"] >= 0.04 - 1e-9);
                }
            }
        }

        [Fact]
        public void FrameRepairMatchesPythonIncludingTiesAndAllCorruptFrames()
        {
            foreach (JToken fixture in NativeOracle.Data["repairs"])
            {
                byte[][] zones = fixture["zones"].Select(z => z.Select(v => (byte)v).ToArray()).ToArray();
                byte[][] actual = FrameRepair.Repair(zones, out int count);
                Assert.Equal((int)fixture["count"], count);
                if (fixture["repaired"].Type == JTokenType.Null) Assert.Null(actual);
                else
                {
                    // Newtonsoft serializes byte arrays as base64 by default;
                    // compare explicit numeric arrays, as Python does.
                    var result = new JArray(actual.Select(rgb => new JArray(rgb.Select(b => (int)b))));
                    NativeOracle.EqualJson(fixture["repaired"], result);
                }
            }
        }

        [Fact]
        public void MailboxCopiesBuffersAndKeepsOnlyNewestUsableFrame()
        {
            using (var mailbox = new FrameMailbox())
            {
                byte[] rgb = Enumerable.Repeat((byte)90, 12).ToArray();
                mailbox.Publish(1, 1, rgb, 1);
                EdgeFrame old = mailbox.Latest;
                rgb[0] = 255;
                mailbox.Publish(1, 1, rgb, 2);
                Assert.Equal(90, old.CopyZones()[0][0]);
                Assert.Equal(255, mailbox.Latest.CopyZones()[0][0]);
                Assert.Equal(2, mailbox.Latest.Sequence);
                Assert.False(mailbox.Publish(1, 1, Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0, 135, 0 }).ToArray(), 3));
                Assert.Equal(2, mailbox.Latest.CapturedAt);
                Assert.Equal(1, mailbox.DroppedFrames);
                Assert.Equal(4, mailbox.RepairedZones);
                mailbox.Acknowledge(mailbox.Latest.Sequence);
                Assert.False(mailbox.Changed.WaitOne(0));
            }
        }

        [Fact]
        public void CancellationInterruptsAnIdleSenderWithoutSendingAnotherFrame()
        {
            var clock = new VirtualClock();
            using (var stop = new CancellationTokenSource())
            using (var mailbox = new FrameMailbox())
            {
                clock.At(.05, stop.Cancel);
                var transport = new RecordingDtls(clock);
                var cfg = NativeOracle.Config();
                Assert.Throws<OperationCanceledException>(() => new SenderLoop(clock).Run(transport, mailbox,
                    new[] { new Channel(0, 0, 1, 0) }, cfg.Area.Id, cfg.Output, new StreamControl(true, responseMode: ResponseModes.Current), stop.Token));
                Assert.Empty(transport.Sends);
                Assert.Equal(.05, clock.Now);
            }
        }

        [Fact]
        public void GeometryChangesRebuildTheMapBeforeEncoding()
        {
            var clock = new VirtualClock();
            using (var mailbox = new FrameMailbox())
            {
                mailbox.Publish(1, 1, Enumerable.Repeat((byte)255, 12).ToArray(), 0);
                clock.At(.06, () => mailbox.Publish(2, 1, new byte[18], .06));
                var control = new StreamControl(true, responseMode: ResponseModes.Current);
                var transport = new RecordingDtls(clock);
                transport.AfterSend = () => { if (transport.Sends.Count == 2) control.SetEnabled(false); };
                var cfg = NativeOracle.Config();
                new SenderLoop(clock).Run(transport, mailbox, new[] { new Channel(0, 0, 1, 0) },
                    cfg.Area.Id, cfg.Output, control, CancellationToken.None);
                Assert.EndsWith("ffffffffffff", (string)transport.Sends[0]["message"]);
                Assert.EndsWith("000000000000", (string)transport.Sends[1]["message"]);
            }
        }
    }
}
