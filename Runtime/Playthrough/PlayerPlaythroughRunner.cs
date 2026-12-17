using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Strada.Core.Bootstrap;
using UnityEngine;

namespace Strada.Core.Play
{
    /// <summary>
    /// Plays the game inside the BUILT PLAYER and writes what happened.
    ///
    /// The editor play-through (Strada.MCP unity_playthrough) proves a project
    /// can be played; its frame timing is the editor's under -batchmode, which
    /// renders only at capture points and says nothing about the frame rate a
    /// person will see. This runner is the same drive — boot, resolve
    /// <see cref="IPlaythroughDriver"/>, start a session, act until it ends —
    /// inside the artifact unity_build_player produced, with real rendering
    /// and vsync, so a design document's "60 fps" can be measured where it
    /// applies. Nothing here knows a game's own names.
    ///
    /// Armed only by the command line, so a shipped player is unaffected:
    ///   Game.app/Contents/MacOS/Game -stradaPlaythrough /tmp/out/playthrough.json
    ///       [-stradaPlaythroughSession 1] [-stradaPlaythroughSessions all|1-3]
    ///       [-stradaPlaythroughMaxActions 60] [-stradaPlaythroughDeadline 45]
    ///       [-stradaPlaythroughBootDeadline 30] [-stradaCaptureDir /tmp/out]
    /// Writes the record (same field names as the editor test, plus medium
    /// "player"), captures a screenshot every 15 frames when a capture dir is
    /// given, and quits with the code <see cref="PlaythroughVerdict"/> decides:
    /// 0 when every requested session started and (if required) reached an
    /// outcome, 31 when a session was refused, 30 otherwise.
    /// </summary>
    public sealed class PlayerPlaythroughRunner : MonoBehaviour
    {
        [Serializable]
        public class Record
        {
            public string medium = "player";
            public string scene;
            public int session;
            public string driverType = "Strada.Core.Play.IPlaythroughDriver";
            public string missing;
            public string phaseAfterBoot;
            public bool autoStarted;
            public bool startAccepted;
            public List<string> phasesSeen = new List<string>();
            public int actions;
            public string outcome;
            public bool reachedOutcome;
            public int framesCaptured;
            public float elapsedSeconds;
            public float bootSeconds = -1f;
            public float playSeconds;
            public int playFrames;
            public float worstFrameMs;
            public int sessionCount = -1;
            /// <summary>How many sessions -stradaPlaythroughSessions asked for.</summary>
            public int requestedSessions;
            /// <summary>Requested sessions this run did not play because of the per-run limit (exit 32).</summary>
            public int sessionsBeyondLimit;
            /// <summary>Why the process exited as it did: "ok", "no-session", "start-rejected", "identity-mismatch", "play-exception", "no-outcome", "session-limit", or "no-driver"/"no-bootstrap"/"aborted" when play never finished.</summary>
            public string exitReason = "";
            public int exitCode = -1;
            public List<SessionRecord> sessions = new List<SessionRecord>();
            public List<string> errors = new List<string>();
            public RuntimeDump runtime;
            public int targetFrameRate;
            public int vSyncCount;
            public int screenWidth;
            public int screenHeight;
        }


        [Serializable]
        public class RuntimeDump
        {
            public int renderers;
            public int worldRenderers;
            public int spriteRenderers;
            public int meshRenderers;
            public int canvases;
            public int particleSystems;
            public int audioSources;
            public int audioPlaying;
            public List<string> sprites = new List<string>();
            public List<string> meshes = new List<string>();
            public int primitiveMeshes;
        }

        /// <summary>What is actually on screen at the end of play: the file scan cannot see what code instantiates.</summary>
        /// <summary>
        /// A stable, cheap description of what is loaded RIGHT NOW: the active
        /// scene's path, the sorted names of its root objects, and the number
        /// of renderers. Independent of anything the game claims about itself
        /// (Codex 2026-09-13 AG#1).
        /// </summary>
        static string ContentFingerprint()
        {
            try
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                var names = new List<string>();
                foreach (var root in scene.GetRootGameObjects())
                {
                    names.Add(root.name);
                    if (names.Count >= 60)
                        break;
                }
                names.Sort(StringComparer.Ordinal);
                var renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).Length;
                var text = scene.path + "|" + string.Join(",", names) + "|r" + renderers.ToString();
                unchecked
                {
                    // FNV-1a: short, stable, and no dependency on a hash library.
                    var hash = 2166136261u;
                    for (var i = 0; i < text.Length; i++)
                    { hash ^= text[i]; hash *= 16777619u; }
                    return hash.ToString("x8") + "-" + names.Count.ToString() + "-" + renderers.ToString();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        static RuntimeDump DumpRuntime()
        {
            var d = new RuntimeDump();
            try
            {
                var seenSprites = new HashSet<string>();
                var seenMeshes = new HashSet<string>();
                foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    d.renderers++;
                    var sr = r as SpriteRenderer;
                    if (sr != null)
                    {
                        d.spriteRenderers++;
                        d.worldRenderers++;
                        var name = sr.sprite != null ? sr.sprite.name : null;
                        if (!string.IsNullOrEmpty(name) && seenSprites.Add(name) && d.sprites.Count < 40)
                            d.sprites.Add(name);
                        continue;
                    }
                    if (r is MeshRenderer || r is SkinnedMeshRenderer)
                    {
                        d.meshRenderers++;
                        d.worldRenderers++;
                        Mesh mesh = null;
                        var smr = r as SkinnedMeshRenderer;
                        if (smr != null)
                            mesh = smr.sharedMesh;
                        else
                        { var mf = r.GetComponent<MeshFilter>(); if (mf != null) mesh = mf.sharedMesh; }
                        var mname = mesh != null ? mesh.name : null;
                        if (!string.IsNullOrEmpty(mname))
                        {
                            if (mname == "Cube" || mname == "Sphere" || mname == "Capsule" || mname == "Cylinder" || mname == "Plane" || mname == "Quad")
                                d.primitiveMeshes++;
                            if (seenMeshes.Add(mname) && d.meshes.Count < 40)
                                d.meshes.Add(mname);
                        }
                        continue;
                    }
                    if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer)
                        d.worldRenderers++;
                }
                d.canvases = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Length;
                d.particleSystems = UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None).Length;
                foreach (var a in UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                {
                    d.audioSources++;
                    if (a.isPlaying)
                        d.audioPlaying++;
                }
            }
            catch (Exception) { /* a dump that fails leaves zeros; the frames still speak */ }
            return d;
        }

        [Serializable]
        public class SessionRecord
        {
            public int index;
            public bool startAccepted;
            public List<string> phasesSeen = new List<string>();
            public int actions;
            public string outcome;
            public bool reachedOutcome;
            public float seconds;
            public string lastPhase = "";
            /// <summary>Exceptions the driver's Act threw during this session; any fails the run (exit 30).</summary>
            public int playErrors;
            /// <summary>The index this run ASKED for (the first session is 1).</summary>
            public int requestedIndex;
            /// <summary>
            /// True when the framework started this session itself, or when the
            /// game's IActiveSession confirmed the adopted session IS this one.
            /// False for a session adopted from auto-start that nothing could
            /// identify — its outcome certifies no particular content (Codex
            /// 2026-09-12 X).
            /// </summary>
            public bool identityVerified;
            /// <summary>
            /// WHERE the identity came from: "active-session" (the game's own
            /// IActiveSession named this session), "start-acceptance" (the
            /// driver accepted the request and the game registers no identity
            /// service, so nothing contradicted it) or "unverified". A
            /// verified flag alone hid the difference between a game that
            /// confirmed the content and one that merely did not deny it
            /// (Codex 2026-09-12 AC J1).
            /// </summary>
            public string identitySource = "unverified";
            /// <summary>The index the game reported as active, when it can report one; 0 otherwise.</summary>
            /// <summary>
            /// The index the game REPORTED as active, or -1 when nothing
            /// observed it — a game that registers no IActiveSession.
            ///
            /// A plain int defaults to zero, and zero is the contract's "no
            /// session is running": a correct game without the identity
            /// service reported "identity accepted" and "no session running"
            /// in one record, which every receiver read as a contradiction
            /// (Codex 2026-09-13 AI#7). Absence is now its own value.
            /// </summary>
            public int observedIndex = -1;
            /// <summary>
            /// What the RUNNER saw of the content, independently of what the
            /// game said it started: the active scene, the names of the root
            /// objects and how much they draw.
            ///
            /// A catalogue reporting three levels, a StartSession that always
            /// loads the first, and an ActiveSession echoing the request gave
            /// three "verified" sessions of one level (Codex 2026-09-13
            /// AG#1). Distinct content must LOOK distinct: two sessions with
            /// the same fingerprint are one level played twice.
            /// </summary>
            public string contentFingerprint;
        }

        // THE GLOBAL CEILING MUST FIT EVERY SESSION'S OWN BUDGET. Forty
        // frames shared across twelve sessions meant the fourth session got
        // none — and the judge, which now requires a frame of every session
        // that played, refused the whole run (Codex 2026-09-13 AH#3). Sized
        // from the per-session budget so the reservation is real; a
        // screenshot is a small PNG.
        // Plus one per session: the end-of-session frame is taken after the session's budget
        // is reset, so a session can use MaxFramesPerSession + 1 (M10-110).
        const int MaxFrames = MaxSessionsPerRun * (MaxFramesPerSession + 1) + 8;
        const int FramesBetweenCaptures = 15;
        const int MaxSessionsPerRun = PlaythroughVerdict.MaxSessionsPerRun;
        /// <summary>
        /// Frames reserved for EACH session.
        ///
        /// One shared budget of forty spent itself on the first session at
        /// sixty frames a second, so later levels rendered nothing anybody
        /// could see and the run still passed on the earlier images (Codex
        /// 2026-09-13 AG#6). A capture also names the session it belongs to,
        /// so a judge can tell which content was actually seen.
        /// </summary>
        const int MaxFramesPerSession = 12;

        /// <summary>The session a capture belongs to, and how many it has had.</summary>
        int _capturingSession;
        int _sessionFrames;

        /// <summary>Where the arguments come from; a test substitutes its own.</summary>
        internal static Func<string[]> CommandLine = Environment.GetCommandLineArgs;

        /// <summary>How the player is quit; a test substitutes its own so play mode survives.</summary>
        internal static Action<int> Quit = Application.Quit;

        /// <summary>The record being written, for a test that drives the runner in play mode.</summary>
        internal Record Current => _record;

        static string Arg(string name)
        {
            var args = CommandLine();
            for (var i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return null;
        }

        static int ArgInt(string name, int fallback)
        {
            int v;
            return int.TryParse(Arg(name), out v) ? v : fallback;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Arm()
        {
            if (Application.isEditor)
                return;
            var jsonPath = Arg("-stradaPlaythrough");
            if (string.IsNullOrEmpty(jsonPath))
                return;
            Launch(jsonPath);
        }

        /// <summary>Creates the runner object; it starts on its first frame and quits the player when done.</summary>
        internal static PlayerPlaythroughRunner Launch(string jsonPath)
        {
            var go = new GameObject("Strada.PlayerPlaythroughRunner");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            var runner = go.AddComponent<PlayerPlaythroughRunner>();
            runner._jsonPath = jsonPath;
            return runner;
        }

        string _jsonPath;
        readonly Record _record = new Record();

        void Start()
        {
            StartCoroutine(Run());
        }

        static string Phase(IPlaythroughDriver driver)
        {
            try
            { return driver.Phase ?? ""; }
            catch { return ""; }
        }

        void Mirror(SessionRecord s)
        {
            _record.session = s.index;
            _record.startAccepted = s.startAccepted;
            _record.actions = s.actions;
            _record.outcome = s.outcome;
            _record.reachedOutcome = s.reachedOutcome;
            _record.phasesSeen = s.phasesSeen;
        }

        // GameBootstrapper.Services is published as soon as the container is built, while the
        // modules are still initializing, so it no longer means "booted". A failed bootstrap
        // clears it again, so this stays false for one.
        static bool BootstrapFinished()
        {
            if (GameBootstrapper.Services == null)
                return false;
            var bootstrapper = UnityEngine.Object.FindFirstObjectByType<GameBootstrapper>();
            return bootstrapper != null && bootstrapper.IsInitialized;
        }

        IEnumerator Run()
        {
            var started = Time.realtimeSinceStartup;
            var captureDir = Arg("-stradaCaptureDir");
            // An empty value means no captures; CreateDirectory("") threw and aborted the run (M04-08).
            if (string.IsNullOrEmpty(captureDir))
                captureDir = null;
            var maxActions = ArgInt("-stradaPlaythroughMaxActions", 60);
            // DOES THE DOCUMENT REQUIRE A SESSION TO END? An endless or
            // sandbox session that stays interactive is behaving as designed,
            // and this runner exited 30 for it — which the caller reads as a
            // player that died (Codex 2026-09-13 AH#1).
            var outcomeRequired = ArgInt("-stradaPlaythroughOutcomeRequired", 0) == 1;
            var deadlineSeconds = ArgInt("-stradaPlaythroughDeadline", 45);
            var bootSeconds = ArgInt("-stradaPlaythroughBootDeadline", 30);
            _record.session = ArgInt("-stradaPlaythroughSession", 1);
            _record.scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            _record.targetFrameRate = Application.targetFrameRate;
            _record.vSyncCount = QualitySettings.vSyncCount;
            _record.screenWidth = Screen.width;
            _record.screenHeight = Screen.height;
            Application.LogCallback watch = (condition, stackTrace, type) =>
            {
                if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && _record.errors.Count < 20)
                    _record.errors.Add("[" + type + "] " + condition);
            };
            Application.logMessageReceived += watch;
            var exitCode = 30;
            try
            {
                var bootDeadline = started + bootSeconds;
                while (Time.realtimeSinceStartup < bootDeadline && !BootstrapFinished())
                    yield return null;
                if (!BootstrapFinished())
                {
                    _record.missing = "GameBootstrapper.Services stayed null for " + bootSeconds + " s — the entry scene holds no GameBootstrapper, or its config is unassigned, or a module threw while starting";
                    _record.exitReason = "no-bootstrap";
                    yield break;
                }
                // FROM THE PROCESS'S OWN START, not from the moment this
                // runner armed. `Arm()` runs AfterSceneLoad, so a scene that
                // spends ten seconds in Awake reported a boot of nearly zero —
                // and the coordinator now prefers the player's boot figure over
                // the editor's, so that understatement answered the document's
                // cold-boot budget (Codex 2026-09-12 AB J4.2).
                // `Time.realtimeSinceStartup` is measured from application
                // launch, which is what a cold-boot requirement means; the
                // runner's own arming time stays the play-loop's origin.
                _record.bootSeconds = Time.realtimeSinceStartup;

                IPlaythroughDriver driver = null;
                var serviceDeadline = Time.realtimeSinceStartup + 10f;
                while (Time.realtimeSinceStartup < serviceDeadline && driver == null)
                {
                    try
                    { GameBootstrapper.Services.TryGet(out driver); }
                    catch { driver = null; }
                    if (driver == null)
                        yield return null;
                }
                if (driver == null)
                {
                    _record.missing = "the game registers no " + _record.driverType + " — it cannot be played by the framework";
                    _record.exitReason = "no-driver";
                    yield break;
                }
                var idleDeadline = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < idleDeadline)
                    yield return null;
                _record.phaseAfterBoot = Phase(driver);
                try
                { _record.autoStarted = driver.IsSessionActive; }
                catch { _record.autoStarted = false; }
                ISessionCatalog catalog = null;
                try
                { GameBootstrapper.Services.TryGet(out catalog); }
                catch { catalog = null; }
                if (catalog != null)
                {
                    try
                    { _record.sessionCount = catalog.SessionCount; }
                    catch (Exception e) { if (_record.errors.Count < 20) _record.errors.Add("[SessionCount] " + e.GetType().Name + ": " + e.Message); }
                }
                if (captureDir != null)
                    Directory.CreateDirectory(captureDir);
                Capture(captureDir);

                // Past the per-run limit the rest are counted, recorded and fail the run (exit 32);
                // they used to be dropped without a trace (M04-09).
                var indices = PlaythroughSessions.Parse(Arg("-stradaPlaythroughSessions"), _record.session, _record.sessionCount, MaxSessionsPerRun, out _record.requestedSessions);
                _record.sessionsBeyondLimit = _record.requestedSessions - indices.Count;
                var frame = 0;
                var wallPlaySeconds = 0f;
                for (var si = 0; si < indices.Count; si++)
                {
                    var s = new SessionRecord { index = indices[si], requestedIndex = indices[si] };
                    _record.sessions.Add(s);
                    // THIS session's own capture budget and name (AG#6).
                    _capturingSession = s.index;
                    _sessionFrames = 0;
                    if (si == 0 && _record.autoStarted)
                    {
                        // ADOPTING WHAT THE GAME ALREADY STARTED. Which session
                        // that is, only the game can say: without
                        // IActiveSession the record used to carry the index we
                        // asked for, so an auto-started level 1 certified
                        // level 7 (Codex 2026-09-12 X).
                        s.startAccepted = true;
                        IActiveSession active = null;
                        try
                        { GameBootstrapper.Services.TryGet(out active); }
                        catch { active = null; }
                        var observed = 0;
                        if (active != null)
                        {
                            try
                            { observed = active.ActiveSession; }
                            catch (Exception e) { if (_record.errors.Count < 20) _record.errors.Add("[ActiveSession] " + e.GetType().Name + ": " + e.Message); }
                        }
                        // A PRESENT SERVICE REPORTING ZERO means NO session is
                        // running — the contract says so — and reading that as
                        // "cannot tell" verified the session we hoped for (Codex
                        // 2026-09-12 AA#3). The rules live in PlaythroughIdentity.
                        s.contentFingerprint = ContentFingerprint();
                        var adoptedJudgement = PlaythroughIdentity.Judge(adopted: true, servicePresent: active != null, s.requestedIndex, observed, timedOut: false, deadlineSeconds);
                        s.observedIndex = adoptedJudgement.ObservedIndex;
                        s.identityVerified = adoptedJudgement.Verified;
                        s.identitySource = adoptedJudgement.Source;
                        s.index = adoptedJudgement.EffectiveIndex;
                    }
                    else
                    {
                        if (si > 0)
                            for (var settle = 0; settle < 5; settle++)
                                yield return null;
                        try
                        { s.startAccepted = driver.StartSession(s.index); }
                        catch (Exception e)
                        {
                            s.startAccepted = false;
                            if (_record.errors.Count < 20)
                                _record.errors.Add("[StartSession " + s.index + "] " + e.GetType().Name + ": " + e.Message);
                        }
                    }
                    if (si == 0)
                        Mirror(s);
                    yield return null;
                    if (!s.startAccepted)
                    { s.outcome = "None"; if (si == 0) Mirror(s); break; }
                    // THE SESSION'S OWN ALLOWANCE, from the moment it was
                    // accepted: waiting for identity and playing share ONE
                    // budget — the one the document stated. A separate
                    // five-second identity limit marked a legitimate session
                    // whose asynchronous load took six seconds permanently
                    // unverified, inside a deadline it was well within (Codex
                    // 2026-09-13 AI#4).
                    var sessionDeadline = Time.realtimeSinceStartup + deadlineSeconds;
                    // WHAT IS ACTUALLY RUNNING, asked after the session is
                    // under way — for a session the framework started too.
                    // Accepting our own request as proof let a driver that
                    // clamps StartSession(7) to level 1 certify level 7
                    // (Codex 2026-09-12 Z#6). A game that registers no
                    // IActiveSession cannot be checked, so its own acceptance
                    // stands; one that contradicts the request is believed.
                    if (!(si == 0 && _record.autoStarted))
                    {
                        IActiveSession activeNow = null;
                        var readyTimedOut = false;
                        try
                        { GameBootstrapper.Services.TryGet(out activeNow); }
                        catch { activeNow = null; }
                        var running = 0;
                        if (activeNow != null)
                        {
                            // A LOAD MAY TAKE MORE THAN ONE FRAME. Identity was
                            // sampled once, so a StartSession that accepts an
                            // asynchronous load reported "no session running"
                            // and the level was permanently unverified even
                            // though it then played and won (Codex 2026-09-13
                            // AG#4). The requested session is waited for
                            // within the session's own allowance; anything
                            // else is believed at once.
                            while (true)
                            {
                                try
                                { running = activeNow.ActiveSession; }
                                catch (Exception e) { if (_record.errors.Count < 20) _record.errors.Add("[ActiveSession] " + e.GetType().Name + ": " + e.Message); break; }
                                if (PlaythroughIdentity.Settled(s.requestedIndex, running))
                                    break;
                                if (Time.realtimeSinceStartup >= sessionDeadline)
                                { readyTimedOut = true; break; }
                                yield return null;
                            }
                            // WHY it is unverified: never became active, as
                            // opposed to a different session running. The two
                            // were one flag (AI#4).
                        }
                        // A PRESENT SERVICE REPORTING ZERO is no session running,
                        // not "cannot tell": accepting it verified a session the
                        // game had not started (Codex 2026-09-12 AA#3). Only a
                        // game with no identity service keeps its own acceptance.
                        // The rules live in PlaythroughIdentity, where they are
                        // tested without a player.
                        // WHAT THE RUNNER ITSELF SEES of the loaded content
                        // (AG#1): the game's own identity claim is checked
                        // against nothing else, and this is something else.
                        s.contentFingerprint = ContentFingerprint();
                        var judgement = PlaythroughIdentity.Judge(adopted: false, servicePresent: activeNow != null, s.requestedIndex, running, readyTimedOut, deadlineSeconds);
                        if (judgement.Error != null && _record.errors.Count < 20)
                            _record.errors.Add(judgement.Error);
                        s.observedIndex = judgement.ObservedIndex;
                        s.identityVerified = judgement.Verified;
                        s.identitySource = judgement.Source;
                        s.index = judgement.EffectiveIndex;
                    }

                    var playDeadline = sessionDeadline;
                    var playStarted = Time.realtimeSinceStartup;
                    var last = "";
                    var skipDelta = true;
                    while (Time.realtimeSinceStartup < playDeadline)
                    {
                        if (!skipDelta)
                        {
                            var ms = Time.unscaledDeltaTime * 1000f;
                            _record.playFrames++;
                            _record.playSeconds += Time.unscaledDeltaTime;
                            if (ms > _record.worstFrameMs)
                                _record.worstFrameMs = ms;
                        }
                        skipDelta = false;
                        var phase = Phase(driver);
                        if (phase != last)
                        { s.phasesSeen.Add(phase); last = phase; }
                        PlaythroughOutcome outcome;
                        try
                        { outcome = driver.Outcome; }
                        catch { outcome = PlaythroughOutcome.None; }
                        if (outcome != PlaythroughOutcome.None)
                        {
                            s.outcome = outcome.ToString();
                            s.reachedOutcome = true;
                            break;
                        }
                        if (s.actions < maxActions)
                        {
                            try
                            { if (driver.Act()) s.actions++; }
                            catch (Exception e)
                            {
                                s.playErrors++;
                                if (_record.errors.Count < 20)
                                    _record.errors.Add("[Act] " + e.GetType().Name + ": " + e.Message);
                            }
                        }
                        // THE CAPTURE HAPPENS BEFORE THE YIELD whose delta it
                        // distorts. Capturing after the yield stalled the frame
                        // that had ALREADY been measured and excluded the next
                        // one instead — the stall was counted and an innocent
                        // interval was thrown away (Codex 2026-09-12 AB J4.5).
                        // And the exclusion applies only when a capture was
                        // actually written: past the frame budget Capture() does
                        // nothing, and every fifteenth frame was discarded
                        // anyway (AA).
                        frame++;
                        skipDelta = frame % FramesBetweenCaptures == 0 && Capture(captureDir);
                        yield return null;
                    }
                    s.seconds = Time.realtimeSinceStartup - playStarted;
                    wallPlaySeconds += s.seconds;
                    s.lastPhase = last;
                    if (!s.reachedOutcome)
                        s.outcome = "None";
                    if (si == 0)
                        Mirror(s);
                    // AN END-OF-SESSION FRAME, always: a session whose budget
                    // was spent mid-play still shows how it ENDED (AG#6).
                    _sessionFrames = 0;
                    Capture(captureDir);
                    // A SESSION THAT DID NOT END stops the run only when an
                    // outcome was required: otherwise the next session is
                    // still owed its turn (AH#1).
                    if (!s.reachedOutcome && outcomeRequired)
                        break;
                }
                if (_record.playFrames == 0)
                    _record.playSeconds = wallPlaySeconds;
                _record.runtime = DumpRuntime();
                Capture(captureDir);
                // Screenshots are written asynchronously at the end of a frame.
                yield return null;
                yield return null;
                // THE VERDICT IS NOT "ENDED OR NOT REQUIRED TO". That expression
                // let a session the game REFUSED to start exit 0 whenever no
                // outcome was demanded — the default — and a CI layer reading
                // the code took an unplayable build for a played one. Starting
                // and ending are separate questions; PlaythroughVerdict asks
                // them in order.
                // A session the game started on its own was asked for only if the command line
                // named one; otherwise the default index is a guess, not a request.
                var sessionNamed = Arg("-stradaPlaythroughSession") != null || Arg("-stradaPlaythroughSessions") != null;
                var results = new SessionResult[_record.sessions.Count];
                for (var i = 0; i < results.Length; i++)
                {
                    var r = _record.sessions[i];
                    // The game answered (observedIndex is not -1) and did not confirm the session
                    // asked for: a different one ran, or none within the allowance (M10-19).
                    var adopted = i == 0 && _record.autoStarted;
                    var identityMismatch = r.startAccepted && r.observedIndex != -1 && !r.identityVerified
                        && (!adopted || sessionNamed);
                    results[i] = new SessionResult(r.index, r.startAccepted, r.reachedOutcome, identityMismatch, r.playErrors);
                }
                exitCode = PlaythroughVerdict.Decide(results, outcomeRequired, _record.sessionsBeyondLimit, out _record.exitReason);
            }
            finally
            {
                // The reason is written where the failure is seen; an empty one here means
                // the coroutine left the try block some other way — an exception in play.
                if (_record.exitReason.Length == 0)
                    _record.exitReason = "aborted";
                _record.exitCode = exitCode;
                _record.elapsedSeconds = Time.realtimeSinceStartup - started;
                Application.logMessageReceived -= watch;
                // The record is the run's only output: a bare file name goes to the working
                // directory, and a record that cannot be written turns success into 33 (M04-08).
                string writeError;
                var written = PlaythroughRecordFile.TryWrite(_jsonPath, JsonUtility.ToJson(_record, true), out writeError);
                if (!written)
                    Debug.LogWarning("player play-through record not written: " + writeError);
                exitCode = PlaythroughVerdict.AfterRecordWrite(exitCode, written);
                // QUIT ON EVERY EXIT. `yield break` above — no bootstrap
                // services, no registered driver — runs this block and then
                // ends the iterator, so the player never quit and the tool
                // waited out its whole timeout before killing it (Codex
                // 2026-09-12 X).
                Quit(exitCode);
            }
        }

        /// <summary>Takes a screenshot; false when nothing was captured (no directory, or the frame budget is spent).</summary>
        bool Capture(string dir)
        {
            if (dir == null || _record.framesCaptured >= MaxFrames)
                return false;
            // EACH SESSION KEEPS ITS OWN BUDGET (Codex 2026-09-13 AG#6).
            if (_capturingSession > 0 && _sessionFrames >= MaxFramesPerSession)
                return false;
            try
            {
                var name = _capturingSession > 0
                    ? "frame_s" + _capturingSession.ToString("D2") + "_" + _record.framesCaptured.ToString("D5") + ".png"
                    : "frame_" + _record.framesCaptured.ToString("D5") + ".png";
                ScreenCapture.CaptureScreenshot(Path.Combine(dir, name));
                _record.framesCaptured++;
                _sessionFrames++;
                return true;
            }
            catch (Exception e)
            {
                if (_record.errors.Count < 20)
                    _record.errors.Add("[Capture] " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }
    }
}
