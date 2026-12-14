# Strada Framework

**고성능 Unity 프레임워크 — Patterns 아키텍처와 ECS 시뮬레이션의 통합**

> **언어**: [English](README.md) | [日本語](README.ja.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [한국어](README.ko.md)

[![Tests](https://img.shields.io/badge/tests-814%20passing-brightgreen)]()
[![Unity](https://img.shields.io/badge/Unity-6000.3%2B-blue)]()
[![.NET](https://img.shields.io/badge/.NET-Standard%202.1-purple)]()

Strada는 엔터프라이즈급 의존성 주입과 고성능 ECS를 결합하여 깔끔한 모듈러 아키텍처로 제공합니다. 익숙한 패턴으로 UI를 구축하면서 동시에 고성능 시뮬레이션에는 ECS를 활용할 수 있습니다. 패러다임 간의 선택을 강요하지 않습니다.

---

## 목차

- [주요 기능](#주요-기능)
- [설치](#설치)
- [빠른 시작](#빠른-시작)
- [성능](#성능)
- [문서](#문서)
- [아키텍처](#아키텍처)
- [API 레퍼런스](#api-레퍼런스)
- [테스트](#테스트)
- [라이선스](#라이선스)

---

## 주요 기능

### 의존성 주입 ([문서](Documentation~/DI.md))
- **컨테이너**: Expression 트리 컴파일 팩토리 (수동 `new()` 대비 1.56배 오버헤드)
- **수명 주기**: Singleton, Transient, Scoped — 스레드 안전 초기화 지원
- **해제**: LIFO 순서로 해제 (의존 대상보다 의존하는 객체가 먼저 해제)
- **자동 바인딩**: `[AutoRegister]`, `[AutoRegisterSingleton]` 등 어트리뷰트 기반 서비스 등록
- **순환 참조 감지**: 빌드 시점에 순환 의존성을 감지하여 런타임 오류 방지
- **Zero-alloc 리졸브**: Singleton/Scoped 경로에서 GC 할당 없음
- **스레드 안전**: Volatile 읽기, ConcurrentDictionary, 락 기반 해제 안전성 보장

### 엔티티 컴포넌트 시스템 ([문서](Documentation~/ECS.md))
- **SparseSet 저장소**: 캐시 친화적 컴포넌트 순회 (엔티티당 6-28ns)
- **쿼리 시스템**: `ForEach<T1...T16>()` — 최대 8개까지 수작성, 9-16개는 소스 생성
- **안전성**: `EntityCommandBuffer`를 통한 순회 중 안전한 구조 변경
- **병렬 작업**: Burst 컴파일 병렬 작업 (이전의 "17배" 수치는 관리 루프와 Burst 작업을 비교한 것이라 철회했으며 재측정 중)
- **엔티티 재활용**: 버전 추적을 통한 자동 인덱스 재사용
- **소스 생성**: 9-16개 컴포넌트에 대한 컴파일 타임 쿼리 생성

### 메시징 ([문서](Documentation~/Messaging.md))
- **EventBus**: 이벤트(발행/구독), 시그널(핸들러 하나, fire-and-forget), 쿼리(핸들러 하나, 값 반환)를 하나의 버스로 처리하며 배열 인덱스 디스패치와 비동기 버전을 제공
- **Zero-alloc 퍼블리시**: 구조체 기반 메시지, 박싱 없음
- **예외 격리**: 핸들러 실패가 다른 구독자에게 영향을 주지 않음

### Patterns-ECS 동기화 ([문서](Documentation~/Sync.md))
- **이벤트 기반 통합**: ECS 시스템이 ComponentChanged 이벤트를 발행하고 Patterns 컨트롤러가 구독
- **EntityMediator**: ECS 엔티티를 UI 뷰에 바인딩하며 자동 동기화 및 EventBus 통합 지원
- **양방향 흐름**: 컨트롤러가 EventBus를 통해 ECS에 시그널을 전송하고 이벤트를 수신

### 리액티브 바인딩 ([문서](Documentation~/Sync.md))
- **ReactiveProperty**: 변경 알림이 포함된 관찰 가능한 값
- **ReactiveCollection**: 추가/제거/초기화 이벤트가 포함된 관찰 가능한 리스트
- **ComputedProperty**: 자동 의존성 추적이 포함된 파생 값

### 모듈러 아키텍처 ([문서](Documentation~/Modules.md))
- **ModuleConfig**: ScriptableObject 기반 모듈 설정
- **인스펙터 시스템**: 드래그 앤 드롭으로 ECS 시스템 구성
- **IModuleBuilder**: VContainer와 유사한 플루언트 API로 DI 등록
- **시스템 탐색**: `[StradaSystem]` 어트리뷰트로 시스템 자동 검색
- **우선순위 정렬**: 모듈 초기화 순서 제어

### 유틸리티
- **ObjectPool**: 라이프사이클 훅(Spawn/Despawn)이 포함된 범용 풀링
- **StateMachine**: 조건부 전환이 포함된 타입 안전 FSM
- **TimerService**: 일시정지/재개를 지원하는 관리형 타이머

---

## 설치

Unity 프로젝트의 `Packages/manifest.json`에 다음을 추가하세요:

```json
{
  "dependencies": {
    "com.strada.core": "file:../Packages/com.strada.core"
  }
}
```

또는 `Packages/com.strada.core` 폴더를 프로젝트에 직접 복사하세요.

**요구 사항:**
- Unity 6000.3.22f1 이상 (Unity 6)
- .NET Standard 2.1

**검증된 환경.** `package.json`은 최소 버전을 명시하며, 실제로 컴파일하고 테스트한 조합은 아래와 같습니다. 이보다 오래된 패키지 버전은 테스트되지 않았으며 동작을 보장하지 않습니다.

| 역할 | Unity | com.unity.entities | com.unity.burst | com.unity.collections | 위치 |
|------|-------|--------------------|-----------------|-----------------------|-------|
| 최소 (package.json) | 6000.3.22f1 | 1.3.8 | 1.8.24 | 2.5.1 | 개발 머신, 전체 테스트 스위트 |
| CI 호스트 | 6000.5.7f1 | 1.3.8 | 1.8.24 | 2.5.1 | `Tools/ci/assemble-bench-project.sh`, GitHub Actions (dispatch) |

---

## 빠른 시작

### 의존성 주입

```csharp
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

// 방법 1: 수동 등록
var builder = new ContainerBuilder();
builder.Register<IPlayerService, PlayerService>(Lifetime.Singleton);
builder.Register<IInputService, InputService>(Lifetime.Singleton);
using var container = builder.Build();

// 방법 2: 어트리뷰트를 사용한 자동 바인딩
[AutoRegisterSingleton(As = typeof(IPlayerService))]
public class PlayerService : IPlayerService { }

[AutoRegisterTransient]
public class EnemyController { }

// 어트리뷰트가 적용된 모든 타입 자동 등록
var builder = new ContainerBuilder();
builder.RegisterAutoBindings();  // [AutoRegister*] 어트리뷰트를 스캔합니다
using var container = builder.Build();
```

### ECS 시스템

```csharp
using Strada.Core.ECS;
using Strada.Core.ECS.Query;

// 컴포넌트 정의 (반드시 언매니지드 구조체여야 합니다)
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Health : IComponent { public int Current, Max; }
public struct Damage : IComponent { public int Value; }

// 최대 8개 컴포넌트 쿼리 (수작성, 최적 성능)
entityManager.ForEach<Position, Velocity, Health, Damage>(
    (int entity, ref Position pos, ref Velocity vel, ref Health hp, ref Damage dmg) =>
    {
        pos.X += vel.X * deltaTime;
    });

// 9-16개 컴포넌트 쿼리 (소스 생성)
entityManager.ForEach<T1, T2, T3, T4, T5, T6, T7, T8, T9>(...);

// 또는 SystemBase를 사용하여 더 깔끔한 코드 작성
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

### 메시징

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// 메시지를 구조체로 정의
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

// 이벤트, 시그널, 쿼리를 하나의 버스로
var bus = new EventBus();

// 이벤트: 구독자 수 제한 없음, 토큰으로 이 구독을 해제
var token = bus.Subscribe<PlayerDamaged>(e => Debug.Log($"Player took {e.Damage} damage"));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });   // 무할당
token.Dispose();

// 시그널: 핸들러 정확히 하나, fire-and-forget
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnEnemyAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 10, Y = 20 });

// 쿼리: 핸들러 정확히 하나, 값을 반환
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

### 리액티브 프로퍼티

```csharp
using Strada.Core.Sync;

// 리액티브 프로퍼티 생성
var health = new ReactiveProperty<int>(100);

// 변경 사항 구독
health.Subscribe(value => healthBar.SetValue(value));

// 값 변경 시 구독자에게 자동 알림
health.Value = 75; // healthBar가 자동으로 업데이트됩니다
```

---

## 성능

Strada가 경쟁하는 프레임워크들과 같은 머신에서 한 번의 인터리브 실행으로 측정했습니다 (2026-09-17 20:30). Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state. 체크섬이 있는 행에서는 샘플마다 모든 후보의 값이 일치해야 합니다(체크섬이 없는 행은 ¹ 참고). 수동 `new()`, C# event, 일반 배열은 경쟁자가 아니라 하한선입니다. 스위트를 세 번 실행했고 모든 행의 우열은 세 번 모두 같았습니다. `Tools/comparative-bench~/`(README 참고)로 재현할 수 있고, 항목별 상세는 `Documentation~/Benchmarks.md`에 있습니다.

> **¹ 재측정 전까지 철회 (2026년 12월 감사).** 세 행이 Strada에 유리하게 서로 다른 작업을 측정했습니다. *child scope*에서는 경쟁자만 측정 구간 안에서 타입 등록과 자식 컨테이너 생성을 했고, *tag add/remove*에서는 (스위트의 다른 곳에서는 배치 API를 쓰면서) Unity Entities를 엔티티 하나씩 처리하게 했으며, *create 100k*에서는 측정 구간에 모든 엔티티 파괴도 포함됐습니다. build, scope, churn 행에는 아직 체크섬이 없습니다. 수정된 스위트 결과로 교체할 예정입니다.

### 메시징

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.7 ns | 10.1 ns | 14.0 ns | 1.02 µs (alloc) | 1.39x faster |
| Publish struct event, 10 subscribers | 45.6 ns | 40.3 ns | 42.9 ns | 1.83 µs (alloc) | 1.07x faster |
| Subscribe + unsubscribe churn | 183.6 ns | 477.6 ns | 489.4 ns | 1.46 µs | 1.02x faster |

### 의존성 주입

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

Editor/Mono 수치입니다. 패키지 내 스위트(`Tests/Runtime/Performance`, `Tests/Benchmarks`)에는 테스트별 고정 상한은 있지만 아직 베이스라인 비교가 없어 큰 성능 저하만 잡아내며, 기능 테스트는 핫 패스에서 정상 상태 할당이 0임을 검증합니다(`Tests/Runtime/Allocation`). `ForEach`, 풀, 타이머, 커맨드 버퍼, 바인딩은 아직 검증 대상이 아닙니다.

---

## 문서

| 문서 | 설명 |
|------|------|
| [모듈](Documentation~/Modules.md) | 모듈러 아키텍처, ModuleConfig, 인스펙터 구성 가능한 시스템 |
| [DI 컨테이너](Documentation~/DI.md) | 의존성 주입, 수명 주기, 스코프 |
| [ECS 시스템](Documentation~/ECS.md) | 엔티티, 컴포넌트, 쿼리, 시스템 |
| [메시징](Documentation~/Messaging.md) | EventBus: 이벤트, 시그널, 쿼리 |
| [동기화](Documentation~/Sync.md) | 리액티브 프로퍼티, 바인딩, EntityMediator |
| [풀링](Documentation~/Pooling.md) | 오브젝트 풀, 라이프사이클 훅 |
| [상태 머신](Documentation~/StateMachine.md) | 전환이 포함된 FSM |
| [타이머 서비스](Documentation~/TimerService.md) | 일시정지/재개를 지원하는 관리형 타이머 |
| [디버깅](Documentation~/Debugging.md) | 문제 해결, 일반적인 이슈, 디버깅 도구 |
| [벤치마크](Documentation~/Benchmarks.md) | 전체 성능 데이터 |

---

## 아키텍처

### 시스템 개요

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

### 데이터 흐름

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

### 폴더 구조

```
Packages/com.strada.core/
├── Runtime/
│   ├── DI/                    # 의존성 주입
│   │   ├── ContainerBuilder.cs
│   │   ├── Container.cs
│   │   ├── ContainerScope.cs
│   │   ├── Lifetime.cs
│   │   ├── Attributes/        # 자동 바인딩 어트리뷰트
│   │   │   └── AutoRegisterAttribute.cs
│   │   └── AutoBinding/       # 런타임 스캐너
│   │       └── RuntimeAutoBindingScanner.cs
│   ├── ECS/                   # 엔티티 컴포넌트 시스템
│   │   ├── Core/EntityManager.cs
│   │   ├── Storage/SparseSet.cs
│   │   ├── Query/QueryBuilder.cs
│   │   ├── Systems/SystemBase.cs
│   │   └── Jobs/ParallelComponentJob.cs
│   ├── Communication/         # 통합 메시징
│   │   └── EventBus.cs
│   ├── Commands/              # 시그널 핸들러 계약
│   │   └── ICommand.cs        # ISignalHandler<T>, IAsyncSignalHandler<T>
│   ├── Sync/                  # Patterns-ECS 통합
│   │   ├── ReactiveProperty.cs
│   │   ├── ComputedProperty.cs
│   │   ├── EntityMediator.cs
│   │   └── SyncEvents.cs
│   ├── Modules/               # 모듈러 아키텍처
│   │   ├── ModuleConfig.cs        # 기본 모듈 ScriptableObject
│   │   ├── IModuleBuilder.cs      # 플루언트 등록 API
│   │   ├── ModuleBuilder.cs       # 빌더 구현
│   │   ├── SystemRunner.cs        # 설정 기반 시스템 실행
│   │   ├── SystemEntry.cs         # 시스템 설정
│   │   ├── ServiceEntry.cs        # 서비스 설정
│   │   └── SystemAttributes.cs    # [StradaSystem] 어트리뷰트
│   ├── Bootstrap/             # 애플리케이션 부트스트랩
│   │   ├── GameBootstrapper.cs    # 메인 진입점
│   │   └── GameBootstrapperConfig.cs  # 중앙 오케스트레이터
│   ├── Pooling/               # 오브젝트 풀링
│   │   └── ObjectPool.cs
│   └── StateMachine/          # FSM
│       └── StateMachine.cs
├── Documentation~/            # 상세 문서
│   ├── Modules.md             # 모듈러 아키텍처 가이드
│   ├── DI.md                  # 의존성 주입 가이드
│   ├── ECS.md                 # 엔티티 컴포넌트 시스템 가이드
│   ├── Messaging.md           # EventBus ë©ìì§ ê°ì´ë
│   ├── Sync.md                # 리액티브 바인딩 가이드
│   ├── Pooling.md             # 오브젝트 풀링 가이드
│   ├── StateMachine.md        # FSM 가이드
│   └── Benchmarks.md          # 성능 벤치마크
├── SourceGenerationDI~/       # DI Roslyn 소스 생성기
│   └── StradaDISourceGenerator.cs  # DI 자동 바인딩 생성
├── SourceGenerationECS~/      # ECS Roslyn 소스 생성기
│   ├── StradaFactoryGenerator.cs   # 팩토리 생성
│   └── EntityQueryGenerator.cs     # 쿼리 T9-T16 생성
├── Editor/                    # 에디터 도구
└── Tests/                     # 테스트 스위트
    ├── Runtime/               # 기능 테스트 (324개)
    └── Performance/           # 벤치마크 (93개)
```

---

## API 레퍼런스

### ContainerBuilder

```csharp
// 인터페이스 → 구현체 등록
builder.Register<IService, ServiceImpl>(Lifetime.Singleton);

// 구체 타입 등록
builder.Register<MyService>(Lifetime.Transient);

// 팩토리 등록
builder.RegisterFactory<IService>(c => new ServiceImpl(c.Resolve<IDep>()));

// 인스턴스 등록
builder.RegisterInstance<IConfig>(configInstance);

// 컨테이너 빌드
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

prop.Value;                          // 현재 값 가져오기
prop.Value = newValue;               // 값 설정 및 알림
prop.SetWithoutNotify(value);        // 알림 없이 값 설정
prop.Subscribe(handler);             // 변경 사항 구독
prop.SubscribeAndInvoke(handler);    // 구독 및 즉시 호출
prop.Unsubscribe(handler);           // 구독 해제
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

## 테스트

```bash
# 모든 테스트 실행 (Unity가 닫혀 있어야 합니다)
./run_tests.sh

# 기능 테스트만 실행
UNITY_PATH="/path/to/Unity" PROJECT_PATH="/path/to/project"
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "!Performance"

# 벤치마크만 실행
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform playmode \
  -testCategory "Performance"
```

**테스트 커버리지:**
- 330개 기능 테스트 (강화된 DI 및 ECS 엣지 케이스)
- 94개 성능 벤치마크 (현실적인 시뮬레이션 시나리오 추가)
- 총 424개 테스트 모두 통과

---

## 라이선스

독점 소프트웨어 - 모든 권리 보유

---

## 기여

이 프레임워크는 비공개 프로젝트입니다. 버그 보고 또는 기능 요청은 관리자에게 문의하세요.

---

*성능과 클린 아키텍처를 염두에 두고 Unity 6용으로 구축되었습니다.*
