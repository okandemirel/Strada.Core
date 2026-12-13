# Strada Framework

**高性能なUnityフレームワーク — PatternsアーキテクチャとECSシミュレーションを統合**

> **言語**: [English](README.md) | [日本語](README.ja.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [한국어](README.ko.md)

[![Tests](https://img.shields.io/badge/tests-814%20passing-brightgreen)]()
[![Unity](https://img.shields.io/badge/Unity-6000.3%2B-blue)]()
[![.NET](https://img.shields.io/badge/.NET-Standard%202.1-purple)]()

Stradaは、エンタープライズグレードの依存性注入とパフォーマンス重視のECSを組み合わせ、クリーンなモジュラーアーキテクチャで包括したフレームワークです。UIの構築には馴染みのあるパターンを使用しつつ、高性能シミュレーションにはECSを活用できます。パラダイムの選択に悩む必要はありません。

---

## 目次

- [機能](#機能)
- [インストール](#インストール)
- [クイックスタート](#クイックスタート)
- [パフォーマンス](#パフォーマンス)
- [ドキュメント](#ドキュメント)
- [アーキテクチャ](#アーキテクチャ)
- [APIリファレンス](#apiリファレンス)
- [テスト](#テスト)
- [ライセンス](#ライセンス)

---

## 機能

### 依存性注入 ([ドキュメント](Documentation~/DI.md))
- **コンテナ**: 式ツリーによるコンパイル済みファクトリ（手動 `new()` の1.56倍のオーバーヘッド）
- **ライフタイム**: シングルトン、トランジェント、スコープ付き（スレッドセーフな初期化）
- **破棄**: LIFO順序での破棄（依存先より先に依存元を破棄）
- **自動バインディング**: `[AutoRegister]`、`[AutoRegisterSingleton]` 等の属性ベースのサービス登録
- **循環参照検出**: ビルド時の循環検出によりランタイムエラーを防止
- **ゼロアロケーション解決**: シングルトン/スコープパスでGCアロケーションなし
- **スレッドセーフ**: Volatile読み取り、ConcurrentDictionary、ロックベースの安全な破棄

### エンティティコンポーネントシステム ([ドキュメント](Documentation~/ECS.md))
- **SparseSetストレージ**: キャッシュフレンドリーなコンポーネントイテレーション（エンティティあたり6〜28ns）
- **クエリシステム**: `ForEach<T1...T16>()` — 最大8つは手書き、9〜16はソース生成
- **安全性**: `EntityCommandBuffer` によるイテレーション中の安全な構造変更
- **並列ジョブ**: Burstコンパイル済み並列ジョブ（以前の「17倍」はマネージドループとBurstジョブの比較だったため撤回し、再計測中）
- **エンティティリサイクル**: バージョントラッキングによるインデックスの自動再利用
- **ソース生成**: 9〜16コンポーネント用のコンパイル時クエリ生成

### メッセージング ([ドキュメント](Documentation~/Messaging.md))
- **EventBus**: イベント（パブリッシュ/サブスクライブ）、シグナル（ハンドラ1つ、fire-and-forget）、クエリ（ハンドラ1つ、値を返す）を1つのバスで扱い、配列インデックスディスパッチと非同期版を備える
- **ゼロアロケーション配信**: 構造体ベースのメッセージ、ボクシングなし
- **例外分離**: ハンドラの失敗が他のサブスクライバに影響しない

### Patterns-ECS同期 ([ドキュメント](Documentation~/Sync.md))
- **イベント駆動統合**: ECSシステムがComponentChangedイベントを発行し、Patternsコントローラがサブスクライブ
- **EntityMediator**: ECSエンティティとUIビューをバインドし、自動同期とEventBus統合を実現
- **双方向フロー**: コントローラがEventBus経由でECSにシグナルを送信し、イベントを受信

### リアクティブバインディング ([ドキュメント](Documentation~/Sync.md))
- **ReactiveProperty**: 変更通知付きのオブザーバブルな値
- **ReactiveCollection**: 追加/削除/クリアイベント付きのオブザーバブルなリスト
- **ComputedProperty**: 自動依存関係トラッキングによる派生値

### モジュラーアーキテクチャ ([ドキュメント](Documentation~/Modules.md))
- **ModuleConfig**: ScriptableObjectベースのモジュール設定
- **インスペクタシステム**: ドラッグ＆ドロップでECSシステムを設定
- **IModuleBuilder**: VContainerライクな流暢なDI登録API
- **システムディスカバリ**: `[StradaSystem]` 属性によるシステムの自動検出
- **優先度順序**: モジュール初期化順序の制御

### ユーティリティ
- **ObjectPool**: ライフサイクルフック付きの汎用プーリング（Spawn/Despawn）
- **StateMachine**: 条件付きトランジション対応の型安全なFSM
- **TimerService**: 一時停止/再開対応のマネージドタイマー

---

## インストール

Unityプロジェクトの `Packages/manifest.json` に以下を追加します：

```json
{
  "dependencies": {
    "com.strada.core": "file:../Packages/com.strada.core"
  }
}
```

または、`Packages/com.strada.core` フォルダを直接プロジェクトにコピーしてください。

**要件：**
- Unity 6000.3.22f1 以降（Unity 6）
- .NET Standard 2.1

**検証済み環境。** `package.json` は最小バージョンを示し、実際にコンパイル・テストしている組み合わせを以下に列挙します。これより古いパッケージバージョンはテストしておらず、動作を保証しません。

| 役割 | Unity | com.unity.entities | com.unity.burst | com.unity.collections | 場所 |
|------|-------|--------------------|-----------------|-----------------------|-------|
| 最小（package.json） | 6000.3.22f1 | 1.3.8 | 1.8.24 | 2.5.1 | 開発マシン、全テストスイート |
| CIホスト | 6000.5.7f1 | 1.3.8 | 1.8.24 | 2.5.1 | `Tools/ci/assemble-bench-project.sh`、GitHub Actions（dispatch） |

---

## クイックスタート

### 依存性注入

```csharp
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

// 方法1: 手動登録
var builder = new ContainerBuilder();
builder.Register<IPlayerService, PlayerService>(Lifetime.Singleton);
builder.Register<IInputService, InputService>(Lifetime.Singleton);
using var container = builder.Build();

// 方法2: 属性による自動バインディング
[AutoRegisterSingleton(As = typeof(IPlayerService))]
public class PlayerService : IPlayerService { }

[AutoRegisterTransient]
public class EnemyController { }

// 属性が付与されたすべての型を自動登録
var builder = new ContainerBuilder();
builder.RegisterAutoBindings();  // [AutoRegister*] 属性をスキャン
using var container = builder.Build();
```

### ECSシステム

```csharp
using Strada.Core.ECS;
using Strada.Core.ECS.Query;

// コンポーネントの定義（アンマネージド構造体である必要あり）
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Health : IComponent { public int Current, Max; }
public struct Damage : IComponent { public int Value; }

// 最大8コンポーネントのクエリ（手書き、最適パフォーマンス）
entityManager.ForEach<Position, Velocity, Health, Damage>(
    (int entity, ref Position pos, ref Velocity vel, ref Health hp, ref Damage dmg) =>
    {
        pos.X += vel.X * deltaTime;
    });

// 9〜16コンポーネントのクエリ（ソース生成）
entityManager.ForEach<T1, T2, T3, T4, T5, T6, T7, T8, T9>(...);

// またはSystemBaseを使用してコードを簡潔に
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

### メッセージング

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// メッセージを構造体として定義
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

// イベント・シグナル・クエリを1つのバスで
var bus = new EventBus();

// イベント：サブスクライバは何個でも。トークンでこのサブスクリプションを解除
var token = bus.Subscribe<PlayerDamaged>(e => Debug.Log($"Player took {e.Damage} damage"));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });   // ゼロアロケーション
token.Dispose();

// シグナル：ハンドラはちょうど1つ、fire-and-forget
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnEnemyAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 10, Y = 20 });

// クエリ：ハンドラはちょうど1つ、値を返す
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

### リアクティブプロパティ

```csharp
using Strada.Core.Sync;

// リアクティブプロパティの作成
var health = new ReactiveProperty<int>(100);

// 変更をサブスクライブ
health.Subscribe(value => healthBar.SetValue(value));

// 値の変更でサブスクライバに自動通知
health.Value = 75; // healthBarが自動的に更新される
```

---

## パフォーマンス

Stradaが競合するフレームワークと同一マシン・同一インターリーブ実行で計測（2026-09-17 20:30）。Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state. チェックサムのある行では、サンプルごとに全候補の値が一致することを要求します（チェックサムのない行は ¹ を参照）。手動 `new()`、C# event、素の配列は下限であり競合ではありません。スイートは3回実行し、すべての行の優劣は3回とも同じでした。`Tools/comparative-bench~/`（README参照）で再現でき、主張ごとの詳細は `Documentation~/Benchmarks.md` にあります。

> **¹ 再計測まで撤回（2026年12月の監査）。** 3つの行で Strada に有利な不均等な処理を計測していました。*child scope* では競合だけが計測区間内で型の登録と子コンテナの構築を行い、*tag add/remove* では Unity Entities を（スイートの他の箇所ではバッチAPIを使っているのに）1エンティティずつ操作させ、*create 100k* では計測区間に全エンティティの破棄も含まれていました。build、scope、churn の行にはまだチェックサムがありません。修正後のスイートの結果で置き換えます。

### メッセージング

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.7 ns | 10.1 ns | 14.0 ns | 1.02 µs (alloc) | 1.39x faster |
| Publish struct event, 10 subscribers | 45.6 ns | 40.3 ns | 42.9 ns | 1.83 µs (alloc) | 1.07x faster |
| Subscribe + unsubscribe churn | 183.6 ns | 477.6 ns | 489.4 ns | 1.46 µs | 1.02x faster |

### 依存性注入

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

Editor/Mono の数値です。パッケージ内のスイート（`Tests/Runtime/Performance`、`Tests/Benchmarks`）にはテストごとの固定上限はありますが、ベースラインとの比較はまだないため、大きな退行しか検出できません。機能テストはホットパスでの定常状態アロケーションがゼロであることを検証します（`Tests/Runtime/Allocation`）。`ForEach`、プール、タイマー、コマンドバッファ、バインディングはまだ対象外です。

---

## ドキュメント

| ドキュメント | 説明 |
|------------|------|
| [Modules](Documentation~/Modules.md) | モジュラーアーキテクチャ、ModuleConfig、インスペクタ設定可能なシステム |
| [DI Container](Documentation~/DI.md) | 依存性注入、ライフタイム、スコープ |
| [ECS System](Documentation~/ECS.md) | エンティティ、コンポーネント、クエリ、システム |
| [Messaging](Documentation~/Messaging.md) | EventBus：イベント、シグナル、クエリ |
| [Sync](Documentation~/Sync.md) | リアクティブプロパティ、バインディング、EntityMediator |
| [Pooling](Documentation~/Pooling.md) | オブジェクトプール、ライフサイクルフック |
| [StateMachine](Documentation~/StateMachine.md) | トランジション付きFSM |
| [TimerService](Documentation~/TimerService.md) | 一時停止/再開対応のマネージドタイマー |
| [Debugging](Documentation~/Debugging.md) | トラブルシューティング、よくある問題、デバッグツール |
| [Benchmarks](Documentation~/Benchmarks.md) | 詳細パフォーマンスデータ |

---

## アーキテクチャ

### システム概要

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

### データフロー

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

### フォルダ構成

```
Packages/com.strada.core/
├── Runtime/
│   ├── DI/                    # 依存性注入
│   │   ├── ContainerBuilder.cs
│   │   ├── Container.cs
│   │   ├── ContainerScope.cs
│   │   ├── Lifetime.cs
│   │   ├── Attributes/        # 自動バインディング属性
│   │   │   └── AutoRegisterAttribute.cs
│   │   └── AutoBinding/       # ランタイムスキャナ
│   │       └── RuntimeAutoBindingScanner.cs
│   ├── ECS/                   # エンティティコンポーネントシステム
│   │   ├── Core/EntityManager.cs
│   │   ├── Storage/SparseSet.cs
│   │   ├── Query/QueryBuilder.cs
│   │   ├── Systems/SystemBase.cs
│   │   └── Jobs/ParallelComponentJob.cs
│   ├── Communication/         # 統一メッセージング
│   │   └── EventBus.cs
│   ├── Commands/              # シグナルハンドラ契約
│   │   └── ICommand.cs        # ISignalHandler<T>, IAsyncSignalHandler<T>
│   ├── Sync/                  # Patterns-ECS統合
│   │   ├── ReactiveProperty.cs
│   │   ├── ComputedProperty.cs
│   │   ├── EntityMediator.cs
│   │   └── SyncEvents.cs
│   ├── Modules/               # モジュラーアーキテクチャ
│   │   ├── ModuleConfig.cs        # ベースモジュールScriptableObject
│   │   ├── IModuleBuilder.cs      # 流暢な登録API
│   │   ├── ModuleBuilder.cs       # ビルダー実装
│   │   ├── SystemRunner.cs        # 設定駆動のシステム実行
│   │   ├── SystemEntry.cs         # システム設定
│   │   ├── ServiceEntry.cs        # サービス設定
│   │   └── SystemAttributes.cs    # [StradaSystem] 属性
│   ├── Bootstrap/             # アプリケーションブートストラップ
│   │   ├── GameBootstrapper.cs    # メインエントリポイント
│   │   └── GameBootstrapperConfig.cs  # 中央オーケストレータ
│   ├── Pooling/               # オブジェクトプーリング
│   │   └── ObjectPool.cs
│   └── StateMachine/          # FSM
│       └── StateMachine.cs
├── Documentation~/            # 詳細ドキュメント
│   ├── Modules.md             # モジュラーアーキテクチャガイド
│   ├── DI.md                  # 依存性注入ガイド
│   ├── ECS.md                 # エンティティコンポーネントシステムガイド
│   ├── Messaging.md           # EventBusã¡ãã»ã¼ã¸ã³ã°ã¬ã¤ã
│   ├── Sync.md                # リアクティブバインディングガイド
│   ├── Pooling.md             # オブジェクトプーリングガイド
│   ├── StateMachine.md        # FSMガイド
│   └── Benchmarks.md          # パフォーマンスベンチマーク
├── SourceGenerationDI~/       # DI Roslynソースジェネレータ
│   └── StradaDISourceGenerator.cs  # DI自動バインディング生成
├── SourceGenerationECS~/      # ECS Roslynソースジェネレータ
│   ├── StradaFactoryGenerator.cs   # ファクトリ生成
│   └── EntityQueryGenerator.cs     # クエリT9-T16生成
├── Editor/                    # エディタツール
└── Tests/                     # テストスイート
    ├── Runtime/               # 機能テスト（324）
    └── Performance/           # ベンチマーク（93）
```

---

## APIリファレンス

### ContainerBuilder

```csharp
// インターフェース → 実装の登録
builder.Register<IService, ServiceImpl>(Lifetime.Singleton);

// 具象型の登録
builder.Register<MyService>(Lifetime.Transient);

// ファクトリの登録
builder.RegisterFactory<IService>(c => new ServiceImpl(c.Resolve<IDep>()));

// インスタンスの登録
builder.RegisterInstance<IConfig>(configInstance);

// コンテナのビルド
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

prop.Value;                          // 現在の値を取得
prop.Value = newValue;               // 値を設定して通知
prop.SetWithoutNotify(value);        // 通知なしで設定
prop.Subscribe(handler);             // 変更をサブスクライブ
prop.SubscribeAndInvoke(handler);    // サブスクライブして即座に呼び出し
prop.Unsubscribe(handler);           // サブスクリプションを解除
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

## テスト

```bash
# 全テストを実行（Unityを閉じた状態で）
./run_tests.sh

# 機能テストのみ実行
UNITY_PATH="/path/to/Unity" PROJECT_PATH="/path/to/project"
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "!Performance"

# ベンチマークのみ実行
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "Performance"
```

**テストカバレッジ：**
- 330の機能テスト（強化されたDIおよびECSのエッジケース）
- 94のパフォーマンスベンチマーク（現実的なシミュレーションシナリオを追加）
- 全424テスト合格

---

## ライセンス

プロプライエタリ — 全著作権所有

---

## コントリビューション

本フレームワークはプライベートです。バグ報告や機能リクエストについては、メンテナーにお問い合わせください。

---

*パフォーマンスとクリーンアーキテクチャを念頭に、Unity 6向けに構築されました。*
