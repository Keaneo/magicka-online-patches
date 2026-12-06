# Local process fixture

Build the standalone solution, then run:

```powershell
dotnet ./tools/Magicka.Revival.Lab/bin/Release/net8.0/Magicka.Revival.Lab.dll run
```

The normal test script also runs this fixture, including in the default CI job. It launches only this authored .NET tool: a parent orchestrator and two child peers per scenario. No Magicka, Steam, native wrapper, game profile or game asset is loaded.

Each run creates a fresh directory beneath ignored `artifacts/lab/` with a JSON report, per-scenario results and peer stdout/stderr. Child exit codes, process IDs, exact expected fault reasons, packet contents, application acknowledgements and recovery milestones determine success. Missing results, unexpected disconnects or deadlines fail the run. The separate cleanup probe deliberately expires a parent deadline and verifies that both owned waiting peers terminate.

The twelve scenarios cover ordinary delivery, fragmented TCP writes, a 10 ms injected delay before each data send, a 32-frame queued burst, stale-tail recovery, oversized framing length, forged sender, wrong run identity, repeated sequence, wrong session token, payload truncation and clean disconnect. Delay and elapsed times are test execution data, not game latency or frame-time benchmarks.

The stale-tail case shares one receive buffer and one production `PacketReaderGuard` reader across a long valid packet, a short malformed string, and a larger valid packet. It requires the malformed tail to be invalidated, an explicit rejection acknowledgement and successful later decoding.

The fixture uses its own `MOL1/1` framing over TCP loopback, with local IDs 1 and 2, monotonic sequences, an ephemeral endpoint and a random 32-byte session token delivered through private stdin. The token is not written to reports or command-line arguments. This is local test admission, not Steam authentication. TCP write fragmentation and injected delays do not simulate packet loss.

The 4,096-byte frame limit is specific to this fixture. Native Magicka has 1,048,576-byte receive/write buffers, 4,400-byte UDP batch buffers and a 1,100-byte MTU constant. A future native bridge must explicitly accommodate its real packet/checkpoint sizes; this small fixture must not be inserted directly into the game transport.

Results establish offline process-boundary and net8 packet-reader behavior only. They do not establish native CLR 2 execution, game synchronization, Steam matchmaking, rendering, performance or two simultaneous game instances. See [the native integration contract](../../docs/NATIVE_LAB_CONTRACT.md).
