# Messaging

Strada's messaging is one class, `EventBus` (`Strada.Core.Communication`), carrying three
kinds of struct messages:

| Kind | Handlers | Returns | Method pair |
|------|----------|---------|-------------|
| **Event** | any number of subscribers | nothing | `Subscribe` / `Publish` |
| **Signal** | exactly one handler | nothing | `RegisterSignalHandler` / `Send` |
| **Query** | exactly one handler | a value | `RegisterQueryHandler` / `Query` |

Signals and queries have asynchronous variants (`SendAsync`, `QueryAsync`). Every
registration returns a `Strada.Core.SubscriptionToken`; disposing it removes that handler.

> Earlier versions of this document described a `MessageBus` with `RegisterCommandHandler`,
> pooled `ICommand` objects and `Execute`/`ExecuteAsync`. None of that exists in the
> package: the bus is `EventBus`, "commands" are signals, and `Strada.Core.Commands` holds
> only the `ISignalHandler<T>` / `IAsyncSignalHandler<T>` contracts. The samples below are
> compiled against the shipped assembly by `Tools/dotnet-tests~` (DocumentationSnippetTests).

## Table of Contents

- [Quick Start](#quick-start)
- [Events](#events)
- [Signals](#signals)
- [Queries](#queries)
- [Async](#async)
- [Ref Parameters](#ref-parameters)
- [Handler Exceptions](#handler-exceptions)
- [Performance](#performance)
- [Editor Tooling](#editor-tooling)
- [Best Practices](#best-practices)
- [API Reference](#api-reference)
- [Migration: legacy Unsubscribe → SubscriptionToken](#migration-legacy-unsubscribe--subscriptiontoken)

---

## Quick Start

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// Messages are structs: no allocation on publish
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

var bus = new EventBus();

// Event: publish to every subscriber
var token = bus.Subscribe<PlayerDamaged>(e => HandleDamage(e));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });
token.Dispose();                       // this subscription only

// Signal: one handler, fire-and-forget
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 100, Y = 50 });

// Query: one handler, returns a value
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

Inside a module, the bus comes from the container: `GameBootstrapper` registers one
`EventBus` as `IEventBus`, and the pattern base classes (`Controller`, `Service`) receive it
through injection.

---

## Events

`Subscribe<TEvent>` adds a handler; `Publish<TEvent>` calls every handler registered at the
moment of the publish, in registration order.

```csharp
var token = bus.Subscribe<HealthChanged>(e => UpdateBar(e.Value));
bus.Publish(new HealthChanged { Value = 90 });
bus.GetSubscriberCount<HealthChanged>();   // 1
token.Dispose();
```

A publish walks a snapshot of the handlers that were subscribed when it began. A handler may
dispose its own token, dispose another handler's token, or subscribe a new handler while the
publish is running: none of that changes what this publish delivers, and all of it is in
effect for the next one.

## Signals

A signal has exactly one handler. Registering a second replaces the first (the earlier
token becomes inert). `Send` throws `InvalidOperationException` when no handler is
registered — a signal nobody handles is a wiring error, not a no-op.

```csharp
bus.RegisterSignalHandler<Jump>(s => player.Jump(s.Force));
bus.HasSignalHandler<Jump>();              // true
bus.Send(new Jump { Force = 5f });
```

A class can be the handler by implementing `ISignalHandler<TSignal>` (in
`Strada.Core.Commands`) and passing itself to `RegisterSignalHandler`.

## Queries

A query is a struct implementing `IQuery<TResult>`; one handler answers it. `Query` throws
when no handler is registered.

```csharp
public struct PathLength : IQuery<float> { public Vector3 From, To; }

bus.RegisterQueryHandler<PathLength, float>(q => Vector3.Distance(q.From, q.To));
float length = bus.Query<PathLength, float>(new PathLength { From = a, To = b });
```

## Async

Async signals and queries use separate handler slots: an async handler does not answer a
synchronous `Send`, and vice versa.

```csharp
public struct LoadLevel { public string Name; }
public struct SaveExists : IAsyncQuery<bool> { public string Slot; }

bus.RegisterAsyncSignalHandler<LoadLevel>(async (s, ct) => await LoadAsync(s.Name, ct));
await bus.SendAsync(new LoadLevel { Name = "Level1" });

bus.RegisterAsyncQueryHandler<SaveExists, bool>(async (q, ct) => await storage.ExistsAsync(q.Slot, ct));
bool exists = await bus.QueryAsync<SaveExists, bool>(new SaveExists { Slot = "A" });
```

## Ref Parameters

`Publish`, `Send` and `Query` have `ref` overloads for large structs, so the message is not
copied on the way in:

```csharp
var big = new WorldSnapshot { /* ... */ };
bus.Publish(ref big);
```

## Handler Exceptions

An event handler that throws does not stop the publish: the exception is logged and the
remaining subscribers still run. The first three exceptions in a row for an event type are
logged (the first with its stack trace); after that one "keeps throwing" line is logged and
further exceptions are suppressed until a publish completes with no handler throwing.
Exceptions are counted per throwing handler, not per publish, so a single publish with four
throwing handlers already reaches the limit. Signal and query
handlers propagate their exceptions to the caller, since there is exactly one of them and
the caller is waiting.

---

## Performance

Dispatch is array-indexed: each message type gets a small integer id on first use and the
handler slot is read by index, without a dictionary lookup. `Publish` with no subscribers
returns after one array read.

The numbers in `Documentation~/Benchmarks.md` are provisional (see the note at its top);
the suite under `Tests/Runtime/Performance/MessageBusPerformanceTests.cs` and
`Tests/Benchmarks/EventBusBenchmarks.cs` is what to run for a figure on your machine.

Messages must be structs. A class message would allocate on every publish:

```csharp
public struct DamageEvent { public int Amount; }   // no allocation
```

---

## Editor Tooling

`EventBus.Observer` (an `IMessageObserver`) sees every publish, send and query — type,
payload, subscriber count or handled flag, and query timing. The editor's Bus Debugger
attaches itself while logging and detaches on stop; with no observer attached the hook
costs one null check per dispatch.

---

## Best Practices

1. **Structs only.** Every message type is a struct; keep it small and hold ids rather than
   references to live objects.
2. **Dispose what you subscribe.** Keep the token and dispose it when the subscriber goes
   away. `BindingScope` collects tokens and disposes them together; the pattern base classes
   do this for you.
3. **Signals for side effects, queries for answers.** A signal tells one owner to do
   something; a query asks one owner for a value. Neither is broadcast — that is what events
   are for.
4. **Do not use `Send` as a fallible call.** A missing handler throws; register the handler
   before the first send.

---

## API Reference

```csharp
public interface IEventBus : ISignalBus, IQueryBus, IEventPublisher, IDisposable { }

// Events
SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct;
void Publish<TEvent>(TEvent message) where TEvent : struct;
void Publish<TEvent>(ref TEvent message) where TEvent : struct;
int GetSubscriberCount<TEvent>() where TEvent : struct;

// Signals
SubscriptionToken RegisterSignalHandler<TSignal>(Action<TSignal> handler) where TSignal : struct;
SubscriptionToken RegisterSignalHandler<TSignal>(ISignalHandler<TSignal> handler) where TSignal : struct;
bool HasSignalHandler<TSignal>() where TSignal : struct;
void Send<TSignal>(TSignal signal) where TSignal : struct;
void Send<TSignal>(ref TSignal signal) where TSignal : struct;

// Queries
SubscriptionToken RegisterQueryHandler<TQuery, TResult>(Func<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
SubscriptionToken RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
TResult Query<TQuery, TResult>(TQuery query) where TQuery : struct, IQuery<TResult>;
TResult Query<TQuery, TResult>(ref TQuery query) where TQuery : struct, IQuery<TResult>;

// Async
SubscriptionToken RegisterAsyncSignalHandler<TSignal>(Func<TSignal, CancellationToken, ValueTask> handler) where TSignal : struct;
SubscriptionToken RegisterAsyncSignalHandler<TSignal>(IAsyncSignalHandler<TSignal> handler) where TSignal : struct;
ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken cancellationToken = default) where TSignal : struct;
SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(Func<TQuery, CancellationToken, ValueTask<TResult>> handler) where TQuery : struct, IAsyncQuery<TResult>;
SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(IAsyncQueryHandler<TQuery, TResult> handler) where TQuery : struct, IAsyncQuery<TResult>;
ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken cancellationToken = default) where TQuery : struct, IAsyncQuery<TResult>;

// Lifetime and tooling
void Clear();                       // removes every handler and subscriber
void Dispose();
IMessageObserver Observer { get; set; }
```

### Interfaces

```csharp
public interface IQuery<TResult> { }
public interface IAsyncQuery<TResult> { }
public interface IQueryHandler<TQuery, TResult> where TQuery : struct, IQuery<TResult> { TResult Handle(ref TQuery query); }
public interface IAsyncQueryHandler<TQuery, TResult> where TQuery : struct, IAsyncQuery<TResult> { ValueTask<TResult> HandleAsync(TQuery query, CancellationToken ct = default); }

// Strada.Core.Commands
public interface ISignalHandler<in TSignal> where TSignal : struct { void Handle(TSignal signal); }
public interface IAsyncSignalHandler<in TSignal> where TSignal : struct { ValueTask HandleAsync(TSignal signal, CancellationToken ct = default); }

// Strada.Core.Communication
public interface IMessageObserver
{
    void OnEvent(Type eventType, object payload, int subscriberCount);
    void OnSignal(Type signalType, object payload, bool handled);
    void OnQuery(Type queryType, object payload, double milliseconds, bool handled);
}
```

---

## Migration: legacy Unsubscribe → SubscriptionToken

`EventBus` now returns a `Strada.Core.SubscriptionToken` from every
`Subscribe` / `RegisterSignalHandler` / `RegisterQueryHandler` overload.
Disposing the token removes the handler it represents — disposal is
idempotent and thread-safe, and the signal/query overloads use
`ReferenceEquals` so a stale token cannot clear a slot that has already
been replaced.

The legacy `Unsubscribe(handler)` / `UnregisterSignalHandler<T>()` /
`UnregisterQueryHandler<TQuery,TResult>()` methods are **removed** as of
2.0.0-alpha.1 (see CHANGELOG, "BREAKING CHANGES — Phase 2B"); code that still
calls them does not compile. Replace each call with the token pattern below.

| Before (legacy) | After (token) |
|-----------------|---------------|
| `bus.Subscribe(handler); ... bus.Unsubscribe(handler);` | `var t = bus.Subscribe(handler); ... t.Dispose();` |
| `bus.RegisterSignalHandler(h); ... bus.UnregisterSignalHandler<TSignal>();` | `var t = bus.RegisterSignalHandler(h); ... t.Dispose();` |
| `bus.RegisterQueryHandler(h); ... bus.UnregisterQueryHandler<TQuery,TResult>();` | `var t = bus.RegisterQueryHandler(h); ... t.Dispose();` |

Aggregate tokens with a `BindingScope`:

```csharp
var scope = new BindingScope();
scope.Add(bus.Subscribe<HealthChanged>(OnHealthChanged));
scope.Add(bus.RegisterSignalHandler<JumpRequest>(OnJump));
// ... later (eg. in your controller's Dispose) ...
scope.Dispose();   // releases both subscriptions in LIFO order
```

Pattern subclasses (`Patterns/Base`, `ECS/SystemBase`,
`Sync/EntityMediator`) already capture the returned tokens internally
and dispose them at the right point in their lifecycle — application
code that uses those base classes does not need to manage tokens
explicitly.

---

## Related Documentation

- [DI Container](DI.md) - Dependency injection
- [ECS System](ECS.md) - Entity Component System
- [Sync](Sync.md) - Reactive properties
