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
        }
    }
}
