using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

// Test the DLLs actually in the signed TPK, with no project reference to Core.
// Only DLLs are extracted. Public packages must contain no provisioning resource.
static class Program
{
    static readonly string[] RuntimeFiles = { "TizenHueSync.Core.dll", "TizenHueSync.Json.dll", "BouncyCastle.Crypto.dll" };

    static int Main(string[] args)
    {
        string directory = Path.Combine(Path.GetTempPath(), "huesync-package-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using (var archive = ZipFile.OpenRead(args[0]))
            {
                Require(archive.GetEntry("bin/Newtonsoft.Json.dll") == null, "The TV package still contains an unisolated Json.NET assembly.");
                Require(archive.GetEntry("bin/Mono.Cecil.dll") == null, "Build tooling must not ship to the TV.");
                Require(!archive.Entries.Any(e => e.FullName.IndexOf("provision", StringComparison.OrdinalIgnoreCase) >= 0),
                    "A public installer must not contain provisioning.");
                foreach (string file in RuntimeFiles)
                {
                    var entry = archive.GetEntry("bin/" + file);
                    Require(entry != null, "Missing packaged runtime: " + file);
                    entry.ExtractToFile(Path.Combine(directory, file));
                }
            }
            Check(directory, false);
            Check(directory, true);
            Console.WriteLine("Packaged core startup passed with and without preloaded Newtonsoft.Json 9.");
            return 0;
        }
        catch (Exception ex)
        {
            // Everything in this process is synthetic, but keep output narrow.
            Console.Error.WriteLine("Package load check failed: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally { TryDelete(directory); }
    }

    static void Check(string directory, bool preloadLegacy)
    {
        var context = new PackageContext(directory);
        try
        {
            if (preloadLegacy)
            {
                var legacy = context.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "legacy/Newtonsoft.Json.dll"));
                Require(legacy.GetName().Version.Major == 9, "Expected the legacy JSON fixture.");
                bool rejected = false;
                try
                {
                    context.LoadFromAssemblyName(new AssemblyName("Newtonsoft.Json, Version=13.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed"));
                }
                catch (FileLoadException) { rejected = true; }
                catch (FileNotFoundException) { rejected = true; }
                Require(rejected, "The old/new JSON version collision was not reproduced.");
            }
            var core = context.LoadFromAssemblyPath(Path.Combine(directory, "TizenHueSync.Core.dll"));
            Require(!core.GetReferencedAssemblies().Any(a => a.Name == "Newtonsoft.Json"), "Core still references the platform JSON identity.");
            // Exercise the actual first-run path with no laptop configuration.
            string pairingSaved = null;
            Type pairingStoreType = core.GetType("TizenHueSync.Core.PairingStore", true);
            object pairingStore = Activator.CreateInstance(pairingStoreType,
                new Func<string>(() => pairingSaved), new Action<string>(value => pairingSaved = value));
            object firstRun = pairingStoreType.GetMethod("Load").Invoke(pairingStore, null);
            Require(!(bool)firstRun.GetType().GetProperty("HasCredentials").GetValue(firstRun), "First run already contains credentials.");
            pairingStoreType.GetMethod("Save").Invoke(pairingStore, new[] { firstRun });
            Require(pairingSaved != null, "Setup persistence failed.");
            object pairing = Activator.CreateInstance(core.GetType("TizenHueSync.Core.PairingController", true),
                new[] { pairingStore, Activator.CreateInstance(core.GetType("TizenHueSync.Core.HuePairingNetwork", true)), null, null, null, false });
            object status = pairing.GetType().GetProperty("Status").GetValue(pairing);
            Require((string)status.GetType().GetProperty("Stage").GetValue(status) == "welcome", "First-run setup failed to initialize.");
            Type configuration = core.GetType("TizenHueSync.Core.SyncConfiguration", true);
            Type storeType = core.GetType("TizenHueSync.Core.ConfigurationStore", true);
            string saved = null;
            object store = Activator.CreateInstance(storeType,
                new Func<string>(() => saved), new Action<string>(value => saved = value));
            // Public synthetic pairing data; never touch a user's configuration.
            const string seed = "{\"provisioning_id\":\"00000000-0000-0000-0000-000000000001\",\"configuration\":{"
                + "\"bridge\":{\"ip\":\"127.0.0.1\",\"id\":\"001788fffe000001\",\"username\":\"synthetic-test-user\",\"clientkey\":\"0123456789abcdef0123456789abcdef\"},"
                + "\"area\":{\"id\":\"00000000-0000-0000-0000-000000000002\",\"name\":\"Package check\"},\"output\":{\"enabled\":false}}}";
            object config = storeType.GetMethod("Load").Invoke(store, new object[] { seed });
            Require(saved != null, "Provisioning was not persisted.");
            config = storeType.GetMethod("Load").Invoke(store, new object[] { null });
            string serialized = (string)configuration.GetMethod("Serialize").Invoke(config, null);
            using (var parsed = JsonDocument.Parse(serialized))
                Require(!parsed.RootElement.GetProperty("output").GetProperty("enabled").GetBoolean(), "Saved power setting did not round-trip.");
            var json = context.Assemblies.Single(a => a.GetName().Name == "TizenHueSync.Json");
            Type jobject = json.GetType("Newtonsoft.Json.Linq.JObject", true);
            object area = jobject.GetMethod("Parse", new[] { typeof(string) }).Invoke(null,
                new object[] { "{\"channels\":[{\"channel_id\":0,\"position\":{\"x\":0,\"y\":1,\"z\":0}}]}" });
            var channels = (Array)core.GetType("TizenHueSync.Core.BridgeClient", true)
                .GetMethod("ParseChannels").Invoke(null, new[] { area });
            Require(channels.Length == 1, "CLIP channel parsing failed.");
            object mailbox = Activator.CreateInstance(core.GetType("TizenHueSync.Core.FrameMailbox", true));
            try
            {
                var save = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(configuration), store, storeType.GetMethod("Save"));
                object controller = Activator.CreateInstance(core.GetType("TizenHueSync.Core.NativeSyncService", true),
                    new object[] { config, mailbox, save, null, null, null, null, null });
                Require(controller != null, "Controller initialization failed.");
            }
            finally { ((IDisposable)mailbox).Dispose(); }
        }
        finally { context.Unload(); }
    }

    static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    static void TryDelete(string directory)
    {
        // Windows keeps loaded DLLs locked until the collectible context is collected.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try { Directory.Delete(directory, true); return; }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            System.Threading.Thread.Sleep(200);
        }
        Console.Error.WriteLine("Warning: could not remove " + directory);
    }

    sealed class PackageContext : AssemblyLoadContext
    {
        readonly string _directory;
        public PackageContext(string directory) : base(isCollectible: true) { _directory = directory; }
        protected override Assembly Load(AssemblyName name)
        {
            // The context may already contain legacy JSON. Do not override
            // the CLR's version check by explicitly returning an older DLL
            // from this callback for a request for 13.
            if (name.Name == "Newtonsoft.Json") return null;
            string file = name.Name + ".dll";
            if (RuntimeFiles.Contains(file)) return LoadFromAssemblyPath(Path.Combine(_directory, file));
            return null;
        }
    }
}
