using System;
using NUnit.Framework;
using Strada.Core.Sync;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Modules;
using Strada.Core.Patterns;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    [TestFixture]
    [Category("Performance")]
    public class MVCSPerformanceTests
    {
        private IContainer _container;

        [SetUp]
        public void SetUp()
        {
            var builder = new ContainerBuilder();
            builder.Register<EventBus>(Lifetime.Singleton);
            // Backing registrations for the [Inject] members on BenchmarkService and
            // BenchmarkController. Without them InjectionProcessor has nothing to resolve and
            // the injection benchmarks below reduce to a dictionary lookup over empty lists.
            builder.Register<BenchmarkDependencyA>(Lifetime.Singleton);
            builder.Register<BenchmarkDependencyB>(Lifetime.Singleton);
            builder.Register<BenchmarkDependencyC>(Lifetime.Singleton);
            _container = builder.Build();
        }

        [TearDown]
        public void TearDown()
        {
            _container?.Dispose();
        }

        [Test]
        public void Benchmark_InjectionProcessor_10k_Injections()
        {
            const int Iterations = 10000;
            const int Warmup = 100;

            for (int i = 0; i < Warmup; i++)
            {
                var service = new BenchmarkService();
                InjectionProcessor.Inject(service, _container);
            }

            bool injected = true;

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_InjectionProcessor_10k_Injections", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var service = new BenchmarkService();
                    InjectionProcessor.Inject(service, _container);
                    injected &= service.DependenciesInjected;
                }
            });

            double avgMicroseconds = r.PerOpNs(Iterations) / 1000;

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] InjectionProcessor ({Iterations} injections):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}μs per injection");

            Assert.IsTrue(injected, "Every injection must fill all three [Inject] fields");
            // Raised from 100ms: BenchmarkService now carries three [Inject] fields, so each
            // iteration pays three container resolves plus three reflective field writes rather
            // than iterating three empty lists.
            Assert.Less(r.MedianMs, 300, "Injection too slow (Target: <300ms for 10k x 3 fields)");
        }

        [Test]
        public void Benchmark_ReactiveProperty_100k_Updates()
        {
            const int Iterations = 100000;
            const int Warmup = 1000;

            var property = new ReactiveProperty<int>(0);
            int notifyCount = 0;
            property.Subscribe(_ => notifyCount++);

            for (int i = 0; i < Warmup; i++)
                property.Value = i;

            notifyCount = 0;
            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_ReactiveProperty_100k_Updates", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    property.Value = i;
                }
            }, reset: () => notifyCount = 0);

            double avgNanoseconds = r.PerOpNs(Iterations);

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] ReactiveProperty Updates ({Iterations} updates):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Notifications: {notifyCount}");
            UnityEngine.Debug.Log($"  Avg: {avgNanoseconds:F0}ns per update");

            Assert.Less(r.MedianMs, 50, "ReactiveProperty updates too slow");
        }

        [Test]
        public void Benchmark_ReactiveProperty_MultipleSubscribers()
        {
            const int Subscribers = 10;
            const int Iterations = 10000;

            var property = new ReactiveProperty<int>(0);
            int[] counts = new int[Subscribers];

            for (int s = 0; s < Subscribers; s++)
            {
                int idx = s;
                property.Subscribe(_ => counts[idx]++);
            }

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_ReactiveProperty_MultipleSubscribers", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    property.Value = i;
                }
            });

            double avgMicroseconds = r.PerOpNs(Iterations) / 1000;

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] ReactiveProperty with {Subscribers} subscribers ({Iterations} updates):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}μs per update (dispatching to {Subscribers} subscribers)");

            Assert.Less(r.MedianMs, 100, "ReactiveProperty multi-subscriber too slow");
        }

        [Test]
        public void Benchmark_ContainerScope_10k_Resolutions()
        {
            const int Iterations = 10000;
            const int Warmup = 100;

            var builder = new ContainerBuilder();
            builder.Register<LocalService>(Lifetime.Singleton);
            var scopedContainer = builder.Build();

            for (int i = 0; i < Warmup; i++)
                scopedContainer.Resolve<LocalService>();

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_ContainerScope_10k_Resolutions", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var svc = scopedContainer.Resolve<LocalService>();
                }
            });

            double avgNanoseconds = r.PerOpNs(Iterations);

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] Container Resolution ({Iterations} resolutions):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgNanoseconds:F0}ns per resolution");

            scopedContainer.Dispose();

            Assert.Less(r.MedianMs, 10, "Container resolution too slow");
        }

        [Test]
        public void Benchmark_ContainerScope_NestedScopes()
        {
            const int Depth = 10;
            const int Iterations = 10000;

            var builder = new ContainerBuilder();
            builder.Register<LocalService>(Lifetime.Scoped);
            var rootContainer = builder.Build();

            IContainerScope current = rootContainer.CreateScope();
            for (int d = 0; d < Depth - 1; d++)
            {
                current = current.CreateScope();
            }

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_ContainerScope_NestedScopes", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var svc = current.Resolve<LocalService>();
                }
            });

            double avgNanoseconds = r.PerOpNs(Iterations);

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] Nested Scope ({Depth} levels, {Iterations} resolutions):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgNanoseconds:F0}ns per resolution");

            ((IDisposable)current).Dispose();
            rootContainer.Dispose();

            Assert.Less(r.MedianMs, 20, "Nested scope resolution too slow");
        }

        [Test]
        public void Benchmark_Controller_Lifecycle()
        {
            const int Iterations = 1000;
            bool injected = true;

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_Controller_Lifecycle", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var controller = new BenchmarkController();
                    InjectionProcessor.Inject(controller, _container);
                    injected &= controller.DependenciesInjected;
                    controller.Initialize();
                    controller.Dispose();
                }
            });

            double avgMicroseconds = r.PerOpNs(Iterations) / 1000;

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] Controller Full Lifecycle ({Iterations} cycles):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}μs per cycle (create+inject+init+dispose)");

            Assert.IsTrue(injected, "The inject step of the lifecycle must actually inject something");
            Assert.Less(r.MedianMs, 500, "Controller lifecycle too slow");
        }

        [Test]
        public void Benchmark_Model_PropertyCreation()
        {
            const int Properties = 100;
            const int Iterations = 1000;

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_Model_PropertyCreation", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var model = new MultiPropertyModel(Properties);
                    model.Initialize();
                    model.Dispose();
                }
            });

            double avgMicroseconds = r.PerOpNs(Iterations) / 1000;

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] Model with {Properties} Properties ({Iterations} cycles):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}μs per cycle");

            Assert.Less(r.MedianMs, 1000, "Model property creation too slow");
        }

        [Test]
        public void Benchmark_ReactiveCollection_Operations()
        {
            const int Items = 10000;
            const int Warmup = 100;

            ReactiveCollection<int> collection = null;
            int addCount = 0;
            int removeCount = 0;

            // The state the base measured add from: a new collection with both subscribers,
            // warmed and cleared. Rebuilt untimed before every sample, so every add sample pays
            // the backing list's growth, as the single measured pass did.
            void Prepare()
            {
                collection?.Dispose();
                collection = new ReactiveCollection<int>();
                collection.OnAdd(_ => addCount++);
                collection.OnRemove(_ => removeCount++);

                for (int i = 0; i < Warmup; i++)
                {
                    collection.Add(i);
                    collection.Remove(i);
                }
                collection.Clear();
                addCount = 0;
                removeCount = 0;
            }

            var add = Bench.Measure("MVCSPerformanceTests.Benchmark_ReactiveCollection_Operations/Add", () =>
            {
                for (int i = 0; i < Items; i++)
                {
                    collection.Add(i);
                }
            }, reset: Prepare);

            // The base removed right after the measured add: prepared, then filled (untimed).
            var remove = Bench.Measure("MVCSPerformanceTests.Benchmark_ReactiveCollection_Operations/Remove", () =>
            {
                for (int i = Items - 1; i >= 0; i--)
                {
                    collection.Remove(i);
                }
            }, reset: () =>
            {
                Prepare();
                for (int i = 0; i < Items; i++) collection.Add(i);
                addCount = Items;
            });

            double avgAddNs = add.PerOpNs(Items);
            double avgRemoveNs = remove.PerOpNs(Items);

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] ReactiveCollection ({Items} items):");
            UnityEngine.Debug.Log($"  Add: {add.MedianMs:F3}ms total, {avgAddNs:F0}ns avg");
            UnityEngine.Debug.Log($"  Remove: {remove.MedianMs:F3}ms total, {avgRemoveNs:F0}ns avg");
            UnityEngine.Debug.Log($"  Add notifications: {addCount}, Remove notifications: {removeCount}");

            Assert.Less(add.MedianMs, 50, "Collection add too slow");
            Assert.Less(remove.MedianMs, 100, "Collection remove too slow");
        }

        [Test]
        public void Benchmark_ModuleInstaller_Lifecycle()
        {
            const int Iterations = 1000;
            var builder = new ContainerBuilder();
            bool wired = true;

            var r = Bench.Measure("MVCSPerformanceTests.Benchmark_ModuleInstaller_Lifecycle", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    var installer = new BenchmarkModuleInstaller();
                    installer.Install(builder);
                    installer.Initialize(_container);
                    wired &= installer.Bus != null && installer.DependencyA != null && installer.DependencyB != null;
                    installer.Shutdown();
                }
            }, reset: () => builder = new ContainerBuilder());

            double avgMicroseconds = r.PerOpNs(Iterations) / 1000;

            UnityEngine.Debug.Log($"[MVCS BENCHMARK] Module Full Lifecycle ({Iterations} cycles):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}μs per full lifecycle");

            Assert.IsTrue(wired, "Initialize must resolve the services Install registered");
            Assert.Less(r.MedianMs, 200, "Module lifecycle too slow");
        }

        private class LocalService { }

        private class BenchmarkDependencyA { }
        private class BenchmarkDependencyB { }
        private class BenchmarkDependencyC { }

        // Carries real [Inject] members. With none, InjectionProcessor.Inject is a
        // ConcurrentDictionary lookup followed by three foreach loops over empty arrays, which
        // is what "10k injections" used to measure.
        private class BenchmarkService : Service
        {
            [Inject] private BenchmarkDependencyA _a = null;
            [Inject] private BenchmarkDependencyB _b = null;
            [Inject] private BenchmarkDependencyC _c = null;

            public bool DependenciesInjected => _a != null && _b != null && _c != null;

            protected override void OnInitialize() { }
        }

        private class BenchmarkController : Controller
        {
            [Inject] private EventBus _bus = null;
            [Inject] private BenchmarkDependencyA _a = null;

            public bool DependenciesInjected => _bus != null && _a != null;

            protected override void OnInitialize() { }
        }

        private class MultiPropertyModel : Model
        {
            private readonly int _propertyCount;
            private ReactiveProperty<int>[] _properties;

            public MultiPropertyModel(int propertyCount)
            {
                _propertyCount = propertyCount;
            }

            protected override void OnInitialize()
            {
                _properties = new ReactiveProperty<int>[_propertyCount];
                for (int i = 0; i < _propertyCount; i++)
                {
                    _properties[i] = CreateProperty(i);
                }
            }
        }

        // Three empty bodies made "Module Full Lifecycle" a measurement of 1,000 small
        // allocations and 3,000 no-op calls. An installer's actual cost is registration during
        // Install and resolution during Initialize, so it does both here.
        private class BenchmarkModuleInstaller : IModuleInstaller
        {
            public EventBus Bus;
            public BenchmarkDependencyA DependencyA;
            public BenchmarkDependencyB DependencyB;

            public void Install(IContainerBuilder builder)
            {
                builder.Register<BenchmarkDependencyA>(Lifetime.Singleton);
                builder.Register<BenchmarkDependencyB>(Lifetime.Singleton);
                builder.Register<BenchmarkDependencyC>(Lifetime.Singleton);
            }

            public void Initialize(IContainer container)
            {
                Bus = container.Resolve<EventBus>();
                DependencyA = container.Resolve<BenchmarkDependencyA>();
                DependencyB = container.Resolve<BenchmarkDependencyB>();
            }

            public void Shutdown()
            {
                Bus = null;
                DependencyA = null;
                DependencyB = null;
            }
        }
    }
}
