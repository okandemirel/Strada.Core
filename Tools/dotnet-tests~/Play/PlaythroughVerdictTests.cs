using NUnit.Framework;
using Strada.Core.Play;

namespace Strada.Core.DotnetTests.Play
{
    /// <summary>
    /// The exit code of a player play-through, decided from what the sessions came to.
    /// Regression for PLAY-01 / H-04: with the default arguments (no outcome required) a
    /// session the driver refused to start exited 0.
    /// </summary>
    [TestFixture]
    public class PlaythroughVerdictTests
    {
        static SessionResult Started(int index, bool ended) => new SessionResult(index, true, ended);
        static SessionResult Refused(int index) => new SessionResult(index, false, false);

        static int Decide(bool outcomeRequired, out string reason, params SessionResult[] sessions)
            => PlaythroughVerdict.Decide(sessions, outcomeRequired, out reason);

        [Test]
        public void RefusedStart_WithDefaultArguments_IsNotSuccess()
        {
            // The exact shape of the bug: driver present, no auto-started session,
            // StartSession(1) returned false, -stradaPlaythroughOutcomeRequired not given.
            var code = Decide(outcomeRequired: false, out var reason, Refused(1));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.StartRejected));
            Assert.That(reason, Is.EqualTo("start-rejected"));
        }

        [Test]
        public void RefusedStart_WithOutcomeRequired_IsStartRejected_NotNoOutcome()
        {
            var code = Decide(outcomeRequired: true, out var reason, Refused(1));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.StartRejected));
            Assert.That(reason, Is.EqualTo("start-rejected"));
        }

        [Test]
        public void StartException_RecordedAsNotAccepted_IsStartRejected()
        {
            // The runner turns a StartSession exception into startAccepted=false; the
            // verdict must treat that identically to a plain refusal.
            var code = Decide(outcomeRequired: false, out _, Started(1, true), Refused(2));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.StartRejected));
        }

        [Test]
        public void PartialMultiSession_OneRefused_IsStartRejected_EvenWhenOthersEnded()
        {
            var code = Decide(outcomeRequired: false, out _, Started(1, true), Started(2, true), Refused(3));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.StartRejected));
        }

        [Test]
        public void NoSessions_IsNoOutcome()
        {
            var code = Decide(outcomeRequired: false, out var reason);

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(reason, Is.EqualTo("no-session"));
        }

        [Test]
        public void EndlessSession_OutcomeNotRequired_IsSuccess()
        {
            // A sandbox that stays interactive is behaving as designed.
            var code = Decide(outcomeRequired: false, out var reason, Started(1, false));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.Success));
            Assert.That(reason, Is.EqualTo("ok"));
        }

        [Test]
        public void EndlessSession_OutcomeRequired_IsNoOutcome()
        {
            var code = Decide(outcomeRequired: true, out var reason, Started(1, false));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(reason, Is.EqualTo("no-outcome"));
        }

        [Test]
        public void PartialMultiSession_OneUnfinished_OutcomeRequired_IsNoOutcome()
        {
            var code = Decide(outcomeRequired: true, out _, Started(1, true), Started(2, false), Started(3, true));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.NoOutcome));
        }

        [Test]
        public void AllStartedAndEnded_IsSuccess_RegardlessOfRequirement()
        {
            Assert.That(Decide(outcomeRequired: true, out _, Started(1, true), Started(2, true)), Is.EqualTo(PlaythroughVerdict.Success));
            Assert.That(Decide(outcomeRequired: false, out _, Started(1, true), Started(2, true)), Is.EqualTo(PlaythroughVerdict.Success));
        }

        [Test]
        public void ExitCodes_AreTheDocumentedValues()
        {
            // The MCP coordinator and the design-document judge read these numbers.
            Assert.That(PlaythroughVerdict.Success, Is.EqualTo(0));
            Assert.That(PlaythroughVerdict.NoOutcome, Is.EqualTo(30));
            Assert.That(PlaythroughVerdict.StartRejected, Is.EqualTo(31));
            Assert.That(PlaythroughVerdict.SessionLimit, Is.EqualTo(32));
            Assert.That(PlaythroughVerdict.RecordNotWritten, Is.EqualTo(33));
        }

        // M10-19: the game played a different session than the one asked for (or never
        // reported one). The record said so, and the run still exited 0.
        [Test]
        public void IdentityMismatch_IsNotSuccess_EvenWhenTheSessionEnded()
        {
            var code = Decide(outcomeRequired: false, out var reason,
                new SessionResult(2, startAccepted: true, reachedOutcome: true, identityMismatch: true, playErrors: 0));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(reason, Is.EqualTo("identity-mismatch"));
        }

        // M10-19: Act threw while the session played; Playthrough.md promises 30 for an
        // exception in play, and the run exited 0 because an outcome was still reached.
        [Test]
        public void ExceptionInPlay_IsNotSuccess_EvenWhenTheSessionEnded()
        {
            var code = Decide(outcomeRequired: false, out var reason,
                new SessionResult(1, startAccepted: true, reachedOutcome: true, identityMismatch: false, playErrors: 3));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.NoOutcome));
            Assert.That(reason, Is.EqualTo("play-exception"));
        }

        [Test]
        public void StartRejected_StillWinsOverLaterFailures()
        {
            var code = Decide(outcomeRequired: false, out var reason,
                new SessionResult(1, true, true, identityMismatch: true, playErrors: 1), Refused(2));

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.StartRejected));
            Assert.That(reason, Is.EqualTo("start-rejected"));
        }

        // M04-09 / M10-18: sessions past the per-run limit were dropped silently and the run
        // exited 0 for the ones it did play.
        [Test]
        public void SessionsBeyondTheLimit_AreNotSuccess()
        {
            var played = new SessionResult[PlaythroughVerdict.MaxSessionsPerRun];
            for (var i = 0; i < played.Length; i++) played[i] = Started(i + 1, true);

            var code = PlaythroughVerdict.Decide(played, outcomeRequired: true, sessionsBeyondLimit: 18, out var reason);

            Assert.That(code, Is.EqualTo(PlaythroughVerdict.SessionLimit));
            Assert.That(reason, Is.EqualTo("session-limit"));
        }

        [Test]
        public void ThreeArgumentResult_HasNoMismatchAndNoPlayErrors()
        {
            var r = new SessionResult(4, true, true);
            Assert.That(r.IdentityMismatch, Is.False);
            Assert.That(r.PlayErrors, Is.EqualTo(0));
            Assert.That(Decide(outcomeRequired: true, out _, r), Is.EqualTo(PlaythroughVerdict.Success));
        }

        // M04-08: a record that could not be written left the run's only output missing and
        // the exit code at 0.
        [Test]
        public void UnwrittenRecord_TurnsSuccessIntoRecordNotWritten_AndKeepsAFailure()
        {
            Assert.That(PlaythroughVerdict.AfterRecordWrite(PlaythroughVerdict.Success, recordWritten: false), Is.EqualTo(PlaythroughVerdict.RecordNotWritten));
            Assert.That(PlaythroughVerdict.AfterRecordWrite(PlaythroughVerdict.StartRejected, recordWritten: false), Is.EqualTo(PlaythroughVerdict.StartRejected));
            Assert.That(PlaythroughVerdict.AfterRecordWrite(PlaythroughVerdict.Success, recordWritten: true), Is.EqualTo(PlaythroughVerdict.Success));
        }
    }
}
