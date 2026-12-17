using System;
using System.Collections.Generic;
using System.IO;

namespace Strada.Core.Play
{
    /// <summary>
    /// Which sessions a play-through run plays, from <c>-stradaPlaythroughSessions</c>. Pure,
    /// so the rules are tested without a player.
    /// </summary>
    public static class PlaythroughSessions
    {
        /// <summary>
        /// Parses <paramref name="spec"/> (<c>all</c>, <c>3</c>, <c>1-5</c>, <c>1,4,7-9</c>; empty
        /// means <paramref name="defaultIndex"/>) into the sessions to play, at most
        /// <paramref name="max"/> of them. <paramref name="requested"/> is how many sessions the
        /// spec asked for, so a caller can tell that some were left out: they used to be dropped
        /// with nothing recorded (M04-09). <c>all</c> without a catalog is the default session.
        /// </summary>
        public static List<int> Parse(string spec, int defaultIndex, int catalogCount, int max, out int requested)
        {
            var result = new List<int>();
            long asked = 0;
            if (string.IsNullOrEmpty(spec))
            {
                result.Add(defaultIndex);
                requested = 1;
                return result;
            }
            spec = spec.Trim().ToLowerInvariant();
            if (spec == "all")
            {
                if (catalogCount <= 0)
                {
                    result.Add(defaultIndex);
                    requested = 1;
                    return result;
                }
                for (var i = 1; i <= Math.Min(catalogCount, max); i++)
                    result.Add(i);
                requested = catalogCount;
                return result;
            }
            foreach (var part in spec.Split(','))
            {
                var range = part.Trim().Split('-');
                int a, b;
                if (range.Length == 2 && int.TryParse(range[0], out a) && int.TryParse(range[1], out b))
                {
                    if (b >= a)
                        asked += (long)b - a + 1;
                    for (var i = a; i <= b && result.Count < max; i++)
                        result.Add(i);
                }
                else if (int.TryParse(part.Trim(), out a))
                {
                    asked++;
                    if (result.Count < max)
                        result.Add(a);
                }
            }
            if (result.Count == 0)
            {
                result.Add(defaultIndex);
                asked = 1;
            }
            requested = (int)Math.Min(asked, int.MaxValue);
            return result;
        }
    }

    /// <summary>Writes the play-through record.</summary>
    public static class PlaythroughRecordFile
    {
        /// <summary>
        /// Writes <paramref name="json"/> to <paramref name="path"/>, creating its directory. A bare
        /// file name goes to the working directory; <c>CreateDirectory("")</c> used to throw for
        /// one, and the record was lost (M04-08). Returns false with the reason on failure.
        /// </summary>
        public static bool TryWrite(string path, string json, out string error)
        {
            try
            {
                var full = Path.GetFullPath(path);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(full, json);
                error = null;
                return true;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }
    }
}
