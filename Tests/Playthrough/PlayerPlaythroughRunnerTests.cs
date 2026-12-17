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
        /// <summary>
        /// Accepts every StartSession but always runs session 1, and says so. It plays and wins
        /// that session (M09-40: a fake that never acted or won could not show that a WON wrong
        /// session still fails the run).
        /// </summary>
        public sealed class ClampingGame : IPlaythroughDriver, IActiveSession, ISessionCatalog
        {
            public int Requested;
            public int Acts;
            public string Phase => Requested > 0 ? "playing" : "menu";
            public bool IsSessionActive => false;
            public PlaythroughOutcome Outcome => Acts >= 2 ? PlaythroughOutcome.Won : PlaythroughOutcome.None;
            public bool StartSession(int index) { Requested = index; return true; }
            public bool Act() { Acts++; return true; }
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

        /// <summary>Its Act throws; the session still ends in a win after a few frames.</summary>
        public sealed class ThrowingGame : IPlaythroughDriver
        {
            public int Acts;
            public string Phase => "playing";
            public bool IsSessionActive => false;
            public PlaythroughOutcome Outcome => Acts >= 3 ? PlaythroughOutcome.Won : PlaythroughOutcome.None;
            public bool StartSession(int index) => true;
            public bool Act() { Acts++; throw new InvalidOperationException("Act failed on purpose"); }
        }

        /// <summary>Thirteen levels; each is won as soon as it starts.</summary>
        public sealed class ManyLevelsGame : IPlaythroughDriver, ISessionCatalog
        {
            public string Phase => "playing";
            public bool IsSessionActive => false;
            public PlaythroughOutcome Outcome => PlaythroughOutcome.Won;
            public bool StartSession(int index) => true;
            public bool Act() => false;
            public int SessionCount => 13;
        }

        /// <summary>Starts session 3 by itself and says so; StartSession is never needed.</summary>
        public sealed class AutoStartingGame : IPlaythroughDriver, IActiveSession
        {
            public string Phase => "playing";
            public bool IsSessionActive => true;
            public PlaythroughOutcome Outcome => PlaythroughOutcome.None;
            public bool StartSession(int index) => true;
            public bool Act() => false;
            public int ActiveSession => 3;
        }

        public class AutoStartingGameModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                var game = new AutoStartingGame();
                builder.RegisterInstance<IPlaythroughDriver>(game);
                builder.RegisterInstance<IActiveSession>(game);
            }
        }

        public class ThrowingGameModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterInstance<IPlaythroughDriver>(new ThrowingGame());
        }

        public class ManyLevelsGameModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                var game = new ManyLevelsGame();
                builder.RegisterInstance<IPlaythroughDriver>(game);
                builder.RegisterInstance<ISessionCatalog>(game);
            }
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
            // M09-85: one file per test, so a record left by another test (or another run)
            // can never stand in for this one.
            _json = Path.Combine(Application.temporaryCachePath, "strada-playthrough-test-" + Guid.NewGuid().ToString("N") + ".json");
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

        /// <summary><paramref name="requested"/> 0 leaves -stradaPlaythroughSession off the command line.</summary>
        private IEnumerator RunSession(int requested, out Func<int?> exitCode, params string[] extraArgs)
        {
            int? code = null;
            exitCode = () => code;
            var args = new List<string>
            {
                "-stradaPlaythrough", _json,
                "-stradaPlaythroughDeadline", "1",
                "-stradaPlaythroughBootDeadline", "5",
            };
            if (requested > 0) args.AddRange(new[] { "-stradaPlaythroughSession", requested.ToString() });
            args.AddRange(extraArgs);
            PlayerPlaythroughRunner.CommandLine = () => args.ToArray();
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
            // M10-19: the wrong session was played, so the run is not a success.
            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(_runner.Current.exitReason, Is.EqualTo("identity-mismatch"));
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
            Assert.That(s.reachedOutcome, Is.True, "the wrong session was won, and the run still fails");

            // M09-85: the file must hold this run's record, not merely exist.
            Assert.That(File.Exists(_json), Is.True, "the record is written even in play mode");
            var onDisk = JsonUtility.FromJson<PlayerPlaythroughRunner.Record>(File.ReadAllText(_json));
            Assert.That(onDisk.exitReason, Is.EqualTo("identity-mismatch"));
            Assert.That(onDisk.sessions, Has.Count.EqualTo(1));
            Assert.That(onDisk.sessions[0].requestedIndex, Is.EqualTo(2));
            Assert.That(onDisk.sessions[0].observedIndex, Is.EqualTo(1));
            Assert.That(onDisk.sessions[0].identityVerified, Is.False);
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

        // M10-19: Playthrough.md promises 30 for an exception in play; an Act that threw every
        // frame exited 0 as long as the session still ended.
        [UnityTest]
        public IEnumerator AnExceptionInPlay_FailsTheRun_EvenWhenTheSessionIsWon()
        {
            Bootstrap<ThrowingGameModule>();
            yield return RunSession(1, out var exitCode);

            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.NoOutcome));
            var record = _runner.Current;
            Assert.That(record.exitReason, Is.EqualTo("play-exception"));
            Assert.That(record.sessions[0].reachedOutcome, Is.True, "the session was won");
            Assert.That(record.sessions[0].playErrors, Is.GreaterThan(0));
        }

        // M04-09 / M10-18: `all` over thirteen levels played twelve and exited 0.
        [UnityTest]
        public IEnumerator SessionsBeyondTheLimit_AreRecordedAndFailTheRun()
        {
            Bootstrap<ManyLevelsGameModule>();
            yield return RunSession(1, out var exitCode, "-stradaPlaythroughSessions", "all", "-stradaPlaythroughOutcomeRequired", "1");

            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.SessionLimit));
            var record = _runner.Current;
            Assert.That(record.exitReason, Is.EqualTo("session-limit"));
            Assert.That(record.sessions, Has.Count.EqualTo(PlaythroughVerdict.MaxSessionsPerRun));
            Assert.That(record.requestedSessions, Is.EqualTo(13));
            Assert.That(record.sessionsBeyondLimit, Is.EqualTo(1));
        }

        // M04-08: `-stradaCaptureDir ""` threw in CreateDirectory and aborted the run.
        [UnityTest]
        public IEnumerator AnEmptyCaptureDirectory_MeansNoCaptures_NotAnAbortedRun()
        {
            Bootstrap<SilentGameModule>();
            yield return RunSession(1, out var exitCode, "-stradaCaptureDir", "");

            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.Success));
            Assert.That(_runner.Current.exitReason, Is.EqualTo("ok"));
            Assert.That(_runner.Current.framesCaptured, Is.EqualTo(0));
        }

        // An auto-started session is adopted; with no session named on the command line, the
        // default index is not a request, so a game that started session 3 is not a mismatch.
        [UnityTest]
        public IEnumerator AnAdoptedSession_WithNoSessionNamed_IsNotAMismatch()
        {
            Bootstrap<AutoStartingGameModule>();
            yield return RunSession(0, out var exitCode);

            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.Success));
            var s = _runner.Current.sessions[0];
            Assert.That(s.index, Is.EqualTo(3), "the record carries what the game said is running");
            Assert.That(s.identityVerified, Is.False, "nothing confirmed the default index");
        }

        // The same adopted session, when session 1 was named explicitly, is the wrong level.
        [UnityTest]
        public IEnumerator AnAdoptedSession_OtherThanTheOneNamed_IsAMismatch()
        {
            Bootstrap<AutoStartingGameModule>();
            yield return RunSession(1, out var exitCode);

            Assert.That(exitCode(), Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(_runner.Current.exitReason, Is.EqualTo("identity-mismatch"));
        }

        static int Const(string name) =>
            (int)typeof(PlayerPlaythroughRunner).GetField(name, BindingFlags.NonPublic | BindingFlags.Static).GetRawConstantValue();

        // M10-110: each session may take its own budget plus the end-of-session frame, which
        // is captured after the budget is reset; with the boot and final frames the global
        // ceiling must hold all of them, or the last session's end frame is dropped.
        [Test]
        public void TheGlobalFrameCeiling_HoldsEverySessionsBudget_ItsEndFrame_AndTheBootAndFinalFrames()
        {
            var perSession = Const("MaxFramesPerSession") + 1;
            var needed = 1 + Const("MaxSessionsPerRun") * perSession + 1;
            Assert.That(Const("MaxFrames"), Is.GreaterThanOrEqualTo(needed));
        }
    }
}
