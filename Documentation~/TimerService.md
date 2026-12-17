# Timer Service

Strada's TimerService provides managed timers with pooling, pause/resume support, and automatic cleanup.

## Table of Contents

- [Quick Start](#quick-start)
- [Creating Timers](#creating-timers)
- [TimerHandle](#timerhandle)
- [Timer Control](#timer-control)
- [Integration](#integration)
- [Performance](#performance)
- [Best Practices](#best-practices)
- [API Reference](#api-reference)

---

## Quick Start

```csharp
// doc-sample: compiles
using Strada.Core.Bootstrap;
using Strada.Core.Services;

// The bootstrapper's TimerService (or inject TimerService into a controller or service)
var timerService = GameBootstrapper.Services.Get<TimerService>();

// One-shot timer (fires once after delay)
timerService.After(2.0f, () => Debug.Log("2 seconds passed!"));

// Repeating timer (fires every interval)
timerService.Every(1.0f, () => Debug.Log("Tick!"));

// GameBootstrapper ticks the container's TimerService every frame: do not call Update on it.
// Only a TimerService you create yourself needs Update (see Integration below).
```

---

## Creating Timers

### One-Shot Timer (After)

Execute callback once after a delay:

```csharp
// doc-sample: compiles
using Strada.Core.Services;

var timerService = new TimerService();   // in a game: the bootstrapper's instance

// Simple delayed action
timerService.After(3.0f, () => Debug.Log("spawn enemy"));

// Store handle for later control
TimerHandle handle = timerService.After(5.0f, () => Debug.Log("complete"));

// Infinite repeating (repeatCount = -1, the default)
timerService.Every(0.5f, () => Debug.Log("score"));

// Limited repeats: fires 5 times, then stops
timerService.Every(1.0f, () => Debug.Log("wave"), repeatCount: 5);
```

### Repeating Timer (Every)

`Every(interval, callback, repeatCount = -1)` fires after `interval`, then every `interval`,
`repeatCount` times (forever when -1); see the sample above.

### Custom Schedule

Full control over timing behavior:

```csharp
// doc-sample: compiles
using Strada.Core.Services;

var timerService = new TimerService();
Action OnTick = () => Debug.Log("tick");
Action OnComplete = () => Debug.Log("done");

// Schedule(delay, interval, repeatCount, callback)

// Fire after 2s, then every 0.5s, 10 times total
timerService.Schedule(2.0f, 0.5f, 10, OnTick);

// Fire after 1s, then every 2s, forever
timerService.Schedule(1.0f, 2.0f, -1, OnTick);

// Same as After() - fire once after 3s
timerService.Schedule(3.0f, 0f, 1, OnComplete);
```

---

## TimerHandle

All timer creation methods return a `TimerHandle` for controlling the timer.

### Handle Properties

```csharp
TimerHandle handle = timerService.After(5.0f, OnComplete);

// Check if handle points to a valid timer
bool valid = handle.IsValid;

// Check if timer is still running (not cancelled/completed)
bool running = handle.IsActive;
```

### Handle as Struct

`TimerHandle` is a small readonly struct holding:
- a reference to its TimerService
- the timer's ID, so a handle to a finished timer whose slot was reused stays inert
- the slot index, for O(1) lookup

A `default(TimerHandle)` is not valid; calling `Cancel`/`Pause`/`Resume` on it does nothing.

```csharp
// Safe to store, copy, pass around
private TimerHandle _respawnTimer;

void StartRespawn()
{
    _respawnTimer = timerService.After(3.0f, Respawn);
}

void CancelRespawn()
{
    _respawnTimer.Cancel();
}
```

---

## Timer Control

### Cancel

Stop a timer before it completes:

```csharp
// doc-sample: compiles
using Strada.Core.Services;

var timerService = new TimerService();
TimerHandle handle = timerService.After(10.0f, () => Debug.Log("timeout"));

handle.Cancel();     // the handle forwards to TimerService.Cancel(id, index)
bool stillActive = handle.IsActive;   // false

TimerHandle ticking = timerService.Every(1.0f, () => Debug.Log("tick"));
ticking.Pause();     // stops counting down
ticking.Resume();    // continues from where it paused

timerService.CancelAll();
timerService.Dispose();
```

### Pause and Resume

`handle.Pause()` stops the timer counting down; `handle.Resume()` continues from where it
paused (see the sample above).

### Check Status

```csharp
if (handle.IsActive)
{
    Debug.Log("Timer is still running");
}

if (!handle.IsActive)
{
    Debug.Log("Timer completed or was cancelled");
}
```

### Cancel All

Remove all active timers:

```csharp
timerService.CancelAll();
```

---

## Integration

### Getting the TimerService

`GameBootstrapper` creates one `TimerService`, registers it in the container, ticks it once
per frame (before the `Update` phase of the systems) and disposes it at shutdown. Resolve it;
do not register it again. A module that registers `TimerService` is ignored with a warning,
because the container would otherwise serve an instance nobody ticks.

```csharp
// doc-sample: compiles
using Strada.Core.Bootstrap;
using Strada.Core.DI.Attributes;
using Strada.Core.Patterns;
using Strada.Core.Services;

// In a controller or service: constructor or [Inject] injection
public class WaveController : Controller
{
    private TimerService _timers;

    [Inject]
    public void InjectTimers(TimerService timers) => _timers = timers;

    protected override void OnInitialize() => _timers.Every(30f, SpawnWave);

    private void SpawnWave() { }
}

// Anywhere else, once the bootstrapper is ready
var timers = GameBootstrapper.Services.Get<TimerService>();
timers.After(2f, () => UnityEngine.Debug.Log("two seconds later"));
```

### Updating Timers

Do not call `Update` on the framework's `TimerService`: the bootstrapper already ticks it every
frame, and an `Update` call on it is ignored with a warning (it used to run every timer at double
speed). A `TimerService` you create yourself, outside the bootstrapper, is yours to tick:

```csharp
// doc-sample: compiles
using Strada.Core.Services;

public class StandaloneTimers : UnityEngine.MonoBehaviour
{
    private readonly TimerService _timers = new TimerService();

    void Update() => _timers.Update(UnityEngine.Time.deltaTime);

    void OnDestroy() => _timers.Dispose();
}
```

### With Pause Menu

```csharp
public class GameController
{
    private readonly TimerService _timerService;
    private readonly List<TimerHandle> _gameTimers = new();

    public void PauseGame()
    {
        foreach (var handle in _gameTimers)
            handle.Pause();
    }

    public void ResumeGame()
    {
        foreach (var handle in _gameTimers)
            handle.Resume();
    }
}
```

### Cleanup on Scene Unload

```csharp
void OnDestroy()
{
    // Cancel timers when object is destroyed
    _attackTimer.Cancel();
    _respawnTimer.Cancel();

    // Or cancel all if shutting down
    _timerService.CancelAll();
}
```

---

## Performance

No timing figures are published for TimerService: none has been measured with the benchmark
harness. What is tested is allocation: scheduling a timer and ticking live timers allocate
nothing after warm-up (`TimerService_UpdateWithLiveTimers_DoesNotAllocate`, `NoAlloc` category).

### Pooling

TimerService uses `ObjectPool<TimerEntry>` internally:
- Timer entries are pooled and reused
- No allocation after warmup
- Automatic return on cancel/complete

```csharp
// Pre-warm if you know you'll need many timers
// (handled automatically, but can be done explicitly)
for (int i = 0; i < 100; i++)
{
    var h = timerService.After(999f, () => {});
    h.Cancel();
}
```

---

## Best Practices

### 1. Store Handles for Cancellable Timers

```csharp
// Good - can cancel later
private TimerHandle _cooldownTimer;

void StartCooldown()
{
    _cooldownTimer = timerService.After(2.0f, EndCooldown);
}

void OnInterrupt()
{
    _cooldownTimer.Cancel();
}

// Avoid - no way to cancel
void StartCooldown()
{
    timerService.After(2.0f, EndCooldown); // Handle lost!
}
```

### 2. Check IsActive Before Acting on Timer

```csharp
void Update()
{
    if (_chargeTimer.IsActive)
    {
        UpdateChargeVisuals();
    }
}
```

### 3. Cancel Timers on Object Destruction

```csharp
void OnDestroy()
{
    _attackTimer.Cancel();
    _respawnTimer.Cancel();
    _buffTimer.Cancel();
}
```

### 4. Use Every() for Repeated Actions

```csharp
// Good - single timer
timerService.Every(0.1f, UpdateDamageOverTime, repeatCount: 10);

// Avoid - creating new timer each time
void ApplyDamage()
{
    DealDamage();
    timerService.After(0.1f, ApplyDamage); // Creates new timer each tick
}
```

### 5. Pause Instead of Cancel for Resumable Timers

```csharp
// Good - can resume
void OnPause()
{
    _waveTimer.Pause();
}

void OnResume()
{
    _waveTimer.Resume();
}

// Avoid - loses progress
void OnPause()
{
    _remainingTime = GetRemainingTime(); // Complex!
    _waveTimer.Cancel();
}
```

---

## API Reference

### TimerService

```csharp
public sealed class TimerService : IService, IDisposable
{
    // Create one-shot timer
    TimerHandle After(float delay, Action callback);

    // Create repeating timer (-1 = infinite)
    TimerHandle Every(float interval, Action callback, int repeatCount = -1);

    // Create custom scheduled timer
    TimerHandle Schedule(float delay, float interval, int repeatCount, Action callback);

    // IService; does nothing
    void Initialize();

    // Advance all timers. Only for a TimerService you created: on the bootstrapper's
    // instance this is ignored with a warning, because the bootstrapper ticks it.
    void Update(float deltaTime);

    // Cancel specific timer
    void Cancel(int id, int index);

    // Pause specific timer
    void Pause(int id, int index);

    // Resume specific timer
    void Resume(int id, int index);

    // Check if timer is active
    bool IsActive(int id, int index);

    // Cancel all timers
    void CancelAll();

    // Dispose service
    void Dispose();
}
```

### TimerHandle

```csharp
public readonly struct TimerHandle
{
    // Is this handle pointing to a valid timer?
    bool IsValid { get; }

    // Is the timer still running?
    bool IsActive { get; }

    // Cancel the timer
    void Cancel();

    // Pause the timer
    void Pause();

    // Resume the timer
    void Resume();
}
```

---

## Common Patterns

### Delayed Spawn

```csharp
timerService.After(spawnDelay, () =>
{
    var enemy = enemyPool.Spawn();
    enemy.Position = spawnPoint;
});
```

### Countdown

```csharp
private int _countdown = 10;

void StartCountdown()
{
    _countdown = 10;
    timerService.Every(1.0f, () =>
    {
        _countdown--;
        UpdateCountdownUI(_countdown);
    }, repeatCount: 10);
}
```

### Damage Over Time

```csharp
public TimerHandle ApplyDOT(int entityId, int damagePerTick, float interval, int ticks)
{
    return timerService.Every(interval, () =>
    {
        DealDamage(entityId, damagePerTick);
    }, repeatCount: ticks);
}
```

### Ability Cooldown

```csharp
private TimerHandle _cooldownHandle;
private bool _canUseAbility = true;

public void UseAbility()
{
    if (!_canUseAbility) return;

    PerformAbility();
    _canUseAbility = false;

    _cooldownHandle = timerService.After(cooldownDuration, () =>
    {
        _canUseAbility = true;
        OnCooldownComplete();
    });
}
```

### Wave Spawner

```csharp
private TimerHandle _waveTimer;

void StartWaves()
{
    _waveTimer = timerService.Every(waveInterval, SpawnWave, repeatCount: totalWaves);
}

void SpawnWave()
{
    for (int i = 0; i < enemiesPerWave; i++)
    {
        timerService.After(i * 0.2f, () => SpawnEnemy());
    }
}
```

---

## Related Documentation

- [Pooling](Pooling.md) - Object pooling used internally
- [DI Container](DI.md) - Service registration
- [Modules](Modules.md) - Module configuration
