using System;
using System.IO;
using System.Reflection;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class StartupDiagnosticsTests
    {
        [Fact]
        public void ShowsRequestedAndAlreadyLoadedAssemblyVersionsWithoutExceptionMessage()
        {
            var error = new FileLoadException("synthetic-secret-in-message",
                "Newtonsoft.Json, Version=13.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed");
            string text = StartupDiagnostics.Describe(error, "reading settings",
                new[] { new AssemblyName("Newtonsoft.Json, Version=10.0.0.0") });
            Assert.Contains("reading settings", text);
            Assert.Contains("FileLoadException (0x", text);
            Assert.Contains("Needs Newtonsoft.Json 13.0.0.0", text);
            Assert.Contains("Loaded: 10.0.0.0", text);
            Assert.DoesNotContain("synthetic-secret", text);
        }

        [Fact]
        public void MissingPlatformAssemblyIsDistinguishedFromAnExistingVersion()
        {
            string text = StartupDiagnostics.Describe(new FileNotFoundException("private message",
                "Tizen.Applications.Preference, Version=1.0.0.0"), "reading settings", Array.Empty<AssemblyName>());
            Assert.Contains("Tizen.Applications.Preference 1.0.0.0", text);
            Assert.Contains("Not loaded", text);
        }

        [Fact]
        public void UnwrapsInitializationAndReflectionFailures()
        {
            var error = new TypeInitializationException("private-type-name",
                new TargetInvocationException(new FileLoadException("private message", "Newtonsoft.Json, Version=13.0.0.0")));
            string text = StartupDiagnostics.Describe(error, "reading settings", Array.Empty<AssemblyName>());
            Assert.Contains("FileLoadException", text);
            Assert.Contains("Newtonsoft.Json 13.0.0.0", text);
            Assert.DoesNotContain("private", text);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("/private/synthetic-secret.json")]
        [InlineData("synthetic-secret")]
        [InlineData("Newtonsoft.Json\nsynthetic-secret")]
        public void UnexpectedFilenamesAndMessagesAreNeverExposed(string filename)
        {
            string text = StartupDiagnostics.Describe(new FileLoadException("synthetic-secret", filename),
                "reading settings", Array.Empty<AssemblyName>());
            Assert.DoesNotContain("synthetic-secret", text);
            Assert.DoesNotContain("Needs", text);
        }
    }
}
