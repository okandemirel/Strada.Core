using NUnit.Framework;
using Strada.Core.Play;

namespace Strada.Core.DotnetTests.Play
{
    /// <summary>
    /// H-07: which session a play-through certifies, from what the game's IActiveSession
    /// says. The same rules the built-player runner applies.
    /// </summary>
    [TestFixture]
    public class PlaythroughIdentityTests
    {
        [Test]
        public void TheWaitEnds_OnTheRequestedSession_OrOnADifferentOne_NotOnZero()
        {
            Assert.That(PlaythroughIdentity.Settled(2, 0), Is.False, "no session yet: a load may take more than one frame");
            Assert.That(PlaythroughIdentity.Settled(2, 2), Is.True);
            Assert.That(PlaythroughIdentity.Settled(2, 1), Is.True, "a different session running is an answer");
        }

        [Test]
        public void TheGameConfirmsTheRequest()
        {
            var j = PlaythroughIdentity.Judge(adopted: false, servicePresent: true, requested: 3, running: 3, timedOut: false, allowanceSeconds: 45);
            Assert.That(j.Verified, Is.True);
            Assert.That(j.Source, Is.EqualTo(PlaythroughIdentity.SourceActiveSession));
            Assert.That(j.ObservedIndex, Is.EqualTo(3));
            Assert.That(j.EffectiveIndex, Is.EqualTo(3));
            Assert.That(j.Error, Is.Null);
        }

        [Test]
        public void TheGameRunsADifferentSession_TheRecordCarriesThatOne_Unverified()
        {
            var j = PlaythroughIdentity.Judge(adopted: false, servicePresent: true, requested: 7, running: 1, timedOut: false, allowanceSeconds: 45);
            Assert.That(j.Verified, Is.False, "a driver that clamps StartSession(7) to level 1 must not certify level 7");
            Assert.That(j.Source, Is.EqualTo(PlaythroughIdentity.SourceUnverified));
            Assert.That(j.EffectiveIndex, Is.EqualTo(1));
        }

        [Test]
        public void TheGameReportsNoSessionUntilTheAllowanceRunsOut()
        {
            var j = PlaythroughIdentity.Judge(adopted: false, servicePresent: true, requested: 2, running: 0, timedOut: true, allowanceSeconds: 45);
            Assert.That(j.Verified, Is.False, "a present service reporting zero is 'no session running', not 'cannot tell'");
            Assert.That(j.ObservedIndex, Is.EqualTo(0));
            Assert.That(j.EffectiveIndex, Is.EqualTo(2));
            Assert.That(j.Error, Does.Contain("session 2 never became active").And.Contain("45 s"));
        }

        [Test]
        public void NoIdentityService_TheDriversAcceptanceStands_ForARequestedSession()
        {
            var j = PlaythroughIdentity.Judge(adopted: false, servicePresent: false, requested: 2, running: 0, timedOut: false, allowanceSeconds: 45);
            Assert.That(j.Verified, Is.True);
            Assert.That(j.Source, Is.EqualTo(PlaythroughIdentity.SourceStartAcceptance));
            Assert.That(j.ObservedIndex, Is.EqualTo(-1), "absence is its own value");
            Assert.That(j.EffectiveIndex, Is.EqualTo(2));
        }

        [Test]
        public void NoIdentityService_AnAdoptedSessionCertifiesNothing()
        {
            var j = PlaythroughIdentity.Judge(adopted: true, servicePresent: false, requested: 1, running: 0, timedOut: false, allowanceSeconds: 45);
            Assert.That(j.Verified, Is.False, "the game started something on its own and nothing can say what");
            Assert.That(j.Source, Is.EqualTo(PlaythroughIdentity.SourceUnverified));
            Assert.That(j.ObservedIndex, Is.EqualTo(-1));
        }

        [Test]
        public void AnAdoptedSession_IsIdentifiedByTheGame()
        {
            var confirmed = PlaythroughIdentity.Judge(adopted: true, servicePresent: true, requested: 1, running: 1, timedOut: false, allowanceSeconds: 45);
            Assert.That(confirmed.Verified, Is.True);
            Assert.That(confirmed.Source, Is.EqualTo(PlaythroughIdentity.SourceActiveSession));

            var other = PlaythroughIdentity.Judge(adopted: true, servicePresent: true, requested: 1, running: 4, timedOut: false, allowanceSeconds: 45);
            Assert.That(other.Verified, Is.False);
            Assert.That(other.EffectiveIndex, Is.EqualTo(4), "the record names what the game says it auto-started");
        }
    }
}
