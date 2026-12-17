# Decisions

Short records of design decisions, with the alternatives that were rejected. Newest first.

---

## D-2026-12-02: The package no longer depends on Entities or Mathematics; the runtime asmdef keeps their names

**Status:** accepted (owner decision 4, December 2026 audit plan).

### Context

`package.json` required `com.unity.entities` and `com.unity.mathematics`, but no Runtime,
Editor or test code used either (M08-07). Every user installed Entities for nothing. The
comparative suite that does use Entities lives in `Tools/comparative-bench~` and declares its
own dependencies.

### Decision

- `package.json` drops both. It declares the built-in modules Entities used to pull in
  transitively and the package does use: audio, particlesystem, screencapture and ui.
- The Editor and test asmdefs drop the references.
- `Runtime/Strada.Core.asmdef` keeps the names `Unity.Entities` and `Unity.Mathematics` in its
  `references`. Strada.Brain checks generated code against this list
  (`STRADA_API.assemblyReferences`), and the module asmdefs it generates name both. Removing
  them breaks Brain's API-fidelity test.

### Consequences

- Unity ignores an asmdef reference to an assembly that is not installed, without a warning.
  The kept `Unity.Entities` name therefore costs nothing when Entities is absent.
- `Unity.Mathematics` is still installed, through `com.unity.burst` and `com.unity.collections`.
- Brain drops the two names first; Core removes them from the runtime asmdef afterwards.

### Rejected alternatives

- **Remove the names from the runtime asmdef now.** This is cleaner, but it breaks Brain's
  generated code contract. Brain and Core would then have to release together.
- **Keep the package dependencies.** Nothing needs them, and they install Entities for every user.

---

## D-2026-12-01: Container graph validation runs in the Editor and Development builds

**Status:** accepted (owner decision 1A, December 2026 audit plan, item 1.8).

### Context

`ContainerBuilder.Build()` validates the whole graph before it builds the container:

- every constructor parameter is registered;
- there is no constructor cycle;
- no singleton depends on a scoped service.

This costs build time. In the comparative benchmark it is most of what separates Strada's
container-build rows from Reflex, which defers that work to the first resolve.

The audit also found that types with a generated factory skipped the missing-dependency check
(M01-07). That check lived only in the reflection factory. A broken graph therefore built
cleanly in a player and failed at the first resolve, while an EditMode test failed at `Build()`.

### Decision

Validation runs when `ContainerBuilder.ValidateOnBuild` is true:

- It defaults to true in the Editor and in Development builds.
- A release build defaults it to false, unless the scripting define `STRADA_VALIDATE` is set.
- A builder can set the property either way. The benchmark uses this to measure a "release"
  row inside the Editor next to the "validated" row.

There is one validation path, the graph walk `ContainerBuilder.Build()` runs before any
factory is made (inside the container's construction, over its type-id index tables). It
checks every type registration, whichever factory builds it. With validation off, a missing dependency is
reported at the first resolve: by the container's own factory with the same message as at
build, by a generated factory as "Type 'X' is not registered".

### Consequences

- The Editor and Development builds catch a broken graph at `Build()`, as before, and now
  also for generated factories.
- A release build without `STRADA_VALIDATE` reports a missing dependency or a captive
  dependency at the first resolve that reaches it. A constructor cycle overflows the stack
  there. Shipping a graph that was never built in the Editor or a Development build is the
  risk this accepts.

### Rejected alternatives

- **Always validate.** This keeps release builds as safe as Development builds. But every
  release build pays the validation, and the container-build rows stay behind VContainer and
  Reflex for a check that has already passed in the Editor.
- **Never validate.** This gives the fastest build everywhere. But a broken graph is found at
  runtime in every build, including in development where it is cheapest to fix. The
  "whole graph validated at build" guarantee would be lost.
- **Validate only what changed, or cache the result** (option B in the plan). This is larger
  work, and it is unclear whether it would close the gap with Reflex.
