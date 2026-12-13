# Strada Framework

**高效能 Unity 框架，統一 Patterns 架構與 ECS 模擬系統**

> **語言**: [English](README.md) | [日本語](README.ja.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [한국어](README.ko.md)

[![Tests](https://img.shields.io/badge/tests-814%20passing-brightgreen)]()
[![Unity](https://img.shields.io/badge/Unity-6000.3%2B-blue)]()
[![.NET](https://img.shields.io/badge/.NET-Standard%202.1-purple)]()

Strada 將企業級依賴注入與高效能 ECS 結合，以簡潔的模組化架構封裝。使用熟悉的模式建構 UI，同時利用 ECS 進行高效能模擬——無需在兩種範式之間做出取捨。

---

## 目錄

- [功能特色](#功能特色)
- [安裝方式](#安裝方式)
- [快速上手](#快速上手)
- [效能表現](#效能表現)
- [技術文件](#技術文件)
- [架構設計](#架構設計)
- [API 參考](#api-參考)
- [測試](#測試)
- [授權條款](#授權條款)

---

## 功能特色

### 依賴注入 ([文件](Documentation~/DI.md))
- **容器**：Expression Tree 編譯工廠（僅 1.56 倍手動 `new()` 開銷）
- **生命週期**：Singleton、Transient、Scoped，支援執行緒安全初始化
- **資源釋放**：LIFO 釋放順序（依賴者先於被依賴者釋放）
- **自動繫結**：透過 `[AutoRegister]`、`[AutoRegisterSingleton]` 等屬性實現基於特性的服務註冊
- **循環偵測**：建置階段偵測循環依賴，防止執行階段錯誤
- **零配置解析**：Singleton/Scoped 路徑無 GC 配置
- **執行緒安全**：採用 Volatile 讀取、ConcurrentDictionary 及鎖定機制確保釋放安全

### 實體元件系統 ([文件](Documentation~/ECS.md))
- **SparseSet 儲存**：快取友善的元件迭代（每實體 6-28ns）
- **查詢系統**：`ForEach<T1...T16>()` — 最多 8 個手寫實作，9-16 個透過 Source Generator 產生
- **安全性**：`EntityCommandBuffer` 確保迭代期間結構變更的安全性
- **平行作業**：Burst 編譯的平行作業（先前的「17 倍」是受控迴圈與 Burst 作業的比較，已撤回，正在重新測量）
- **實體回收**：自動索引重用與版本追蹤
- **原始碼產生**：編譯時期為 9-16 個元件產生查詢程式碼

### 訊息傳遞 ([文件](Documentation~/Messaging.md))
- **EventBus**：一條匯流排承載事件（發布/訂閱）、訊號（單一處理器、即發即忘）與查詢（單一處理器、回傳值），採用陣列索引分派並提供非同步版本
- **零配置發布**：基於結構的訊息，無裝箱操作
- **例外隔離**：處理器失敗不會中斷其他訂閱者

### Patterns-ECS 同步 ([文件](Documentation~/Sync.md))
- **事件驅動整合**：ECS 系統發布 ComponentChanged 事件，Patterns 控制器進行訂閱
- **EntityMediator**：將 ECS 實體繫結至 UI 視圖，支援自動同步與 EventBus 整合
- **雙向資料流**：控制器透過 EventBus 向 ECS 發送訊號，並接收回傳事件

### 響應式繫結 ([文件](Documentation~/Sync.md))
- **ReactiveProperty**：可觀察值，支援變更通知
- **ReactiveCollection**：可觀察清單，支援新增/移除/清除事件
- **ComputedProperty**：衍生值，支援自動依賴追蹤

### 模組化架構 ([文件](Documentation~/Modules.md))
- **ModuleConfig**：基於 ScriptableObject 的模組配置
- **Inspector 系統**：透過拖放方式在 Inspector 中設定 ECS 系統
- **IModuleBuilder**：類似 VContainer 的流暢 API，用於 DI 註冊
- **系統探索**：透過 `[StradaSystem]` 屬性自動尋找系統
- **優先順序排序**：控制模組初始化順序

### 工具程式
- **ObjectPool**：泛型物件池，支援生命週期回呼（Spawn/Despawn）
- **StateMachine**：型別安全的有限狀態機，支援條件式轉換
- **TimerService**：受管理的計時器，支援暫停/恢復功能

---

## 安裝方式

將以下內容加入 Unity 專案的 `Packages/manifest.json`：

```json
{
  "dependencies": {
    "com.strada.core": "file:../Packages/com.strada.core"
  }
}
```

或直接將 `Packages/com.strada.core` 資料夾複製到您的專案中。

**需求：**
- Unity 6000.3.22f1 或更新（Unity 6）
- .NET Standard 2.1

**已驗證環境。** `package.json` 列出最低版本；實際編譯並測試過的組合如下表。更舊的套件版本未經測試，不保證可用。

| 角色 | Unity | com.unity.entities | com.unity.burst | com.unity.collections | 位置 |
|------|-------|--------------------|-----------------|-----------------------|-------|
| 最低（package.json） | 6000.3.22f1 | 1.3.8 | 1.8.24 | 2.5.1 | 開發機，完整測試套件 |
| CI 主機 | 6000.5.7f1 | 1.3.8 | 1.8.24 | 2.5.1 | `Tools/ci/assemble-bench-project.sh`，GitHub Actions（dispatch） |

---

## 快速上手

### 依賴注入

```csharp
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

// 方式一：手動註冊
var builder = new ContainerBuilder();
builder.Register<IPlayerService, PlayerService>(Lifetime.Singleton);
builder.Register<IInputService, InputService>(Lifetime.Singleton);
using var container = builder.Build();

// 方式二：透過屬性自動繫結
[AutoRegisterSingleton(As = typeof(IPlayerService))]
public class PlayerService : IPlayerService { }

[AutoRegisterTransient]
public class EnemyController { }

// 自動註冊所有標記屬性的型別
var builder = new ContainerBuilder();
builder.RegisterAutoBindings();  // 掃描 [AutoRegister*] 屬性
using var container = builder.Build();
```

### ECS 系統

```csharp
using Strada.Core.ECS;
using Strada.Core.ECS.Query;

// 定義元件（必須為 unmanaged 結構）
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Health : IComponent { public int Current, Max; }
public struct Damage : IComponent { public int Value; }

// 查詢最多 8 個元件（手寫實作，最佳效能）
entityManager.ForEach<Position, Velocity, Health, Damage>(
    (int entity, ref Position pos, ref Velocity vel, ref Health hp, ref Damage dmg) =>
    {
        pos.X += vel.X * deltaTime;
    });

// 查詢 9-16 個元件（Source Generator 產生）
entityManager.ForEach<T1, T2, T3, T4, T5, T6, T7, T8, T9>(...);

// 或使用 SystemBase 撰寫更簡潔的程式碼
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

### 訊息傳遞

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// 將訊息定義為結構
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

// 一條匯流排承載事件、訊號與查詢
var bus = new EventBus();

// 事件：訂閱者數量不限；透過權杖取消本次訂閱
var token = bus.Subscribe<PlayerDamaged>(e => Debug.Log($"Player took {e.Damage} damage"));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });   // 零配置
token.Dispose();

// 訊號：恰好一個處理器，即發即忘
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnEnemyAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 10, Y = 20 });

// 查詢：恰好一個處理器，回傳值
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

### 響應式屬性

```csharp
using Strada.Core.Sync;

// 建立響應式屬性
var health = new ReactiveProperty<int>(100);

// 訂閱變更
health.Subscribe(value => healthBar.SetValue(value));

// 變更時自動通知訂閱者
health.Value = 75; // healthBar 自動更新
```

---

## 效能表現

與 Strada 的競爭框架在同一台機器、同一次交錯執行中測得（2026-09-17 20:30）。Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state. 對有校驗和的列，每個樣本後所有候選的校驗和必須一致（沒有校驗和的列見 ¹）。手動 `new()`、C# event 與一般陣列是下限，不是競爭者。此套件執行了三次，每一列的優劣在三次中一致。可用 `Tools/comparative-bench~/`（見其 README）重現，逐項說明見 `Documentation~/Benchmarks.md`。

> **¹ 在重新測量前撤回（2026 年 12 月稽核）。** 有三列測量的工作量不對等，偏向 Strada：*child scope* 中只有競爭者在計時區間內註冊型別並建立子容器；*tag add/remove* 中讓 Unity Entities 逐一實體操作（而套件其他地方使用了它的批次 API）；*create 100k* 的計時區間還包含銷毀所有實體。build、scope、churn 列目前還沒有校驗和。修正後的套件結果將取代這些列。

### 訊息傳遞

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.7 ns | 10.1 ns | 14.0 ns | 1.02 µs (alloc) | 1.39x faster |
| Publish struct event, 10 subscribers | 45.6 ns | 40.3 ns | 42.9 ns | 1.83 µs (alloc) | 1.07x faster |
| Subscribe + unsubscribe churn | 183.6 ns | 477.6 ns | 489.4 ns | 1.46 µs | 1.02x faster |

### 依賴注入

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

以上為 Editor/Mono 數據。套件內套件（`Tests/Runtime/Performance`、`Tests/Benchmarks`）只有每個測試固定的上限，尚無基線比較，因此只能發現較大的退化；功能測試斷言熱路徑在穩態下零配置（`Tests/Runtime/Allocation`）；`ForEach`、物件池、計時器、命令緩衝與繫結尚未涵蓋。

---

## 技術文件

| 文件 | 說明 |
|------|------|
| [模組](Documentation~/Modules.md) | 模組化架構、ModuleConfig、Inspector 可配置系統 |
| [DI 容器](Documentation~/DI.md) | 依賴注入、生命週期、作用域 |
| [ECS 系統](Documentation~/ECS.md) | 實體、元件、查詢、系統 |
| [訊息傳遞](Documentation~/Messaging.md) | EventBus：事件、訊號、查詢 |
| [同步](Documentation~/Sync.md) | 響應式屬性、繫結、EntityMediator |
| [物件池](Documentation~/Pooling.md) | 物件池、生命週期回呼 |
| [狀態機](Documentation~/StateMachine.md) | 有限狀態機與狀態轉換 |
| [計時器服務](Documentation~/TimerService.md) | 受管理的計時器，支援暫停/恢復 |
| [除錯](Documentation~/Debugging.md) | 疑難排解、常見問題、除錯工具 |
| [基準測試](Documentation~/Benchmarks.md) | 完整效能數據 |

---

## 架構設計

### 系統概覽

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

### 資料流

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

### 資料夾結構

```
Packages/com.strada.core/
├── Runtime/
│   ├── DI/                    # 依賴注入
│   │   ├── ContainerBuilder.cs
│   │   ├── Container.cs
│   │   ├── ContainerScope.cs
│   │   ├── Lifetime.cs
│   │   ├── Attributes/        # 自動繫結屬性
│   │   │   └── AutoRegisterAttribute.cs
│   │   └── AutoBinding/       # 執行階段掃描器
│   │       └── RuntimeAutoBindingScanner.cs
│   ├── ECS/                   # 實體元件系統
│   │   ├── Core/EntityManager.cs
│   │   ├── Storage/SparseSet.cs
│   │   ├── Query/QueryBuilder.cs
│   │   ├── Systems/SystemBase.cs
│   │   └── Jobs/ParallelComponentJob.cs
│   ├── Communication/         # 統一訊息傳遞
│   │   └── EventBus.cs
│   ├── Commands/              # 訊號處理器契約
│   │   └── ICommand.cs        # ISignalHandler<T>, IAsyncSignalHandler<T>
│   ├── Sync/                  # Patterns-ECS 整合
│   │   ├── ReactiveProperty.cs
│   │   ├── ComputedProperty.cs
│   │   ├── EntityMediator.cs
│   │   └── SyncEvents.cs
│   ├── Modules/               # 模組化架構
│   │   ├── ModuleConfig.cs        # 基礎模組 ScriptableObject
│   │   ├── IModuleBuilder.cs      # 流暢註冊 API
│   │   ├── ModuleBuilder.cs       # Builder 實作
│   │   ├── SystemRunner.cs        # 配置驅動的系統執行
│   │   ├── SystemEntry.cs         # 系統配置
│   │   ├── ServiceEntry.cs        # 服務配置
│   │   └── SystemAttributes.cs    # [StradaSystem] 屬性
│   ├── Bootstrap/             # 應用程式啟動
│   │   ├── GameBootstrapper.cs    # 主要進入點
│   │   └── GameBootstrapperConfig.cs  # 中央協調器
│   ├── Pooling/               # 物件池
│   │   └── ObjectPool.cs
│   └── StateMachine/          # 有限狀態機
│       └── StateMachine.cs
├── Documentation~/            # 詳細文件
│   ├── Modules.md             # 模組化架構指南
│   ├── DI.md                  # 依賴注入指南
│   ├── ECS.md                 # 實體元件系統指南
│   ├── Messaging.md           # EventBus è¨æ¯å³éæå
│   ├── Sync.md                # 響應式繫結指南
│   ├── Pooling.md             # 物件池指南
│   ├── StateMachine.md        # 有限狀態機指南
│   └── Benchmarks.md          # 效能基準測試
├── SourceGenerationDI~/       # DI Roslyn Source Generator
│   └── StradaDISourceGenerator.cs  # DI 自動繫結產生
├── SourceGenerationECS~/      # ECS Roslyn Source Generator
│   ├── StradaFactoryGenerator.cs   # 工廠產生
│   └── EntityQueryGenerator.cs     # 查詢 T9-T16 產生
├── Editor/                    # 編輯器工具
└── Tests/                     # 測試套件
    ├── Runtime/               # 功能測試 (324)
    └── Performance/           # 基準測試 (93)
```

---

## API 參考

### ContainerBuilder

```csharp
// 註冊介面 → 實作
builder.Register<IService, ServiceImpl>(Lifetime.Singleton);

// 註冊具體型別
builder.Register<MyService>(Lifetime.Transient);

// 註冊工廠
builder.RegisterFactory<IService>(c => new ServiceImpl(c.Resolve<IDep>()));

// 註冊實例
builder.RegisterInstance<IConfig>(configInstance);

// 建置容器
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

prop.Value;                          // 取得目前值
prop.Value = newValue;               // 設定並通知
prop.SetWithoutNotify(value);        // 設定但不通知
prop.Subscribe(handler);             // 訂閱變更
prop.SubscribeAndInvoke(handler);    // 訂閱並立即呼叫
prop.Unsubscribe(handler);           // 取消訂閱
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

## 測試

```bash
# 執行所有測試（需先關閉 Unity）
./run_tests.sh

# 僅執行功能測試
UNITY_PATH="/path/to/Unity" PROJECT_PATH="/path/to/project"
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "!Performance"

# 僅執行基準測試
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "Performance"
```

**測試涵蓋範圍：**
- 330 項功能測試（強化 DI 與 ECS 邊界案例）
- 94 項效能基準測試（新增真實模擬情境）
- 全部 424 項測試通過

---

## 授權條款

專有授權 - 保留所有權利

---

## 貢獻

本框架為私有專案。如需回報錯誤或提出功能需求，請聯繫維護者。

---

*專為 Unity 6 打造，兼顧效能與簡潔架構。*
