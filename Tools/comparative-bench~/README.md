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
`DestroyAllWith`, as Unity Entities' do with a query-wide destroy. Strada's fastest tag
add/remove rows are warm-memo numbers: after the warm-up sample, each by-component call finds
the storage's "exact and all live" memo (every member is a live entity, the sparse array is the
exact inverse of the dense one) still valid, so the add block-copies the holder's membership
and the remove resets the storage without visiting members. A cold call (memo miss) measured
about 1.3 ns per entity for the add, against Unity Entities' about 0.6. The memo is invalidated
by any membership change to the storage (an add, remove, destroy, clear or array growth moves its
structural version), which includes `EntityManager.Clear` and `RestoreState`. The parallel row forces synchronous Burst
compilation, completes each ECS's own job handle, and is relabelled if Burst is disabled.
A framework that cannot express a scenario is not a candidate in it, and its cell shows "—".

A steady-state allocation probe (Unity's allocation callback) runs one operation of the DI
resolve, build and scope rows and the messaging rows, with any state reset outside the
measured call: "(alloc)" means it allocates, no marker means it measured zero, and " ·"
means the cell was not measured (the ECS rows).

Competitor sources are fetched at pinned tags by `assemble.sh` and are not part of this
repository. Editor/Mono numbers; an IL2CPP player run is the `il2cpp-player` CI job's business.
