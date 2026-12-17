using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.ECS;
using Strada.Core.Editor.DataProviders;
using Strada.Core.Editor.DataProviders.Models;
using Strada.Core.Editor.Utilities;
using Strada.Core.Editor.Windows;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// The parsing, formatting and filtering the editor windows do outside IMGUI drawing
    /// (Faz 14: M05-34, M05-39, M05-47, M05-76, M05-79, M10-73).
    /// </summary>
    [TestFixture]
    public class EditorWindowLogicTests
    {
        struct Parent { }
        struct Child { }

        // M05-34: the bus tells its observer after the handlers ran, so a message published
        // inside a handler is logged before the message that caused it. The chain view only
        // looked at entries after the selected one and so never showed the child.
        [Test]
        public void ChainNeighbours_IncludeAChildLoggedBeforeItsParent()
        {
            var bus = new EventBus();
            var provider = BusDataProvider.Instance;
            provider.StopLogging();
            provider.ClearLog();
            try
            {
                provider.StartLogging();
                provider.AttachTo(bus);
                bus.Subscribe<Parent>(_ => bus.Publish(new Child()));
                bus.Publish(new Parent());

                var entries = provider.GetLogEntries();
                Assert.That(entries.Count, Is.EqualTo(2));
                Assert.That(entries[0].MessageType, Is.EqualTo(typeof(Child)), "the child is logged first");
                Assert.That(entries[1].MessageType, Is.EqualTo(typeof(Parent)));

                var chain = new List<MessageLogEntry>();
                // A wide threshold: the test is about direction, not about timer resolution.
                BusDebuggerWindow.CollectChainNeighbours(entries, 1, 10_000, chain);
                Assert.That(chain, Has.Member(entries[0]), "selecting the parent must show the child it published");
                Assert.That(chain, Has.No.Member(entries[1]), "the selected entry is not its own neighbour");
            }
            finally
            {
                provider.StopLogging();
                provider.ClearLog();
                bus.Dispose();
            }
        }

        // M05-76: the location ended at the first ')' after " (at ", so a path containing ')'
        // was cut short and could not be opened.
        [Test]
        public void StackTraceLine_KeepsAParenthesisInsideThePath()
        {
            const string line = "Game.Foo:Bar () (at Assets/Scripts (Old)/Foo.cs:42)";

            Assert.That(StradaLogWindow.TrySplitStackTraceLine(line, out var method, out var location), Is.True);
            Assert.That(method, Is.EqualTo("Game.Foo:Bar ()"));
            Assert.That(location, Is.EqualTo("Assets/Scripts (Old)/Foo.cs:42"));
        }

        [Test]
        public void StackTraceLine_WithoutLocationIsNotSplit()
        {
            Assert.That(StradaLogWindow.TrySplitStackTraceLine("Game.Foo:Bar ()", out _, out _), Is.False);
        }

        // M05-39: change was "formatted text differs", and floats were formatted with F4, so a
        // change smaller than 1e-4 was never counted.
        [Test]
        public void WatchedValue_ASubFormatChangeIsAChange()
        {
            object before = 1.00001f, after = 1.00002f;
            var beforeText = ReactivePropertyWatcherWindow.FormatValue(before);
            var afterText = ReactivePropertyWatcherWindow.FormatValue(after);

            Assert.That(ReactivePropertyWatcherWindow.ValueChanged(before, after, beforeText, afterText), Is.True);
            Assert.That(ReactivePropertyWatcherWindow.ValueChanged(before, 1.00001f, beforeText, beforeText), Is.False);
        }

        [Test]
        public void WatchedValue_IsFormattedTheSameInEveryCulture()
        {
            var saved = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                Assert.That(ReactivePropertyWatcherWindow.FormatValue(1.5f), Is.EqualTo("1.5000"));
                Assert.That(ReactivePropertyWatcherWindow.FormatValue(2.25d), Is.EqualTo("2.2500"));
                Assert.That(ReactivePropertyWatcherWindow.FormatValue(new Vector2(1.5f, 2f)), Is.EqualTo("(1.500, 2.000)"));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = saved;
            }
        }

        private class ConfigWithoutValidator : ScriptableObject { }

        private class ConfigWithValidator : ScriptableObject
        {
            public bool Validate() => true;
        }

        // M05-47: a config without a Validate() method came back IsValid with nothing to say
        // so, and "All N configs passed" counted it.
        [Test]
        public void ValidateConfig_FlagsAnAssetWithNoValidator()
        {
            var window = ScriptableObject.CreateInstance<StradaConfigDataManagerWindow>();
            var bare = ScriptableObject.CreateInstance<ConfigWithoutValidator>();
            var checkedOne = ScriptableObject.CreateInstance<ConfigWithValidator>();
            try
            {
                var skipped = window.ValidateConfig(new StradaConfigDataManagerWindow.ConfigAsset { Asset = bare, Name = "bare" });
                Assert.That(skipped.IsValid, Is.True, "no validator is not a failure");
                Assert.That(skipped.NoValidator, Is.True);

                var validated = window.ValidateConfig(new StradaConfigDataManagerWindow.ConfigAsset { Asset = checkedOne, Name = "checked" });
                Assert.That(validated.IsValid, Is.True);
                Assert.That(validated.NoValidator, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(bare);
                Object.DestroyImmediate(checkedOne);
                Object.DestroyImmediate(window);
            }
        }

        // M05-79: a threshold typed as 0 or below made the bar span 0 or negative, and the
        // bar width and marker positions NaN or infinite.
        [Test]
        public void TimingBar_ANonPositiveSpanDrawsNothing()
        {
            Assert.That(StradaEditorStyles.TimingBarFraction(3.0, 0f), Is.EqualTo(0f));
            Assert.That(StradaEditorStyles.TimingBarFraction(3.0, -2f), Is.EqualTo(0f));
            Assert.That(StradaEditorStyles.TimingBarFraction(5.0, 10f), Is.EqualTo(0.5f));
            Assert.That(StradaEditorStyles.TimingBarFraction(50.0, 10f), Is.EqualTo(1f));
        }

        struct OpenComponent<T> : IComponent where T : struct { public T Value; }
        struct OpenComponentWithoutField<T> : IComponent { public int Value; }
        struct ClosedComponent : IComponent { public int Value; }

        // M10-73: an open generic struct passed the component-type check and was offered in
        // the Entity Inspector and Query Tester.
        [Test]
        public void PickableComponentType_RejectsOpenGenerics()
        {
            Assert.That(EntityInspectorOps.IsPickableComponentType(typeof(OpenComponent<>)), Is.False);
            Assert.That(EntityInspectorOps.IsPickableComponentType(typeof(OpenComponentWithoutField<>)), Is.False);
            Assert.That(EntityInspectorOps.IsPickableComponentType(typeof(OpenComponent<int>)), Is.True);
            Assert.That(EntityInspectorOps.IsPickableComponentType(typeof(ClosedComponent)), Is.True);
        }
    }
}
