namespace Strada.Core.Play
{
    /// <summary>
    /// How a play-through decides WHICH session it actually played, from what the game's
    /// optional <see cref="IActiveSession"/> reports. Pure, so the rules the runner applies
    /// in a built player are tested without one (H-07).
    /// </summary>
    public static class PlaythroughIdentity
    {
        public const string SourceActiveSession = "active-session";
        public const string SourceStartAcceptance = "start-acceptance";
        public const string SourceUnverified = "unverified";

        /// <summary>
        /// Whether the wait for the game's answer is over. A load may take more than one
        /// frame, so "no session running" (0) means keep waiting; the requested index means
        /// confirmed; any other index is an answer too — a DIFFERENT session is running.
        /// </summary>
        public static bool Settled(int requested, int running) => running != 0;

        public readonly struct Judgement
        {
            /// <summary>The game confirmed this session, or could not deny it.</summary>
            public readonly bool Verified;
            /// <summary>Where the identity came from: active-session, start-acceptance or unverified.</summary>
            public readonly string Source;
            /// <summary>The index the game reported, or -1 when it registers no identity service.</summary>
            public readonly int ObservedIndex;
            /// <summary>The index the record should carry: what the game says is running, else what was requested.</summary>
            public readonly int EffectiveIndex;
            /// <summary>An error line for the record, or null.</summary>
            public readonly string Error;

            public Judgement(bool verified, string source, int observedIndex, int effectiveIndex, string error)
            {
                Verified = verified;
                Source = source;
                ObservedIndex = observedIndex;
                EffectiveIndex = effectiveIndex;
                Error = error;
            }
        }

        /// <summary>
        /// Judges a session. <paramref name="adopted"/> is true for a session the game had
        /// already started on its own (the runner did not ask for it); such a session
        /// without an identity service certifies nothing, whereas one the driver accepted
        /// keeps its acceptance when nothing can contradict it. A present service reporting
        /// zero is "no session running", never "cannot tell".
        /// </summary>
        public static Judgement Judge(bool adopted, bool servicePresent, int requested, int running, bool timedOut, int allowanceSeconds)
        {
            int observed = servicePresent ? running : -1;
            bool verified;
            string source;
            if (!servicePresent)
            {
                verified = !adopted;
                source = adopted ? SourceUnverified : SourceStartAcceptance;
            }
            else
            {
                verified = running == requested;
                source = verified ? SourceActiveSession : SourceUnverified;
            }
            int effective = running > 0 ? running : requested;
            string error = servicePresent && timedOut
                ? "[ActiveSession] session " + requested + " never became active within its " + allowanceSeconds.ToString("0.#") + " s allowance"
                : null;
            return new Judgement(verified, source, observed, effective, error);
        }
    }
}
