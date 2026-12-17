# Reactive Sync

The Sync module connects game state to presentation. It has two halves:

- **Reactive values** (`ReactiveProperty<T>`, `ReactiveCollection<T>`, `ComputedProperty<T>`,
  the `Select`/`Where`/`CombineLatest` operators and `BindingScope`) for plain C# state.
- **ECS-to-view sync** (`EntityMediator<TView>`, `MediatorRegistry`, `ECSAdapter` and the sync
  events) for entity components shown by a `View`.

Every type here lives in `Strada.Core.Sync`. The samples marked `// doc-sample: compiles` are
compiled against the real `Strada.Core.dll` by `Tools/dotnet-tests~`.

## Table of Contents

- [Quick Start](#quick-start)
- [ReactiveProperty](#reactiveproperty)
- [ReactiveCollection](#reactivecollection)
- [ComputedProperty](#computedproperty)
- [Operators](#operators)
- [BindingScope](#bindingscope)
- [ECS to Views](#ecs-to-views)
  - [Sync Events](#sync-events)
  - [EntityMediator](#entitymediator)
  - [MediatorRegistry](#mediatorregistry)
- [Best Practices](#best-practices)
- [API Reference](#api-reference)

---

## Quick Start

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var health = new ReactiveProperty<int>(100);

// Subscribe returns a SubscriptionToken; disposing it removes the handler.
var token = health.Subscribe(value => Debug.Log($"Health: {value}"));

health.Value = 75;   // notifies: "Health: 75"
health.Value = 75;   // same value: no notification

// SubscribeAndInvoke also calls the handler once with the current value.
var logger = health.SubscribeAndInvoke(value => Debug.Log($"Now: {value}"));

token.Dispose();
logger.Dispose();
```

---

## ReactiveProperty

An observable value. Setting `Value` notifies every subscriber when the new value differs from
the old one (`EqualityComparer<T>.Default`).

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var score = new ReactiveProperty<int>(0);
var playerName = new ReactiveProperty<string>("Player1");

int current = score.Value;   // read
int same = score;            // implicit conversion to T

score.Value = 100;           // notifies, because the value changed
score.SetWithoutNotify(200); // changes the value, notifies nobody
score.Notify();              // notifies every subscriber with the current value (200)

int notified = 0;
var token = score.Subscribe(_ => notified++);
score.Value = 200;           // unchanged: notified stays 0
score.Value = 201;           // notified == 1
token.Dispose();

Debug.Log($"{score.SubscriberCount} subscribers, HasSubscribers={score.HasSubscribers}");

score.Clear();               // removes every subscriber
score.Dispose();             // also removes every subscriber
```

### Unsubscribing

Keep the `SubscriptionToken` and dispose it. Disposal is idempotent, and a token removes only
the subscription it was returned for, even when the same delegate was subscribed twice.
`Unsubscribe(handler)` also works: it removes the same delegate instance if subscribed,
otherwise one equal to it (same method and target), so passing a method group again finds it.

### Re-entrancy

Subscribers are held in a copy-on-write array. A notification walks the array that was current
when it began, so a handler may subscribe or unsubscribe (itself or others) while it runs; the
change applies from the next notification. In the Editor and Development builds a feedback loop
(A writes B, B writes A) is cut off with an error after a fixed nesting depth instead of
overflowing the stack.

### Batching

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var health = new ReactiveProperty<int>(100);
var maxHealth = new ReactiveProperty<int>(100);

// Change both silently, then notify once each.
health.SetWithoutNotify(80);
maxHealth.SetWithoutNotify(120);
health.Notify();
maxHealth.Notify();
```

---

## ReactiveCollection

An observable list with add, remove and clear notifications.

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var inventory = new ReactiveCollection<string>();

Action<string> onAdd = item => Debug.Log($"Added: {item}");
inventory.OnAdd(onAdd);
inventory.OnRemove(item => Debug.Log($"Removed: {item}"));
inventory.OnClear(() => Debug.Log("Inventory cleared"));

inventory.Add("Sword");          // OnAdd
inventory.Add("Shield");         // OnAdd
string first = inventory[0];
int count = inventory.Count;
inventory.Remove("Sword");       // OnRemove; returns false if the item was not there
inventory.RemoveAt(0);           // OnRemove
inventory.Clear();               // OnClear

inventory.OffAdd(onAdd);         // unsubscribe (OffRemove, OffClear likewise)
inventory.Dispose();             // drops every handler
```

`OnAdd`/`OnRemove`/`OnClear` return nothing; keep the delegate if you need to remove it later.

---

## ComputedProperty

A value derived from other reactive properties. There is no public constructor: build one with
`ComputedProperty<T>.From` (one to six typed dependencies), `FromMany` (any number, untyped), or
`BindingScope.Computed` (one or two dependencies, owned by the scope).

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var health = new ReactiveProperty<int>(100);
var maxHealth = new ReactiveProperty<int>(100);

var percent = ComputedProperty<float>.From(health, maxHealth, (h, max) => (float)h / max);
var token = percent.Subscribe(p => Debug.Log($"Health {p:P0}"));

health.Value = 50;       // percent.Value == 0.5
maxHealth.Value = 200;   // percent.Value == 0.25

// Computed properties chain: a ComputedProperty is itself an IReadOnlyReactiveProperty<T>.
var critical = ComputedProperty<bool>.From(percent, p => p < 0.3f);

// More than six inputs: FromMany takes the computation first, then the dependencies.
var a = new ReactiveProperty<int>(1);
var b = new ReactiveProperty<int>(2);
var sum = ComputedProperty<int>.FromMany(() => a.Value + b.Value, a, b);

token.Dispose();
critical.Dispose();
percent.Dispose();       // releases its subscriptions on health and maxHealth
sum.Dispose();
```

`FromMany` accepts any reactive property of this module (each implements
`IUntypedReactiveProperty`) and throws for a null or non-reactive dependency. While nobody
subscribes, a computed property stays lazy: a dependency change only marks it stale, and the
next read of `Value` recomputes. With subscribers it recomputes on each dependency change and
notifies them only when the result changes.

---

## Operators

Extension methods on `IReadOnlyReactiveProperty<T>` build derived properties:

| Operator | Result |
|---|---|
| `Select(selector)` | `MappedProperty<TSource, TResult>` |
| `Where(predicate)` | `FilteredProperty<T>` |
| `CombineLatest(other, combiner)` | `CombinedProperty<T1, T2, TResult>` (also a three-source overload) |
| `DistinctUntilChanged()` | `DistinctProperty<T>` |
| `Throttle(intervalSeconds)` | `ThrottledProperty<T>` |
| `BindTo(target)` / `BindTo(target, converter)` | one-way copy into a `ReactiveProperty`; returns `IDisposable` |

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var gold = new ReactiveProperty<int>(0);
var label = new ReactiveProperty<string>("");

var text = gold.Select(g => $"Gold: {g}");
var token = text.Subscribe(t => Debug.Log(t));

var binding = gold.BindTo(label, g => g.ToString());   // label follows gold
gold.Value = 10;                                       // label.Value == "10"

binding.Dispose();
token.Dispose();   // the chain built by Select releases itself once nobody subscribes
```

**Ownership.** An operator built by one of these extension methods belongs to its chain: when its
last subscriber goes away it disposes itself and lets go of the operator it was built on. An
operator handed to a `BindingScope` (through `Select`, `Where`, `CombineLatest`, `Computed`,
`Track` or `Add`) belongs to the scope instead and lives until the scope is disposed, even if a
consumer built on it is disposed first.

---

## BindingScope

Collects subscriptions and derived properties and disposes them together, in reverse order of
registration. Anything added after the scope was disposed is disposed immediately.

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

public class PlayerModel
{
    public ReactiveProperty<int> Health { get; } = new(100);
    public ReactiveProperty<int> MaxHealth { get; } = new(100);
    public ReactiveProperty<int> Gold { get; } = new(0);
    public ReactiveProperty<string> Name { get; } = new("Hero");
}

public class PlayerHud : MonoBehaviour
{
    private BindingScope _scope;

    public void Bind(PlayerModel model)
    {
        _scope = new BindingScope();

        _scope.Subscribe(model.Gold, g => Debug.Log($"Gold: {g}"));
        _scope.SubscribeAndInvoke(model.Health, h => Debug.Log($"HP: {h}"));

        var percent = _scope.Computed(model.Health, model.MaxHealth, (h, max) => (float)h / max);
        _scope.Subscribe(percent, p => Debug.Log($"HP bar: {p:P0}"));

        var shout = _scope.Select(model.Name, n => n.ToUpperInvariant());
        _scope.Subscribe(shout, n => Debug.Log(n));

        // Any IDisposable, typically a SubscriptionToken from elsewhere.
        _scope.Add(model.MaxHealth.Subscribe(m => Debug.Log($"Max HP: {m}")));
    }

    private void OnDestroy() => _scope?.Dispose();
}
```

### Two-way binding

`BindTwoWay` keeps two `ReactiveProperty` instances equal; the overload with converters keeps
two properties of different types in step. On setup the target is set to the source's value
(through its setter, so the target's subscribers see it).

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

var scope = new BindingScope();
var volume = new ReactiveProperty<float>(0.5f);
var sliderValue = new ReactiveProperty<float>(0f);
var volumeText = new ReactiveProperty<string>("");

scope.BindTwoWay(volume, sliderValue);                 // sliderValue.Value == 0.5f
scope.BindTwoWay(volume, volumeText,
    v => v.ToString("0.00"),
    s => float.TryParse(s, out var f) ? f : 0f);

sliderValue.Value = 0.8f;                              // volume and volumeText follow
scope.Dispose();
```

`ValidatedBinding<T>` is a two-way binding that only copies values a validator accepts
(`new ValidatedBinding<T>(source, target, validator, onInvalid)`); hand it to `scope.Track`.

Engine events (an input field's `onValueChanged`, a slider) are not reactive properties: forward
them into a `ReactiveProperty` yourself and bind that.

---

## ECS to Views

### Sync Events

`SyncEvents.cs` defines the events that describe entity state changes:

```csharp
public readonly struct ComponentChanged<T> where T : unmanaged, IComponent   // Entity, OldValue, NewValue
public readonly struct ComponentAdded<T>   where T : unmanaged, IComponent   // Entity, Value
public readonly struct ComponentRemoved<T> where T : unmanaged, IComponent   // Entity, Value
public readonly struct EntityCreated                                          // Entity
public readonly struct EntityDestroyed                                        // Entity
```

Core publishes them in one place only: an `ECSAdapter` with `PublishSyncEvents = true` publishes
them for the writes made through that adapter (`CreateEntity`, `DestroyEntity`, `AddComponent`,
`SetComponent`, `RemoveComponent`) on the World's `EventBus`. It is off by default. A write made
directly through the `EntityManager`, a system, a job or a command buffer publishes nothing;
publish the event yourself there. Either way the event must carry the live entity handle
(`EntityManager.GetEntity(index)`): `EntityMediator.OnComponentChanged` compares the whole
handle, index and version, so `new Entity(index, 0)` never matches a live entity.

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Systems;
using Strada.Core.ECS.World;
using Strada.Core.Sync;

public struct Health : IComponent { public float Current; public float Max; public float DecayPerSecond; }

// Writes through the adapter publish ComponentAdded/ComponentChanged/... on the World's bus.
var world = new ECSBuilder().Build();
var adapter = new ECSAdapter(world) { PublishSyncEvents = true };
var token = world.EventBus.Subscribe<ComponentChanged<Health>>(e =>
    Debug.Log($"{e.Entity.Index}: {e.OldValue.Current} -> {e.NewValue.Current}"));

var entity = adapter.CreateEntity();                                   // EntityCreated
adapter.AddComponent(entity, new Health { Current = 100, Max = 100 }); // ComponentAdded<Health>
adapter.SetComponent(entity, new Health { Current = 50, Max = 100 });  // ComponentChanged<Health>

token.Dispose();
adapter.Dispose();
world.Dispose();

// A system writes through the EntityManager, so it publishes for itself.
public class HealthDecaySystem : SystemBase<Health>
{
    protected override void OnUpdateEntity(int entityIndex, ref Health health, float deltaTime)
    {
        var old = health;
        health.Current = Math.Max(0f, health.Current - health.DecayPerSecond * deltaTime);
        if (health.Current != old.Current)
            EventBus?.Publish(new ComponentChanged<Health>(EntityManager.GetEntity(entityIndex), old, health));
    }
}
```

### EntityMediator

An `EntityMediator<TView>` connects one entity to one `View`. In `OnBind` it declares bindings
(pulled from the entity on every sync) and bus subscriptions (removed again on unbind).

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.Patterns;
using Strada.Core.Sync;

public struct Health : IComponent { public int Current; public int Max; }
public struct PlayerDied { public int EntityIndex; }
public struct HealPlayer { public Entity Target; public int Amount; }

public class PlayerHealthView : View
{
    public void SetHealth(int current, int max) => Debug.Log($"{current}/{max}");
    public void ShowDeathScreen() => Debug.Log("dead");
}

public class PlayerHealthMediator : EntityMediator<PlayerHealthView>
{
    protected override void OnBind()
    {
        // Pulled from the entity on every SyncBindings; onChanged runs when the value differs.
        Bind<Health, int>(h => h.Current, current => View.SetHealth(current, GetComponent<Health>().Max));

        // Or the whole component, compared bitwise.
        AutoSync<Health>(h => View.SetHealth(h.Current, h.Max));

        // Pushed: ComponentChanged<Health> events for this entity (see Sync Events).
        OnComponentChanged<Health>(e => View.SetHealth(e.NewValue.Current, e.NewValue.Max));

        // Any bus event; unsubscribed automatically on Unbind.
        Subscribe<PlayerDied>(e =>
        {
            if (e.EntityIndex == Entity.Index) View.ShowDeathScreen();
        });

        if (HasComponent<Health>())
        {
            var health = GetComponent<Health>();
            View.SetHealth(health.Current, health.Max);
        }
    }

    protected override void OnUnbind() { }

    protected override void OnUpdate(float deltaTime) { }

    // Ask the game to do something: a signal goes to its one registered handler.
    public void OnHealButtonClicked() => SendSignal(new HealPlayer { Target = Entity, Amount = 50 });
}
```

`SendSignal` goes to the one handler registered with `IEventBus.RegisterSignalHandler<T>` and
throws when none is registered (see [Messaging](Messaging.md)). `Publish` reaches every
subscriber.

What a mediator sees:

| Member | Purpose |
|---|---|
| `Entities`, `Container`, `EventBus`, `View`, `Entity` | resolved by `Initialize(container)` (the `EntityManager` and `IEventBus` registered there) and set by `Bind` |
| `OnInitialize()`, `OnBind()`, `OnUnbind()`, `OnUpdate(dt)`, `OnDispose()` | lifecycle hooks; `OnBind`/`OnUnbind` are abstract |
| `Bind<TComponent, TProperty>(selector, onChanged)` | pull binding; overloads add a `setter` (used by `PushBindings`) and an `IEqualityComparer<TProperty>` |
| `AutoSync<TComponent>(onChanged)` | pull binding over the whole component |
| `OnComponentChanged<T>`, `Subscribe<TEvent>` | bus subscriptions released by `Unbind` |
| `Publish<TEvent>`, `SendSignal<TSignal>` | outgoing messages |
| `GetComponent<T>()`, `SetComponent<T>(value)`, `HasComponent<T>()`, `Resolve<T>()`, `AddDisposable(d)` | helpers on the bound entity and the container |
| `SyncBindings()`, `PushBindings()`, `UpdateMediator(dt)`, `Unbind()`, `Dispose()` | public drivers; `MediatorRegistry` calls them for you |

### MediatorRegistry

`MediatorRegistry` rents mediators from a per-type pool, initializes and binds them, and drives
the active ones. Nothing updates a registry unless you ask for it: create it with
`autoUpdate: true` to have the Strada PlayerLoop run `UpdateAll` once per frame (bindings
synced, then each mediator's `OnUpdate`) until the registry is disposed; otherwise call
`SyncAll` or `UpdateAll` yourself.

```csharp
// doc-sample: compiles
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Patterns;
using Strada.Core.Sync;

public struct Health : IComponent { public int Current; }
public class HealthView : View { }
public class HealthMediator : EntityMediator<HealthView>
{
    protected override void OnBind() => AutoSync<Health>(h => Debug.Log(h.Current));
    protected override void OnUnbind() { }
}

var entities = new EntityManager();
var builder = new ContainerBuilder();
builder.RegisterInstance(entities);
builder.RegisterInstance<IEventBus>(new EventBus());
using var container = builder.Build();

var entity = entities.CreateEntity();
entities.AddComponent(entity, new Health { Current = 10 });
var view = new GameObject("Health").AddComponent<HealthView>();

using var registry = new MediatorRegistry(container, autoUpdate: false);
var mediator = registry.Create<HealthMediator, HealthView>(entity, view);

registry.SyncAll();          // bindings only
registry.UpdateAll(0.016f);  // bindings, then OnUpdate

registry.Release<HealthMediator, HealthView>(mediator);   // unbind, back to the pool
registry.ReleaseAll();       // dispose every active mediator
```

A mediator whose `OnUnbind` throws is still unbound, its subscriptions are still released, and it
is never returned to the pool; `ReleaseAll` releases the rest and rethrows the first exception.

---

## Best Practices

1. **Dispose what you subscribe.** Keep the `SubscriptionToken`, or put it in a `BindingScope`
   that a `MonoBehaviour` disposes in `OnDestroy`.
2. **Keep computations pure.** A `ComputedProperty` or `Select` selector can run on any
   dependency change; side effects belong in a subscriber.
3. **Batch with `SetWithoutNotify` + `Notify`** when several values change together.
4. **Publish live handles.** A sync event built from `new Entity(index, 0)` never reaches a
   mediator; use `EntityManager.GetEntity(index)`.
5. **Decide who drives mediators:** `autoUpdate: true`, or a call to `SyncAll`/`UpdateAll` in
   your own loop, never both.

---

## API Reference

### ReactiveProperty&lt;T&gt;

```csharp
ReactiveProperty()
ReactiveProperty(T initialValue)

T Value { get; set; }
int SubscriberCount { get; }
bool HasSubscribers { get; }
void SetWithoutNotify(T value)
SubscriptionToken Subscribe(Action<T> handler)
SubscriptionToken SubscribeAndInvoke(Action<T> handler)
void Unsubscribe(Action<T> handler)
void Notify()
IDisposable SubscribeUntyped(Action onChanged)
void Clear()
void Dispose()
static implicit operator T(ReactiveProperty<T> property)
```

`IReadOnlyReactiveProperty<T>` is `Value` plus `Subscribe`. `ReactiveProperty<T>`,
`ComputedProperty<T>` and the operator results implement it.

### ReactiveCollection&lt;T&gt;

```csharp
int Count { get; }
T this[int index] { get; }
void Add(T item)
bool Remove(T item)
void RemoveAt(int index)
void Clear()
void OnAdd(Action<T> handler)      void OffAdd(Action<T> handler)
void OnRemove(Action<T> handler)   void OffRemove(Action<T> handler)
void OnClear(Action handler)       void OffClear(Action handler)
void Dispose()
```

### ComputedProperty&lt;T&gt;

```csharp
static ComputedProperty<T> From<T1>(IReadOnlyReactiveProperty<T1> dep1, Func<T1, T> computation)
// ... up to From<T1, ..., T6>(dep1, ..., dep6, computation)
static ComputedProperty<T> FromMany(Func<T> computation, params object[] dependencies)
T Value { get; }
SubscriptionToken Subscribe(Action<T> handler)
IDisposable SubscribeUntyped(Action onChanged)
void Dispose()
```

### BindingScope

```csharp
T Track<T>(T disposable) where T : IDisposable
IDisposable Add(IDisposable disposable)
void Subscribe<T>(IReadOnlyReactiveProperty<T> property, Action<T> handler)
void SubscribeAndInvoke<T>(ReactiveProperty<T> property, Action<T> handler)
MappedProperty<TSource, TResult> Select<TSource, TResult>(IReadOnlyReactiveProperty<TSource> source, Func<TSource, TResult> selector)
FilteredProperty<T> Where<T>(IReadOnlyReactiveProperty<T> source, Func<T, bool> predicate)
CombinedProperty<T1, T2, TResult> CombineLatest<T1, T2, TResult>(source1, source2, Func<T1, T2, TResult> combiner)
ComputedProperty<T> Computed<T1, T>(dep1, Func<T1, T> computation)
ComputedProperty<T> Computed<T1, T2, T>(dep1, dep2, Func<T1, T2, T> computation)
TwoWayBinding<T> BindTwoWay<T>(ReactiveProperty<T> source, ReactiveProperty<T> target)
TwoWayBinding<TSource, TTarget> BindTwoWay<TSource, TTarget>(source, target, Func<TSource, TTarget> toTarget, Func<TTarget, TSource> toSource)
void Dispose()
```

### MediatorRegistry

```csharp
MediatorRegistry(IContainer container)
MediatorRegistry(IContainer container, bool autoUpdate)
int ActiveCount { get; }
TMediator Create<TMediator, TView>(Entity entity, TView view)
void Release<TMediator, TView>(TMediator mediator)
void SyncAll()
void UpdateAll(float deltaTime)
void ReleaseAll()
void Dispose()
```

---

## Migration: Unsubscribe → SubscriptionToken

`ReactiveProperty<T>.Subscribe` and `SubscribeAndInvoke` return a `Strada.Core.SubscriptionToken`
(they used to return `void`). Disposing the token removes the handler, and disposal is
idempotent. `ReactiveProperty<T>.Unsubscribe(handler)` still works.

| Before | After |
|---|---|
| `property.Subscribe(h); ... property.Unsubscribe(h);` | `var t = property.Subscribe(h); ... t.Dispose();` |
| `property.SubscribeAndInvoke(h); ... property.Unsubscribe(h);` | `var t = property.SubscribeAndInvoke(h); ... t.Dispose();` |

`Subscribe` on `IReadOnlyReactiveProperty<T>` returns a token as well, so no extension method is
needed for a property typed as the interface:

```csharp
// doc-sample: compiles
using Strada.Core.Sync;

IReadOnlyReactiveProperty<int> health = new ReactiveProperty<int>(10);
var scope = new BindingScope();
scope.Add(health.Subscribe(h => Debug.Log(h)));
scope.Subscribe(health, h => Debug.Log($"again {h}"));
scope.Dispose();   // releases both subscriptions in LIFO order
```

Derived types (`MappedProperty`, `FilteredProperty`, `CombinedProperty`, `ThrottledProperty`,
`DistinctProperty`, `PropertyBinding`, `ConvertedBinding`, `TwoWayBinding`, `ValidatedBinding`,
`ComputedProperty`) hold their own tokens and dispose them in their own `Dispose`.

---

## Related Documentation

- [DI Container](DI.md) - Dependency injection
- [ECS System](ECS.md) - Entity Component System
- [Messaging](Messaging.md) - Events, signals and queries
