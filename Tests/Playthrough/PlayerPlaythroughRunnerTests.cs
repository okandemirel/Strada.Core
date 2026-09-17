using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Play.Tests
{
    /// <summary>
    /// H-07: the runner driven in play mode against a fake game. The game's own
    /// IActiveSession decides which session was played; the driver's acceptance alone
    /// does not. These compile only with STRADA_PLAYTHROUGH, like the runner itself.
    /// </summary>
    [TestFixture]
    public class PlayerPlaythroughRunnerTests
    {
        /// <summary>Accepts every StartSession but always runs session 1, and says so.</summary>
        public sealed class ClampingGame : IPlaythroughDriver, IActiveSession, ISessionCatalog
        {
            public int Requested;
            public string Phase => Requested > 0 ? "playing" : "menu";
            public bool IsSessionActive => false;
            public PlaythroughOutcome Outcome => PlaythroughOutcome.None;
            public bool StartSession(int index) { Requested = index; return true; }
            public bool Act() => false;
            public int ActiveSession => Requested > 0 ? 1 : 0;
            public int SessionCount => 3;
        }

        /// <summary>Accepts every StartSession and registers no identity service.</summary>
        public sealed class SilentGame : IPlaythroughDriver
        {
            public string Phase => "playing";
            public bool IsSessionActive => false;
            public PlaythroughOutcome Outcome => PlaythroughOutcome.None;
            public bool StartSession(int index) => true;
            public bool Act() => false;
        }

        public class ClampingGameModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                var game = new ClampingGame();
                builder.RegisterInstance<IPlaythroughDriver>(game);
                builder.RegisterInstance<IActiveSession>(game);
                builder.RegisterInstance<ISessionCatalog>(game);
            }
        }

        public class SilentGameModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterInstance<IPlaythroughDriver>(new SilentGame());
        }

        private readonly List<UnityEngine.Object> _cleanup = new List<UnityEngine.Object>();
        private GameObject _go;
        private PlayerPlaythroughRunner _runner;
        private string _json;
        private Func<string[]> _originalCommandLine;
        private Action<int> _originalQuit;

        [SetUp]
        public void SetUp()
        {
            _originalCommandLine = PlayerPlaythroughRunner.CommandLine;
            _originalQuit = PlayerPlaythroughRunner.Quit;
            _json = Path.Combine(Application.temporaryCachePath, "strada-playthrough-test.json");
            LogAssert.ignoreFailingMessages = true;
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            PlayerPlaythroughRunner.CommandLine = _originalCommandLine;
            PlayerPlaythroughRunner.Quit = _originalQuit;
            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            if (_go != null) UnityEngine.Object.DestroyImmediate(_go);
            foreach (var o in _cleanup) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _cleanup.Clear();
            if (File.Exists(_json)) File.Delete(_json);
        }

        private void Bootstrap<TModule>() where TModule : ModuleConfig
        {
            var module = ScriptableObject.CreateInstance<TModule>();
            _cleanup.Add(module);
            var config = ScriptableObject.CreateInstance<GameBootstrapperConfig>();
            _cleanup.Add(config);
            typeof(GameBootstrapperConfig).GetField("_modules", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, new List<ModuleEntry> { new ModuleEntry(module) });
            typeof(GameBootstrapperConfig).GetField("_asyncInitialization", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, false);
            typeof(GameBootstrapperConfig).GetField("_validateOnStart", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, false);
            _go = new GameObject("bootstrapper");
            _go.SetActive(false);
            var b = _go.AddComponent<GameBootstrapper>();
            typeof(GameBootstrapper).GetField("_gameConfig", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(b, config);
            _go.SetActive(true);
        }

        private IEnumerator RunSession(int requested, out Func<int?> exitCode)
        {
            int? code = null;
            exitCode = () => code;
            PlayerPlaythroughRunner.CommandLine = () => new[]
            {
                "-stradaPlaythrough", _json,
                "-stradaPlaythroughSession", requested.ToString(),
                "-stradaPlaythroughDeadline", "1",
                "-stradaPlaythroughBootDeadline", "5",
            };
            PlayerPlaythroughRunner.Quit = c => code = c;
            _runner = PlayerPlaythroughRunner.Launch(_json);
            return WaitForQuit(() => code);
        }

        private static IEnumerator WaitForQuit(Func<int?> code)
        {
            var deadline = Time.realtimeSinceStartup + 20f;
            while (code() == null && Time.realtimeSinceStartup < deadline) yield return null;
        }

        [UnityTest]
        public IEnumerator AGameThatRunsADifferentSessionThanRequested_IsRecordedAsUnverified()
        {
            Bootstrap<ClampingGameModule>();
            yield return RunSession(2, out var exitCode);

            Assert.That(exitCode(), Is.Not.Null, "the runner must quit on its own");
            var record = _runner.Current;
            Assert.That(record.sessions, Has.Count.EqualTo(1));
            var s = record.sessions[0];
            Assert.That(s.requestedIndex, Is.EqualTo(2));
            Assert.That(s.startAccepted, Is.True, "the driver accepted the request");
            Assert.That(s.observedIndex, Is.EqualTo(1), "the game reported session 1");
            Assert.That(s.index, Is.EqualTo(1), "the record carries what the game said is running");
            Assert.That(s.identityVerified, Is.False, "acceptance alone must not certify session 2");
            Assert.That(s.identitySource, Is.EqualTo(PlaythroughIdentity.SourceUnverified));
            Assert.That(record.sessionCount, Is.EqualTo(3));
            Assert.That(File.Exists(_json), Is.True, "the record is written even in play mode");
        }

        [UnityTest]
        public IEnumerator AGameWithoutAnIdentityService_KeepsTheDriversAcceptance()
        {
            Bootstrap<SilentGameModule>();
            yield return RunSession(2, out var exitCode);

            Assert.That(exitCode(), Is.EqualTo(0), "started, and no outcome was required");
            var s = _runner.Current.sessions[0];
            Assert.That(s.observedIndex, Is.EqualTo(-1), "absence is its own value, not zero");
            Assert.That(s.identityVerified, Is.True);
            Assert.That(s.identitySource, Is.EqualTo(PlaythroughIdentity.SourceStartAcceptance));
            Assert.That(s.index, Is.EqualTo(2));
        }
    }
}
