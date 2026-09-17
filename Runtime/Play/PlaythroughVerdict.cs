using System;

namespace Strada.Core.Play
{
    /// <summary>
    /// What one requested session came to, reduced to the two facts the verdict needs.
    /// A plain struct so the verdict can be tested without Unity.
    /// </summary>
    public readonly struct SessionResult
    {
        /// <summary>The session index this run asked for.</summary>
        public readonly int Index;
        /// <summary>True when the driver accepted StartSession (or the session was adopted from auto-start).</summary>
        public readonly bool StartAccepted;
        /// <summary>True when the driver reported Won, Lost or Ended before the budget ran out.</summary>
        public readonly bool ReachedOutcome;

        public SessionResult(int index, bool startAccepted, bool reachedOutcome)
        {
            Index = index;
            StartAccepted = startAccepted;
            ReachedOutcome = reachedOutcome;
        }
    }

    /// <summary>
    /// The exit code of a player play-through, decided from what the sessions came to.
    ///
    /// Three questions, answered separately, because folding them into one boolean is
    /// how a session that never started came out as a success: the runner used to exit 0
    /// when "every session ended, or no outcome was required", and a rejected StartSession
    /// counted as "not required to end".
    ///
    ///   Did every requested session START?      No  -> <see cref="StartRejected"/> (31)
    ///   Was there any session at all?           No  -> <see cref="NoOutcome"/> (30)
    ///   Did every session reach an OUTCOME?     No, and the document requires one
    ///                                                -> <see cref="NoOutcome"/> (30)
    ///   Otherwise                                    -> <see cref="Success"/> (0)
    ///
    /// <c>outcomeRequired</c> relaxes only the last question. An endless or sandbox session
    /// that stays interactive is behaving as designed; a session the game refused to start
    /// is not, whatever the document says about outcomes.
    /// </summary>
    public static class PlaythroughVerdict
    {
        public const int Success = 0;
        /// <summary>Requested sessions did not all reach an outcome (or none ran) and one was required.</summary>
        public const int NoOutcome = 30;
        /// <summary>At least one requested session was refused by the driver or threw while starting.</summary>
        public const int StartRejected = 31;

        /// <summary>
        /// Decides the exit code and a short machine-readable reason:
        /// "ok", "no-session", "start-rejected" or "no-outcome".
        /// </summary>
        public static int Decide(ReadOnlySpan<SessionResult> sessions, bool outcomeRequired, out string reason)
        {
            if (sessions.Length == 0)
            {
                reason = "no-session";
                return NoOutcome;
            }

            var allStarted = true;
            var allEnded = true;
            for (var i = 0; i < sessions.Length; i++)
            {
                if (!sessions[i].StartAccepted)
                    allStarted = false;
                if (!sessions[i].ReachedOutcome)
                    allEnded = false;
            }

            if (!allStarted)
            {
                reason = "start-rejected";
                return StartRejected;
            }
            if (!allEnded && outcomeRequired)
            {
                reason = "no-outcome";
                return NoOutcome;
            }
            reason = "ok";
            return Success;
        }
    }
}
