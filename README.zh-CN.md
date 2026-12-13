# Strada Framework

**高性能 Unity 框架，将 Patterns 架构与 ECS 仿真统一融合**

> **语言**: [English](README.md) | [日本語](README.ja.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [한국어](README.ko.md)

[![Tests](https://img.shields.io/badge/tests-814%20passing-brightgreen)]()
[![Unity](https://img.shields.io/badge/Unity-6000.3%2B-blue)]()
[![.NET](https://img.shields.io/badge/.NET-Standard%202.1-purple)]()

Strada 将企业级依赖注入与高性能 ECS 相结合，封装在简洁的模块化架构中。使用熟悉的模式构建 UI，同时利用 ECS 进行高性能仿真——无需在两种范式之间做出取舍。

---

## 目录

- [功能特性](#功能特性)
- [安装](#安装)
- [快速入门](#快速入门)
- [性能](#性能)
- [文档](#文档)
- [架构](#架构)
- [API 参考](#api-参考)
- [测试](#测试)
- [许可证](#许可证)

---

## 功能特性

### 依赖注入 ([文档](Documentation~/DI.md))
- **容器**：表达式树编译工厂（仅为手动 `new()` 的 1.56 倍开销）
- **生命周期**：支持 Singleton、Transient、Scoped，具备线程安全初始化
- **释放管理**：LIFO 释放顺序（依赖方先于被依赖方释放）
- **自动绑定**：基于特性的服务注册，支持 `[AutoRegister]`、`[AutoRegisterSingleton]` 等
- **循环检测**：构建时循环依赖检测，防止运行时错误
- **零分配解析**：Singleton/Scoped 路径无 GC 分配
- **线程安全**：采用 Volatile 读取、ConcurrentDictionary 及基于锁的释放安全机制

### 实体组件系统 ([文档](Documentation~/ECS.md))
- **稀疏集存储**：缓存友好的组件迭代（每实体 6-28ns）
- **查询系统**：`ForEach<T1...T16>()` — 最多 8 个手写实现，9-16 个源生成
- **安全性**：`EntityCommandBuffer` 确保迭代期间结构变更的安全
- **并行作业**：Burst 编译的并行作业（此前的“17 倍”是托管循环与 Burst 作业的比较，已撤回，正在重新测量）
- **实体回收**：自动索引重用并带版本追踪
- **源生成**：编译时查询生成，支持 9-16 个组件

### 消息系统 ([文档](Documentation~/Messaging.md))
- **EventBus**：一条总线承载事件（发布/订阅）、信号（单个处理程序、即发即弃）和查询（单个处理程序、返回值），基于数组索引分发并提供异步版本
- **零分配发布**：基于结构体的消息，无装箱操作
- **异常隔离**：处理程序失败不会中断其他订阅者

### Patterns-ECS 同步 ([文档](Documentation~/Sync.md))
- **事件驱动集成**：ECS 系统发布 ComponentChanged 事件，Patterns 控制器订阅
- **EntityMediator**：将 ECS 实体绑定到 UI 视图，支持自动同步和 EventBus 集成
- **双向数据流**：控制器通过 EventBus 向 ECS 发送信号，并接收事件回调

### 响应式绑定 ([文档](Documentation~/Sync.md))
- **ReactiveProperty**：可观察值，支持变更通知
- **ReactiveCollection**：可观察列表，支持添加/移除/清空事件
- **ComputedProperty**：派生值，具备自动依赖追踪

### 模块化架构 ([文档](Documentation~/Modules.md))
- **ModuleConfig**：基于 ScriptableObject 的模块配置
- **Inspector 系统**：通过拖放方式配置 ECS 系统
- **IModuleBuilder**：类似 VContainer 的流式 API，用于 DI 注册
- **系统发现**：使用 `[StradaSystem]` 特性自动查找系统
- **优先级排序**：控制模块初始化顺序

### 实用工具
- **ObjectPool**：通用对象池，支持生命周期钩子（Spawn/Despawn）
- **StateMachine**：类型安全的有限状态机，支持条件转换
- **TimerService**：托管计时器，支持暂停/恢复

---

## 安装

将以下内容添加到 Unity 项目的 `Packages/manifest.json` 中：

```json
{
  "dependencies": {
    "com.strada.core": "file:../Packages/com.strada.core"
  }
}
```

或者直接将 `Packages/com.strada.core` 文件夹复制到你的项目中。

**要求：**
- Unity 6000.3.22f1 或更高（Unity 6）
- .NET Standard 2.1

**已验证环境。** `package.json` 给出最低版本；实际编译并测试过的组合列于下表。更旧的包版本未经测试，不保证可用。

| 角色 | Unity | com.unity.entities | com.unity.burst | com.unity.collections | 位置 |
|------|-------|--------------------|-----------------|-----------------------|-------|
| 最低（package.json） | 6000.3.22f1 | 1.3.8 | 1.8.24 | 2.5.1 | 开发机，完整测试套件 |
| CI 主机 | 6000.5.7f1 | 1.3.8 | 1.8.24 | 2.5.1 | `Tools/ci/assemble-bench-project.sh`，GitHub Actions（dispatch） |

---

## 快速入门

### 依赖注入

```csharp
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

// 方式 1：手动注册
var builder = new ContainerBuilder();
builder.Register<IPlayerService, PlayerService>(Lifetime.Singleton);
builder.Register<IInputService, InputService>(Lifetime.Singleton);
using var container = builder.Build();

// 方式 2：使用特性自动绑定
[AutoRegisterSingleton(As = typeof(IPlayerService))]
public class PlayerService : IPlayerService { }

[AutoRegisterTransient]
public class EnemyController { }

// 自动注册所有标记了特性的类型
var builder = new ContainerBuilder();
builder.RegisterAutoBindings();  // 扫描 [AutoRegister*] 特性
using var container = builder.Build();
```

### ECS 系统

```csharp
using Strada.Core.ECS;
using Strada.Core.ECS.Query;

// 定义组件（必须为非托管结构体）
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Health : IComponent { public int Current, Max; }
public struct Damage : IComponent { public int Value; }

// 查询最多 8 个组件（手写实现，最优性能）
entityManager.ForEach<Position, Velocity, Health, Damage>(
    (int entity, ref Position pos, ref Velocity vel, ref Health hp, ref Damage dmg) =>
    {
        pos.X += vel.X * deltaTime;
    });

// 查询 9-16 个组件（源生成）
entityManager.ForEach<T1, T2, T3, T4, T5, T6, T7, T8, T9>(...);

// 或使用 SystemBase 编写更简洁的代码
public class MovementSystem : SystemBase<Position, Velocity>
{
    protected override void OnUpdateEntity(int entity, ref Position pos, ref Velocity vel, float dt)
    {
        pos.X += vel.X * dt;
        pos.Y += vel.Y * dt;
        pos.Z += vel.Z * dt;
    }
}
```

### 消息系统

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// 将消息定义为结构体
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

// 一条总线承载事件、信号和查询
var bus = new EventBus();

// 事件：订阅者数量不限；通过令牌取消本次订阅
var token = bus.Subscribe<PlayerDamaged>(e => Debug.Log($"Player took {e.Damage} damage"));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });   // 零分配
token.Dispose();

// 信号：恰好一个处理程序，即发即弃
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnEnemyAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 10, Y = 20 });

// 查询：恰好一个处理程序，返回值
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

### 响应式属性

```csharp
using Strada.Core.Sync;

// 创建响应式属性
var health = new ReactiveProperty<int>(100);

// 订阅变更
health.Subscribe(value => healthBar.SetValue(value));

// 值变更时自动通知订阅者
health.Value = 75; // healthBar 自动更新
```

---

## 性能

与 Strada 的竞争框架在同一台机器上、同一次交错运行中测得（2026-09-17 20:30）。Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state. 对有校验和的行，每个样本后所有候选的校验和必须一致（没有校验和的行见 ¹）。手动 `new()`、C# event 和普通数组是下限，不是竞争者。该套件运行了三次，每一行的优劣在三次中一致。可用 `Tools/comparative-bench~/`（见其 README）复现，逐项说明见 `Documentation~/Benchmarks.md`。

> **¹ 在重新测量前撤回（2026 年 12 月审计）。** 有三行测量的工作量不对等，偏向 Strada：*child scope* 中只有竞争者在计时区间内注册类型并构建子容器；*tag add/remove* 中让 Unity Entities 逐个实体操作（而套件其他地方使用了它的批量 API）；*create 100k* 的计时区间还包含了销毁所有实体。build、scope、churn 行目前还没有校验和。修正后的套件结果将替换这些行。

### 消息系统

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.7 ns | 10.1 ns | 14.0 ns | 1.02 µs (alloc) | 1.39x faster |
| Publish struct event, 10 subscribers | 45.6 ns | 40.3 ns | 42.9 ns | 1.83 µs (alloc) | 1.07x faster |
| Subscribe + unsubscribe churn | 183.6 ns | 477.6 ns | 489.4 ns | 1.46 µs | 1.02x faster |

### 依赖注入

| Scenario | Manual new() | Strada | VContainer | Reflex | Zenject (Extenject) | Strada vs best other |
|---|---:|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included) | 100.0 ns | 124.40 µs | 206.50 µs | 79.20 µs | 220.30 µs | 0.64x SLOWER |
| Container build, 100 types + cold resolve of each | 2.87 µs | 2.74 µs | 3.61 µs | 1.78 µs | 8.00 µs | 0.65x SLOWER |
| Child scope: create + scoped resolve + dispose | 31.2 ns | 1.06 µs | 5.77 µs | 5.30 µs | 17.02 µs | withdrawn, re-measuring ¹ |
| Singleton resolve (cached instance) | 6.8 ns | 84.5 ns | 118.9 ns | 233.2 ns | 1.76 µs | 1.41x faster |
| Transient resolve, 4-level chain (4 objects) | 183.8 ns (alloc) | 340.9 ns (alloc) | 2.51 µs (alloc) | 1.68 µs (alloc) | 11.62 µs (alloc) | 4.92x faster |

### ECS

| Scenario | Plain arrays | Strada ECS | Unity Entities 1.3 | Strada vs best other |
|---|---:|---:|---:|---:|
| Add + remove a tag component on 100k entities | 0.6 ns | 33.3 ns | 403.0 ns | withdrawn, re-measuring ¹ |
| Create 100k entities with 2 components | 11.3 ns | 255.3 ns | 495.3 ns | withdrawn, re-measuring ¹ |
| Create + destroy 100k entities one by one | 12.0 ns | 245.8 ns | 481.8 ns | 1.96x faster |
| Iterate 2 components, main thread, 100k × 10 frames | 4.2 ns | 7.4 ns | 20.7 ns | 2.79x faster |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 4.4 ns | 0.3 ns | 0.5 ns | 1.46x faster |

以上为 Editor/Mono 数据。包内套件（`Tests/Runtime/Performance`、`Tests/Benchmarks`）只有每个测试固定的上限，尚无基线比较，因此只能发现较大的退化；功能测试断言热路径在稳态下零分配（`Tests/Runtime/Allocation`）；`ForEach`、对象池、计时器、命令缓冲和绑定尚未覆盖。

---

## 文档

| 文档 | 描述 |
|------|------|
| [模块系统](Documentation~/Modules.md) | 模块化架构、ModuleConfig、Inspector 可配置系统 |
| [DI 容器](Documentation~/DI.md) | 依赖注入、生命周期、作用域 |
| [ECS 系统](Documentation~/ECS.md) | 实体、组件、查询、系统 |
| [消息系统](Documentation~/Messaging.md) | EventBus：事件、信号、查询 |
| [同步](Documentation~/Sync.md) | 响应式属性、绑定、EntityMediator |
| [对象池](Documentation~/Pooling.md) | 对象池、生命周期钩子 |
| [状态机](Documentation~/StateMachine.md) | 有限状态机与转换 |
| [计时器服务](Documentation~/TimerService.md) | 托管计时器，支持暂停/恢复 |
| [调试](Documentation~/Debugging.md) | 故障排查、常见问题、调试工具 |
| [基准测试](Documentation~/Benchmarks.md) | 完整性能数据 |

---

## 架构

### 系统概览

```
┌─────────────────────────────────────────────────────────────────────────┐
│                          STRADA FRAMEWORK                                │
├─────────────────────────────────────────────────────────────────────────┤
│                                                                         │
│   ┌─────────────────────────┐     ┌─────────────────────────┐          │
│   │    PATTERNS LAYER       │     │      ECS LAYER          │          │
│   │                         │     │                         │          │
│   │  ┌─────────────────┐    │     │  ┌─────────────────┐    │          │
│   │  │     Views       │    │     │  │    Systems      │    │          │
│   │  │ (MonoBehaviour) │    │     │  │  (SystemBase)   │    │          │
│   │  └────────┬────────┘    │     │  └────────┬────────┘    │          │
│   │           │             │     │           │             │          │
│   │  ┌────────▼────────┐    │     │  ┌────────▼────────┐    │          │
│   │  │   Controllers   │    │     │  │    Entities     │    │          │
│   │  │  (Controller)   │    │     │  │  (EntityManager)│    │          │
│   │  └────────┬────────┘    │     │  └────────┬────────┘    │          │
│   │           │             │     │           │             │          │
│   │  ┌────────▼────────┐    │     │  ┌────────▼────────┐    │          │
│   │  │    Services     │    │     │  │   Components    │    │          │
│   │  │    (Service)    │    │     │  │  (IComponent)   │    │          │
│   │  └────────┬────────┘    │     │  └─────────────────┘    │          │
│   │           │             │     │                         │          │
│   │  ┌────────▼────────┐    │     │                         │          │
│   │  │     Models      │    │     │                         │          │
│   │  │    (Model)      │    │     │                         │          │
│   │  └─────────────────┘    │     │                         │          │
│   └────────────┬────────────┘     └────────────┬────────────┘          │
│                │                               │                        │
│                └───────────┬───────────────────┘                        │
│                            │                                            │
│                ┌───────────▼───────────┐                                │
│                │       EventBus        │                                │
│                │  (Events/Signals/     │                                │
│                │       Queries)        │                                │
│                └───────────┬───────────┘                                │
│                            │                                            │
│    ┌───────────────────────┼───────────────────────┐                    │
│    │                       │                       │                    │
│    ▼                       ▼                       ▼                    │
│ ┌──────────────┐   ┌──────────────┐   ┌──────────────────────┐         │
│ │     DI       │   │   Reactive   │   │   Sync/Mediator      │         │
│ │  Container   │   │  Properties  │   │      Registry        │         │
│ │ (Container)  │   │(ReactiveProperty) │  (EntityMediator)    │         │
│ └──────────────┘   └──────────────┘   └──────────────────────┘         │
│                                                                         │
└─────────────────────────────────────────────────────────────────────────┘
```

### 数据流

```
┌──────────────┐   Signals     ┌──────────────┐   Component     ┌──────────┐
│  Controller  │──────────────▶│   EventBus   │───Updates──────▶│   ECS    │
│              │               │              │                 │  System  │
└──────────────┘               └──────────────┘                 └──────────┘
       ▲                              │                               │
       │                              │                               │
       │         ComponentChanged     │      Publish Events           │
       └──────────────────────────────┴───────────────────────────────┘
```

### 文件夹结构

```
Packages/com.strada.core/
├── Runtime/
│   ├── DI/                    # 依赖注入
│   │   ├── ContainerBuilder.cs
│   │   ├── Container.cs
│   │   ├── ContainerScope.cs
│   │   ├── Lifetime.cs
│   │   ├── Attributes/        # 自动绑定特性
│   │   │   └── AutoRegisterAttribute.cs
│   │   └── AutoBinding/       # 运行时扫描器
│   │       └── RuntimeAutoBindingScanner.cs
│   ├── ECS/                   # 实体组件系统
│   │   ├── Core/EntityManager.cs
│   │   ├── Storage/SparseSet.cs
│   │   ├── Query/QueryBuilder.cs
│   │   ├── Systems/SystemBase.cs
│   │   └── Jobs/ParallelComponentJob.cs
│   ├── Communication/         # 统一消息系统
│   │   └── EventBus.cs
│   ├── Commands/              # 信号处理器契约
│   │   └── ICommand.cs        # ISignalHandler<T>, IAsyncSignalHandler<T>
│   ├── Sync/                  # Patterns-ECS 集成
│   │   ├── ReactiveProperty.cs
│   │   ├── ComputedProperty.cs
│   │   ├── EntityMediator.cs
│   │   └── SyncEvents.cs
│   ├── Modules/               # 模块化架构
│   │   ├── ModuleConfig.cs        # 模块基础 ScriptableObject
│   │   ├── IModuleBuilder.cs      # 流式注册 API
│   │   ├── ModuleBuilder.cs       # Builder 实现
│   │   ├── SystemRunner.cs        # 配置驱动的系统执行
│   │   ├── SystemEntry.cs         # 系统配置
│   │   ├── ServiceEntry.cs        # 服务配置
│   │   └── SystemAttributes.cs    # [StradaSystem] 特性
│   ├── Bootstrap/             # 应用引导
│   │   ├── GameBootstrapper.cs    # 主入口点
│   │   └── GameBootstrapperConfig.cs  # 中央编排器
│   ├── Pooling/               # 对象池
│   │   └── ObjectPool.cs
│   └── StateMachine/          # 有限状态机
│       └── StateMachine.cs
├── Documentation~/            # 详细文档
│   ├── Modules.md             # 模块化架构指南
│   ├── DI.md                  # 依赖注入指南
│   ├── ECS.md                 # 实体组件系统指南
│   ├── Messaging.md           # EventBus æ¶æ¯ç³»ç»æå
│   ├── Sync.md                # 响应式绑定指南
│   ├── Pooling.md             # 对象池指南
│   ├── StateMachine.md        # 有限状态机指南
│   └── Benchmarks.md          # 性能基准测试
├── SourceGenerationDI~/       # DI Roslyn 源生成器
│   └── StradaDISourceGenerator.cs  # DI 自动绑定生成
├── SourceGenerationECS~/      # ECS Roslyn 源生成器
│   ├── StradaFactoryGenerator.cs   # 工厂生成
│   └── EntityQueryGenerator.cs     # 查询 T9-T16 生成
├── Editor/                    # 编辑器工具
└── Tests/                     # 测试套件
    ├── Runtime/               # 功能测试（324 个）
    └── Performance/           # 基准测试（93 个）
```

---

## API 参考

### ContainerBuilder

```csharp
// 注册接口 → 实现
builder.Register<IService, ServiceImpl>(Lifetime.Singleton);

// 注册具体类型
builder.Register<MyService>(Lifetime.Transient);

// 注册工厂
builder.RegisterFactory<IService>(c => new ServiceImpl(c.Resolve<IDep>()));

// 注册实例
builder.RegisterInstance<IConfig>(configInstance);

// 构建容器
IContainer container = builder.Build();
```

### IContainer

```csharp
T Resolve<T>() where T : class;
object Resolve(Type type);
bool TryResolve<T>(out T instance) where T : class;
bool IsRegistered<T>() where T : class;
IContainerScope CreateScope();
```

### EntityManager

```csharp
Entity CreateEntity();
void DestroyEntity(Entity entity);
bool Exists(Entity entity);

void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent;
void RemoveComponent<T>(Entity entity) where T : unmanaged, IComponent;
bool HasComponent<T>(Entity entity) where T : unmanaged, IComponent;
T GetComponent<T>(Entity entity) where T : unmanaged, IComponent;
void SetComponent<T>(Entity entity, T component) where T : unmanaged, IComponent;
```

### EventBus

```csharp
// Events (publish/subscribe)
SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct;
void Publish<TEvent>(TEvent evt) where TEvent : struct;
void Publish<TEvent>(ref TEvent evt) where TEvent : struct;
int GetSubscriberCount<TEvent>() where TEvent : struct;

// Signals (one handler, fire-and-forget; Send throws when no handler is registered)
SubscriptionToken RegisterSignalHandler<TSignal>(Action<TSignal> handler) where TSignal : struct;
SubscriptionToken RegisterSignalHandler<TSignal>(ISignalHandler<TSignal> handler) where TSignal : struct;
void Send<TSignal>(TSignal signal) where TSignal : struct;
bool HasSignalHandler<TSignal>() where TSignal : struct;

// Queries (one handler, returns a value; Query throws when no handler is registered)
SubscriptionToken RegisterQueryHandler<TQuery, TResult>(Func<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
TResult Query<TQuery, TResult>(TQuery query) where TQuery : struct, IQuery<TResult>;

// Async
ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken ct = default) where TSignal : struct;
ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken ct = default) where TQuery : struct, IAsyncQuery<TResult>;
SubscriptionToken RegisterAsyncSignalHandler<TSignal>(Func<TSignal, CancellationToken, ValueTask> handler) where TSignal : struct;
SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(Func<TQuery, CancellationToken, ValueTask<TResult>> handler) where TQuery : struct, IAsyncQuery<TResult>;

// Editor tooling hook (null when nothing is watching)
IMessageObserver Observer { get; set; }
```

### ReactiveProperty

```csharp
var prop = new ReactiveProperty<int>(initialValue);

prop.Value;                          // 获取当前值
prop.Value = newValue;               // 设置值并通知
prop.SetWithoutNotify(value);        // 设置值但不通知
prop.Subscribe(handler);             // 订阅变更
prop.SubscribeAndInvoke(handler);    // 订阅并立即调用
prop.Unsubscribe(handler);           // 取消订阅
```

### ObjectPool

```csharp
var pool = new ObjectPool<Enemy>(
    factory: () => new Enemy(),
    onSpawn: e => e.Reset(),
    onDespawn: e => e.Cleanup(),
    initialSize: 10,
    maxSize: 100
);

Enemy enemy = pool.Spawn();
pool.Despawn(enemy);
pool.Prewarm(20);
pool.Clear();
```

### StateMachine

```csharp
var fsm = new StateMachine<IState>();

fsm.AddState(new IdleState());
fsm.AddState(new WalkState());
fsm.AddState(new AttackState());

fsm.AddTransition<IdleState, WalkState>(() => input.IsMoving);
fsm.AddTransition<WalkState, IdleState>(() => !input.IsMoving);
fsm.AddAnyTransition<AttackState>(() => input.IsAttacking);

fsm.Start<IdleState>();
fsm.Update(deltaTime);
```

---

## 测试

```bash
# 运行所有测试（需关闭 Unity）
./run_tests.sh

# 仅运行功能测试
UNITY_PATH="/path/to/Unity" PROJECT_PATH="/path/to/project"
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "!Performance"

# 仅运行基准测试
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "Performance"
```

**测试覆盖：**
- 330 个功能测试（强化的 DI 与 ECS 边界情况）
- 94 个性能基准测试（新增真实仿真场景）
- 全部 424 个测试通过

---

## 许可证

专有软件 - 保留所有权利

---

## 贡献

本框架为私有项目。如需报告问题或提出功能需求，请联系维护者。

---

*专为 Unity 6 打造，兼顾性能与整洁架构。*
