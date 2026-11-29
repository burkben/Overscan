using System.IO;
using HueSyncProbe;
using Tizen.Applications;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class LaunchRecordTests
    {
        [Theory]
        [InlineData(LaunchRecord.LaunchOnEvent, "event://tizen.system.event.wifi_state", null, "event wifi_state")]
        [InlineData(LaunchRecord.LaunchOnEvent, "event://org.example.custom", "", "event event://org.example.custom")]
        [InlineData(LaunchRecord.LaunchOnEvent, null, null, "event (unnamed)")]
        [InlineData("http://tizen.org/appcontrol/operation/default", null, null, "system")]
        [InlineData("http://tizen.org/appcontrol/operation/default", null, "org.tizenhuesync.tv.ui", "org.tizenhuesync.tv.ui")]
        public void LaunchOriginsAreNamed(string operation, string uri, string caller, string expected)
        {
            Assert.Equal(expected, LaunchRecord.Describe(operation, uri, caller));
        }

        [Fact]
        public void OnlyTheFirstLaunchIsKeptButEveryEventIsCounted()
        {
            var record = new LaunchRecord("org.tizenhuesync.tv.ui", 41.6);
            Assert.Null(record.First);
            Assert.Equal("service started 42s after boot, first launched by nothing yet", record.Summary);
            record.Record(LaunchRecord.LaunchOnEvent, "event://tizen.system.event.wifi_state", null);
            record.Record("http://tizen.org/appcontrol/operation/default", null, "org.tizenhuesync.tv.ui");
            record.Record(LaunchRecord.LaunchOnEvent, "event://tizen.system.event.usb_status", null);
            Assert.Equal("event wifi_state", record.First);
            Assert.Equal(2, record.Events);
            Assert.Equal("service started 42s after boot, first launched by event wifi_state", record.Summary);
        }

        [Fact]
        public void TheMenuIsNamedAndAnUnknownStartTimeIsSaid()
        {
            var record = new LaunchRecord("org.tizenhuesync.tv.ui", null);
            record.Record("http://tizen.org/appcontrol/operation/default", null, "org.tizenhuesync.tv.ui");
            Assert.Equal("service start time unknown, first launched by the menu", record.Summary);
        }

        [Fact]
        public void SystemUptimeIsReadFromTheFirstField()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "12345.67 54321.00\n");
                Assert.Equal(12345.67, LaunchRecord.ReadSystemUptime(path));
                File.WriteAllText(path, "garbage");
                Assert.Null(LaunchRecord.ReadSystemUptime(path));
            }
            finally { File.Delete(path); }
            Assert.Null(LaunchRecord.ReadSystemUptime(path));
        }

        [Fact]
        public void SyncOnIsRememberedForItsBootOnly()
        {
            Preference.Remove(LaunchRecord.SyncActiveBootKey);
            try
            {
                Assert.False(LaunchRecord.SyncWasActiveIn("boot-a"));
                LaunchRecord.SyncActiveIn("boot-a");
                Assert.True(LaunchRecord.SyncWasActiveIn("boot-a"));
                // The next boot: sync was left on in an earlier one.
                Assert.False(LaunchRecord.SyncWasActiveIn("boot-b"));
                // An unknown boot never matches and leaves the noted boot alone.
                LaunchRecord.SyncActiveIn(null);
                Assert.False(LaunchRecord.SyncWasActiveIn(null));
                Assert.Equal("boot-a", Preference.Get<string>(LaunchRecord.SyncActiveBootKey));
            }
            finally { Preference.Remove(LaunchRecord.SyncActiveBootKey); }
        }
    }
}
