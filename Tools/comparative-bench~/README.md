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
same way and sampled the same number of times, interleaved (sample 1 of each, then sample 2
of each, rotating the starting candidate). Most rows take 7 samples after 2 warm-ups; the
heavy container-build and ECS structural rows take 5 after 1 or 2. The median is reported
in ns per operation from Stopwatch ticks. Before every sample an untimed reset puts each
candidate back in the same start state and, for the ECS rows, checks it: the previous
container is released before a build (Zenject's `DiContainer` has no `Dispose`, so it is
dropped; Reflex's Editor-only root list is pruned of the benchmark's own roots), entities
are destroyed before a create, and the tag is stripped or added before a tag row.
"Create + destroy" times the two phases separately and sums them, reading the created
state untimed in between.

Every row has a work-specific checksum, computed by the test from the scenario's
definition (not taken from the first candidate) and checked after every warm-up and every
sample of every candidate, so a body that skips or shortens its work stops the run:
- DI resolve: op count, sum of the resolved chain values, and how often the instance
  changed (every op for transient, once for singleton);
- DI build: all 100 registrations resolve, untimed, to exactly their own types; build +
  cold resolve counts 100 exact-type resolutions inside the body;
- DI scope: `ScopedDep` constructions during the body and distinct instances across ops
  both equal the op count; untimed checks confirm one instance per scope and, for the
  100-registration parent, that the parent really holds them;
- messaging: handler invocations (deliveries, not the payload sum) from a baseline taken in
  the reset; for churn, exactly N
  completed subscriptions and removals and a publish that reaches only the last handler;
- ECS: live count (world-wide; for Unity Entities its `UniversalQuery`), entities holding both components, and the sums of all three position
  and velocity axes (plus the tagged or untagged count in the tag rows).

Rows that compare different shapes are published in each shape. Child scopes appear as
"scoped type registered on the parent" (also with 100 extra transients on the parent, to
show that a scope's cost does not grow with the parent's registration count; Strada's
scope sizes its instance slots lazily, by the parent's scoped registrations only) and as
"type registered inside the scope", where every framework, Strada included through
`CreateScope(Action<IScopeBuilder>)`, registers `ScopedDep` as scoped inside the scope.
The container build is published twice: "Container build, 100 transient registrations
...; Strada validated (ValidateOnBuild on: Editor/Development default)" and "Container
build, release (no validation): ...; Strada ValidateOnBuild off (release-player default)".
Only Strada's setting differs between the two; the competitors build the same way in both.
ECS create and tag rows appear as "per-entity on every ECS" and as "fastest path per ECS":
Unity Entities uses count-only batch create with bulk component copy and query-wide tag
add/remove; Strada uses `CreateEntities` with one value array per component for
creation and the by-component batch APIs (`AddComponentToAllWith`,
`RemoveComponentFromAll`) for tags; its untimed resets clear the world with
`DestroyAllWith`, as Unity Entities' do with a query-wide destroy. Strada's by-component
calls rely on every member of a storage being a live entity and its sparse array being the exact
inverse of the dense one, which holds by construction while the members change only through
`EntityManager`; then the add block-copies the holder's membership and the remove resets the
storage without visiting members, however much the membership changed in between. The add is
published twice: as the plain fastest row, where the holders' membership is as the previous
sample left it, and as "after the source's membership changed (one holder destroyed and
re-created per entity)", where each candidate's untimed reset first destroys one position holder
and creates a replacement with the same values, one entity at a time (the slot moves each sample,
in the same sequence for every candidate), then strips the tag. Both rows measure Strada's
trusted path: the replacement goes through `EntityManager`, so no member is read. Strada reads
every member of a storage once, at its next by-component call, only after something that cannot
vouch for them: raw access (`GetDenseEntityPtr`, `GetSparsePtr`, `GetEntitySlice`, the set's own
`Add`/`AddRange`), any `GetSparseSet()` call, an add by bare index (`ComponentStorage.Add`, so the
reactive wrapper's adds and `RestoreComponentBoxed`), or a generated 9–16 component query (which
goes through `GetSparseSet()`). No row here measures that case. A scratch measurement on the
current code (not part of this suite: 100k members, Editor/Mono, 21 interleaved samples, load
average about 50) put the add at 0.17 ns per entity trusted and 1.27 ns per entity when the source's
members are read first, against Unity Entities' 0.6 in this suite. The second row's checksum adds the
tag's holders as the ECS stores them, live or not (Strada: the tag storage's member count), to the
tagged live count; both must equal the 100k live position holders, so a missing tag or a tag on a
member that is not a live entity stops the run. It cannot tell a tag kept on the destroyed entity's
index from one added to its replacement, because Strada reissues that index to the replacement. The parallel row forces synchronous Burst
compilation, completes each ECS's own job handle, and is relabelled if Burst is disabled.
A framework that cannot express a scenario is not a candidate in it, and its cell shows "—".

A steady-state allocation probe (Unity's allocation callback) runs one operation of the DI
resolve, build and scope rows and the messaging rows, with any state reset outside the
measured call: "(alloc)" means it allocates, no marker means it measured zero, and " ·"
means the cell was not measured (the ECS rows).

Competitor sources are fetched at pinned tags by `assemble.sh` and are not part of this
repository. Editor/Mono numbers; an IL2CPP player run is the `il2cpp-player` CI job's business.
