# Playthrough

How a Strada game is played by a machine — in the editor by Strada.MCP, and in a built
player by the runner this package ships — and what the run reports.

## Contracts (Strada.Core, always available)

A game that wants to be playable registers these in its module:

| Type | Purpose |
|------|---------|
| `IPlaythroughDriver` | The drive: `Phase`, `IsSessionActive`, `Outcome`, `StartSession(int index)`, `Act()`. |
| `ISessionCatalog` | Optional. `SessionCount`: how many sessions (levels, matches, runs) exist. |
| `IActiveSession` | Optional. `ActiveSession`: which session is running right now, `0` for none. |
| `PlaythroughOutcome` | `None`, `Won`, `Lost`, … what a session ended in. |
| `PlaythroughVerdict` | Turns the session records into an exit code (below). |
| `PlaythroughIdentity` | The rules that decide which session a run certifies (below). |

They live in `Runtime/Play/` inside `Strada.Core` and have no cost when unused.

## The player runner (`Strada.Core.Play`, opt-in)

`PlayerPlaythroughRunner` boots with the player, resolves the driver from
`GameBootstrapper.Services`, starts the requested sessions, acts until each ends or its
deadline passes, captures frames, and writes a JSON record. It is **not** part of a normal
build: it lives in the `Strada.Core.Play` assembly (`Runtime/Playthrough/`), which compiles
only when the `STRADA_PLAYTHROUGH` scripting define is set (H-05).

- Headless build with the runner: `StradaPlayerBuilder` adds the define when asked —
  `-stradaPlaythrough 1` alongside `-stradaTarget`/`-stradaOutput`/`-stradaResult`. The
  result JSON reports `"playthrough":true`.
- Any other build: add `STRADA_PLAYTHROUGH` to the player's scripting defines yourself, or
  leave it out and the runner is simply absent.
- Tests: `Tests/Playthrough/` compiles under the same define; the CI host project sets it.

Even when compiled in, the runner arms only when the player is started with
`-stradaPlaythrough <record.json>`; a shipped player launched normally never runs it.

### Command line

```
Game -stradaPlaythrough /tmp/out/playthrough.json
     [-stradaPlaythroughSession 1]           # first session to play
     [-stradaPlaythroughSessions all|1-3]    # several
     [-stradaPlaythroughMaxActions 60]
     [-stradaPlaythroughDeadline 45]         # seconds per session: identity wait + play
     [-stradaPlaythroughBootDeadline 30]
     [-stradaPlaythroughOutcomeRequired 1]   # a session that never ends is a failure
     [-stradaCaptureDir /tmp/out]            # a PNG every 15 frames, 12 per session
```

### Exit codes (`PlaythroughVerdict`)

| Code | Meaning |
|------|---------|
| 0 | Every requested session started and, when required, reached an outcome. |
| 31 | The driver refused to start a requested session. |
| 30 | Anything else: no bootstrap, no driver, a session that did not end when one was required, an exception in play. |

### Which session was played? (`PlaythroughIdentity`)

The driver accepting `StartSession(7)` does not prove level 7 was played — a driver that
clamps to level 1 would certify level 7. So the runner asks the game's `IActiveSession`
after the start, within the session's own deadline (a load may take more than one frame):

| Game reports | Record |
|--------------|--------|
| the requested index | `identityVerified: true`, `identitySource: "active-session"` |
| a different index | `identityVerified: false`, `"unverified"`, `index` becomes what the game reported |
| `0` until the deadline | `identityVerified: false`, an `[ActiveSession] … never became active` error |
| no `IActiveSession` registered | `observedIndex: -1`; a requested session keeps the driver's acceptance (`"start-acceptance"`), an auto-started one certifies nothing |

Each session also records a `contentFingerprint` (scene path, root object names, renderer
count) so two "different" sessions that show the same content can be told apart.

### The record

`medium`, `scene`, `bootSeconds`, `playSeconds`, `playFrames`, `worstFrameMs`,
`sessionCount`, `sessions[]` (`index`, `requestedIndex`, `startAccepted`, `phasesSeen`,
`actions`, `outcome`, `reachedOutcome`, `identityVerified`, `identitySource`,
`observedIndex`, `contentFingerprint`), `framesCaptured`, `errors[]`, `runtime` (renderers,
canvases, particle systems, audio), `exitReason`, `exitCode`.

## Headless build (`StradaPlayerBuilder`, editor)

```
Unity -batchmode -nographics -projectPath <project>
      -executeMethod Strada.Core.Editor.Headless.StradaPlayerBuilder.Build
      -stradaTarget android|ios|webgl|windows|macos|linux
      -stradaOutput <dir> -stradaResult result.json [-stradaPlaythrough 1] -logFile build.log
```

| Exit | Reason |
|------|--------|
| 0 | Built. |
| 20 | Unknown `-stradaTarget`. |
| 21 | Build Settings enables no scene. |
| 22 | `BuildPipeline.BuildPlayer` failed; `errors[]` in the result lists the report's errors. |
| 23 | The target's build support module is not installed in this editor. |

The result JSON: `built`, `exitCode`, `playthrough`, `target`, `outputPath`, `sizeBytes`,
`durationMs`, `warnings`, `scenes[]`, `errors[]`.

## Tests

- `Tools/dotnet-tests~/Play/`: `PlaythroughVerdict` and `PlaythroughIdentity`, no Unity.
- `Tests/Playthrough/`: the runner driven in play mode against a fake game (needs the define).
- `Tests/Editor/Headless/`: the builder's refusals and result file.
