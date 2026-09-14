using System.Linq;
using System.Runtime.Versioning;
using Newtonsoft.Json.Linq;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PrivateJsonTests
    {
        [Fact]
        public void TestsUseTheSamePrivateNetstandardJsonAssemblyAsTheTv()
        {
            var assembly = typeof(JObject).Assembly;
            Assert.Equal("TizenHueSync.Json", assembly.GetName().Name);
            Assert.Equal(".NETStandard,Version=v2.0",
                assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), false)
                    .Cast<TargetFrameworkAttribute>().Single().FrameworkName);
            var references = typeof(SyncConfiguration).Assembly.GetReferencedAssemblies();
            Assert.Contains(references, a => a.Name == "TizenHueSync.Json");
            Assert.DoesNotContain(references, a => a.Name == "Newtonsoft.Json" || a.Name == "Mono.Cecil");
        }
    }
}
