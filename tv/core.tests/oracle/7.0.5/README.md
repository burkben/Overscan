# Frozen capture oracle

These are the original 7.0.5 `Sampler.cs` and `Config.cs` used to establish
Average's capture behaviour. The only edit to that source copy removes a
comment linking to a private issue. The sampler implementation and constants
are unchanged.

`generate_capture_fixtures.py` checks both source SHA-256 hashes before compiling
them in a temporary standalone project. It calls only the pure frame and gamut
analysis with synthetic inputs; no native capture function is invoked. The
main test project excludes these duplicate types from compilation.

This preserves an executable reference without requiring earlier Git history.
Do not update this copy to match production changes. Python remains the oracle
for the behaviour that was ported from Python.

This source is covered by the repository's MIT license and retained upstream
notice in `LICENSE.upstream`.
