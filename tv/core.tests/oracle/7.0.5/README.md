# Frozen capture oracle

These frozen `Sampler.cs` and `Config.cs` files define the reference output for
Average's capture tests. Keep their implementation and constants unchanged.

`generate_capture_fixtures.py` checks both source SHA-256 hashes before compiling
them in a temporary standalone project. It calls only the pure frame and gamut
analysis with synthetic inputs; no native capture function is invoked. The
main test project excludes these duplicate types from compilation.

Do not update this copy to match production changes. Python supplies the
separate reference for mapping, packet encoding and bridge behaviour.

This source is covered by the repository's MIT license and retained upstream
notice in `LICENSE.upstream`.
