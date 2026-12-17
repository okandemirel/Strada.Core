using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// M09-38: no test bootstrapped modules that declare dependencies, so the order the
    /// bootstrapper derives from them was unchecked.
    /// M10-60: two enabled assets of one ModuleConfig type passed validation, then failed at
    /// install, which refuses the second.
    /// M04-72: an empty dependency slot (what the inspector's "+" adds) made validation throw
    /// a NullReferenceException in its cycle check.
    /// </summary>
    [TestFixture]
    public sealed class GameBootstrapperModuleOrderTests
    {
        private static readonly List<string> s_initialized = new List<string>();

        public abstract class OrderedModule : ModuleConfig
        {
            public void DependOn(params ModuleConfig[] modules) => _dependencies = new List<ModuleConfig>(modules);
            public override void Initialize(IServiceLocator services) => s_initialized.Add(GetType().Name);
        }

        public sealed class FirstModule : OrderedModule { }
        public sealed class SecondModule : OrderedModule { }
        public sealed class ThirdModule : OrderedModule { }

        private static readonly BindingFlags Field = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly List<Object> _cleanup = new List<Object>();
        private GameObject _go;

        [SetUp]
        public void SetUp() => s_initialized.Clear();

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.DestroyImmediate(_go);
            foreach (var o in _cleanup) if (o != null) Object.DestroyImmediate(o);
            _cleanup.Clear();
        }

        private T Module<T>(int priority) where T : ModuleConfig
        {
            var m = ScriptableObject.CreateInstance<T>();
            typeof(ModuleConfig).GetField("_priority", Field).SetValue(m, priority);
            _cleanup.Add(m);
            return m;
        }

        private GameBootstrapperConfig Config(bool validateOnStart, params ModuleConfig[] modules)
        {
            var config = ScriptableObject.CreateInstance<GameBootstrapperConfig>();
            _cleanup.Add(config);
            var entries = new List<ModuleEntry>();
            foreach (var m in modules) entries.Add(new ModuleEntry(m));
            typeof(GameBootstrapperConfig).GetField("_modules", Field).SetValue(config, entries);
            typeof(GameBootstrapperConfig).GetField("_asyncInitialization", Field).SetValue(config, false);
            typeof(GameBootstrapperConfig).GetField("_validateOnStart", Field).SetValue(config, validateOnStart);
            return config;
        }

        private GameBootstrapper Bootstrap(GameBootstrapperConfig config)
        {
            _go = new GameObject("bootstrapper");
            _go.SetActive(false);
            var bootstrapper = _go.AddComponent<GameBootstrapper>();
            typeof(GameBootstrapper).GetField("_gameConfig", Field).SetValue(bootstrapper, config);
            _go.SetActive(true);
            return bootstrapper;
        }

        private static IEnumerator UntilSettled(GameBootstrapper b)
        {
            for (var i = 0; i < 120 && b != null && b.State == BootstrapState.Initializing; i++)
                yield return null;
        }

        [UnityTest]
        public IEnumerator ADependency_IsInitializedBeforeItsDependent_WhateverTheirPriorities()
        {
            var first = Module<FirstModule>(0);
            var second = Module<SecondModule>(10);
            var third = Module<ThirdModule>(20);
            // By priority alone the order would be First, Second, Third.
            first.DependOn(third);
            var b = Bootstrap(Config(true, first, second, third));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(s_initialized, Is.EqualTo(new[] { "ThirdModule", "FirstModule", "SecondModule" }));
            Assert.That(b.InitializedModules, Is.EqualTo(new ModuleConfig[] { third, first, second }));
        }

        [UnityTest]
        public IEnumerator WithoutDependencies_ModulesInitializeInPriorityOrder()
        {
            var first = Module<FirstModule>(20);
            var second = Module<SecondModule>(10);
            var b = Bootstrap(Config(true, first, second));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(s_initialized, Is.EqualTo(new[] { "SecondModule", "FirstModule" }));
        }

        [Test]
        public void TwoEnabledAssetsOfOneModuleType_FailValidation()
        {
            var config = Config(true, Module<FirstModule>(0), Module<FirstModule>(1), Module<SecondModule>(2));

            Assert.That(config.Validate(out var errors), Is.False);
            Assert.That(errors, Has.Some.Contains(nameof(FirstModule)));
        }

        [Test]
        public void AnEmptyDependencySlot_IsKept_AndValidationIgnoresIt()
        {
            var module = Module<FirstModule>(0);
            module.DependOn(new ModuleConfig[] { null });
            typeof(ModuleConfig).GetMethod("OnValidate", Field).Invoke(module, null);
            Assert.That(module.Dependencies, Has.Count.EqualTo(1), "the slot the inspector's + added stays for an asset to be dropped into");

            var config = Config(true, module);
            List<string> errors = null;
            Assert.DoesNotThrow(() => config.Validate(out errors));
            Assert.That(errors, Is.Empty);
        }
    }
}
