using System;

namespace Strada.Core.Play
{
    /// <summary>
    /// What one requested session came to, reduced to the facts the verdict needs.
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

        /// <summary>
        /// True when the game's IActiveSession reported a different session than the one asked
        /// for, or none within the allowance. False when the game registers no identity service.
        /// </summary>
        public readonly bool IdentityMismatch;
        /// <summary>Exceptions the driver threw while the session was played (Act).</summary>
        public readonly int PlayErrors;

        public SessionResult(int index, bool startAccepted, bool reachedOutcome)
            : this(index, startAccepted, reachedOutcome, false, 0) { }

        public SessionResult(int index, bool startAccepted, bool reachedOutcome, bool identityMismatch, int playErrors)
        {
            Index = index;
            StartAccepted = startAccepted;
            ReachedOutcome = reachedOutcome;
            IdentityMismatch = identityMismatch;
            PlayErrors = playErrors;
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
    ///   Was there any session at all?           No  -> <see cref="NoOutcome"/> (30)
    ///   Did every requested session START?      No  -> <see cref="StartRejected"/> (31)
    ///   Was every session the one asked for?    No  -> <see cref="NoOutcome"/> (30, "identity-mismatch")
    ///   Did play run without driver exceptions? No  -> <see cref="NoOutcome"/> (30, "play-exception")
    ///   Did every session reach an OUTCOME?     No, and the document requires one
    ///                                                -> <see cref="NoOutcome"/> (30)
    ///   Were sessions left past the run limit?  Yes -> <see cref="SessionLimit"/> (32)
    ///   Otherwise                                    -> <see cref="Success"/> (0)
    ///
    /// A record the runner could not write turns a success into <see cref="RecordNotWritten"/>
    /// (33, see <see cref="AfterRecordWrite"/>).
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
        /// <summary>More sessions were requested than one run plays (<see cref="MaxSessionsPerRun"/>); the rest did not run.</summary>
        public const int SessionLimit = 32;
        /// <summary>Every check passed, but the record file could not be written.</summary>
        public const int RecordNotWritten = 33;
        /// <summary>The most sessions one run plays; request the rest with a range in another run.</summary>
        public const int MaxSessionsPerRun = 12;

        /// <summary>
        /// Decides the exit code and a short machine-readable reason:
        /// "ok", "no-session", "start-rejected", "identity-mismatch", "play-exception",
        /// "no-outcome" or "session-limit".
        /// </summary>
        public static int Decide(ReadOnlySpan<SessionResult> sessions, bool outcomeRequired, out string reason)
            => Decide(sessions, outcomeRequired, 0, out reason);

        /// <summary>
        /// <see cref="Decide(ReadOnlySpan{SessionResult}, bool, out string)"/> for a run that
        /// could not play <paramref name="sessionsBeyondLimit"/> of the sessions it was asked for.
        /// </summary>
        public static int Decide(ReadOnlySpan<SessionResult> sessions, bool outcomeRequired, int sessionsBeyondLimit, out string reason)
        {
            if (sessions.Length == 0)
            {
                reason = "no-session";
                return NoOutcome;
            }

            var allStarted = true;
            var allEnded = true;
            var identityMismatch = false;
            var playErrors = false;
            for (var i = 0; i < sessions.Length; i++)
            {
                if (!sessions[i].StartAccepted)
                    allStarted = false;
                if (!sessions[i].ReachedOutcome)
                    allEnded = false;
                if (sessions[i].IdentityMismatch)
                    identityMismatch = true;
                if (sessions[i].PlayErrors > 0)
                    playErrors = true;
            }

            if (!allStarted)
            {
                reason = "start-rejected";
                return StartRejected;
            }
            // A session that played the wrong level, or threw while it played, is not the
            // play-through that was asked for, whatever its outcome (M10-19).
            if (identityMismatch)
            {
                reason = "identity-mismatch";
                return NoOutcome;
            }
            if (playErrors)
            {
                reason = "play-exception";
                return NoOutcome;
            }
            if (!allEnded && outcomeRequired)
            {
                reason = "no-outcome";
                return NoOutcome;
            }
            // Sessions that never ran were not tested; the ones that did cannot speak for them
            // (M04-09).
            if (sessionsBeyondLimit > 0)
            {
                reason = "session-limit";
                return SessionLimit;
            }
            reason = "ok";
            return Success;
        }

        /// <summary>
        /// The exit code once the record has been written, or failed to be: the record is the
        /// run's only output, so losing it turns a success into <see cref="RecordNotWritten"/>.
        /// A failing code stays what it was.
        /// </summary>
        public static int AfterRecordWrite(int exitCode, bool recordWritten)
            => recordWritten || exitCode != Success ? exitCode : RecordNotWritten;
    }
}
