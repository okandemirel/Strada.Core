# Comparative benchmark

Strada.Core against the frameworks it competes with, on one machine, in one editor, in one
interleaved run: VContainer, Reflex, Zenject (Extenject) for DI; MessagePipe and Zenject's
SignalBus for messaging; Unity Entities for ECS. Manual `new()`, a C# event and plain
arrays are the floors.

```bash
export STRADA_UNITY_VERSION=6000.3.22f1   # the editor you have
./Tools/comparative-bench~/assemble.sh /tmp/StradaComparative
./Tools/ci/compile.sh /tmp/StradaComparative /tmp/comparative-compile.log
./Tools/ci/run-tests.sh /tmp/StradaComparative playmode -testCategory Comparative
cat /tmp/comparative-results.md          # written next to the project's parent
```

Method: each scenario runs every candidate through the same operation count, warmed the
same way, sampled 7 times interleaved (sample 1 of each, then sample 2 of each, rotating
the starting candidate), and reports the median in ns per operation from Stopwatch ticks.
A checksum after every sample must agree across candidates, so no one is measured doing
less work. A steady-state allocation probe (Unity's allocation callback) marks any
candidate whose single operation allocates managed memory.

Competitor sources are fetched at pinned tags by `assemble.sh` and are not part of this
repository. Editor/Mono numbers; an IL2CPP player run is the `il2cpp-player` CI job's business.
