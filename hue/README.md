# Python reference client and test bridge

Overscan captures and streams natively on the TV. This directory contains the
Python reference implementation, its tests and a mock Hue Bridge. They provide
expected results for the native code's regression tests. No computer needs to
run this client during normal Overscan playback.

From the repository root, follow the [build guide](../docs/BUILDING.md) to install
Python dependencies and OpenSSL 3, then run:

```sh
python3 -m unittest discover -s hue/tests
```

The C# integration tests also launch `tests/mock_bridge.py` via a local harness.
All test credentials and responses are synthetic. OpenSSL provides an
independent DTLS peer rather than reusing the client's implementation.

Fixture generators in `tv/core.tests` execute the reference mapping, stream
encoder, bridge parsing and sender behaviour. Preserve those values when
checking parity. The capture sampler uses a separate
[frozen C# reference](../tv/core.tests/oracle/7.0.5/README.md).

The included `tools/edge_sim.py` supplies synthetic TV frames to the integration
tests.
