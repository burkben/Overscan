# Python reference client and test bridge

Overscan captures and streams natively on the TV. This directory preserves the
Python client used as the behavioural oracle for that port, together
with its tests and mock Hue Bridge. No computer needs to run this client during
normal Overscan playback.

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
checking port parity. The capture sampler's separate C# oracle is included
under `tv/core.tests/oracle/7.0.5`.

The optional host client remains usable from this directory with
`python3 -m huesync --help`; pairing through that CLI saves a local configuration
under the legacy `tizenhuesync` name. It is not part of the on-TV setup flow.
Do not commit that configuration. The Python module and protocol identifiers
remain unchanged. Private references in comments and docstrings were replaced
with synthetic examples for this source snapshot; no Python behaviour changed.
The included `tools/edge_sim.py` supplies synthetic TV frames to the integration
tests.
