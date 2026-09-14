# Private Json.NET assembly

Tizen can preload a Newtonsoft.Json assembly that is incompatible with the
app's dependency. This can cause `FileLoadException` during initialization even
when the required version is in the TPK. A packaged DLL's presence does not
establish which assembly the platform loader will bind to.

`PrivateJson.targets` uses Mono.Cecil 0.11.6 at build time to give the upstream
13.0.4 **netstandard2.0** DLL the assembly name `TizenHueSync.Json`. It preserves
the implementation and namespaces and removes the original strong-name
signature, which no longer applies after changing identity. The containing
TPK is still signed normally. Json.NET's MIT license ships in `res/licenses/`.
Generated binaries stay under ignored `obj/`; Cecil is never packaged.

Core compiles against this private identity from the start. UI, service and
tests import `PrivateJsonReference.targets` because Core's public bridge API
exposes Json.NET types. There is no post-build rewriting of Core, no runtime
binding redirect and no downgrade of the production JSON implementation.
The test host has its own old Newtonsoft dependency; its compile assets are
excluded so the tests exercise the private netstandard2.0 DLL, exactly as the
TV does, instead of NuGet selecting the net6.0 JSON asset for laptop tests.

The credential-free package builder also runs `tv/package.checks` against the actual
signed TPK. The checker extracts only the three runtime libraries, then tests
first-run setup, settings persistence, channel parsing and controller initialization in
fresh assembly contexts both with and without Newtonsoft.Json 9 already
loaded. It first verifies that a request for the original version 13 identity
cannot bind in the legacy context. No pairing resource is read, no lights are
contacted, and every setting used by the checker is synthetic. This verifies
the packaging/assembly boundary; it does not emulate Tizen's runtime or capture.

Release builds omit PDBs and import `PublicPaths.props`, mapping the checkout to
`/src/Overscan`. This also rewrites the `CallerFilePath` strings emitted by
Tizen's logging API; simply removing debug symbols does not remove those paths
from the UI/service DLLs. The package builder rejects archives containing the
builder's actual home or checkout path, in UTF-8 or UTF-16.

Run the checker independently with:

```sh
dotnet build tv/package.checks/Package.Checks.csproj -c Release -m:1 -p:UseSharedCompilation=false
dotnet tv/package.checks/bin/Release/net6.0/Package.Checks.dll /path/to/Overscan-1.0.2.tpk
```
