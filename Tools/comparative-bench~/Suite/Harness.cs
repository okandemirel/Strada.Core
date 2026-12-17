using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using UnityConstraints = UnityEngine.TestTools.Constraints;

namespace Strada.ComparativeBench
{
    /// <summary>One measured cell: a scenario × an adapter.</summary>
    public sealed class Row
    {
        public string Domain, Scenario, Adapter;
        public double MedianNs, MinNs, MaxNs;
        public long Operations;
        public bool? AllocatesPerOp;
        public double PerOpNs => Operations > 0 ? MedianNs / Operations : MedianNs;
    }

    /// <summary>A competitor's body for one scenario.</summary>
    public readonly struct Candidate
    {
        public readonly string Name;
        public readonly Action Body;
        /// <summary>Untimed, after every run: must equal the scenario's independently computed expected value.</summary>
        public readonly Func<long> Checksum;
        /// <summary>Restores the start state before every run (untimed), so each checksum is the same known number.</summary>
        public readonly Action Reset;
        /// <summary>Optional untimed step between <see cref="Body"/> and <see cref="Body2"/>.</summary>
        public readonly Action Between;
        /// <summary>Optional second timed phase; its time is added to <see cref="Body"/>'s.</summary>
        public readonly Action Body2;
        public Candidate(string name, Action body, Func<long> checksum, Action reset = null, Action between = null, Action body2 = null)
        {
            Name = name; Body = body; Checksum = checksum ?? throw new ArgumentNullException(nameof(checksum)); Reset = reset; Between = between; Body2 = body2;
        }
    }

    /// <summary>
    /// Every candidate runs the same scenario, warmed the same way, sampled the same number
    /// of times, INTERLEAVED (sample 1 of each, then sample 2 of each, …, rotating the
    /// starting candidate) so that thermal state, GC phase and JIT warmth are shared as
    /// evenly as one process allows. Medians from Stopwatch ticks; the checksum keeps the
    /// work alive and equal across candidates.
    /// </summary>
    public static class CompBench
    {
        public static object Sink;
        public static long SinkValue;
        public const int Warmup = 2;
        public const int Samples = 7;

        /// <summary>
        /// Runs the scenario. <paramref name="expected"/> is computed by the test from the
        /// scenario's definition, not from any candidate, and every warm-up and every sample of
        /// every candidate must produce it.
        /// </summary>
        public static List<Row> Run(string domain, string scenario, long operations, long expected, IList<Candidate> candidates, int warmup = Warmup, int samples = Samples)
        {
            foreach (var c in candidates)
                for (int i = 0; i < warmup; i++) { c.Reset?.Invoke(); c.Body(); c.Between?.Invoke(); c.Body2?.Invoke(); Verify(scenario, c, expected, "warm-up"); }

            var ns = new double[candidates.Count][];
            for (int i = 0; i < candidates.Count; i++) ns[i] = new double[samples];
            for (int s = 0; s < samples; s++)
            {
                for (int k = 0; k < candidates.Count; k++)
                {
                    int i = (k + s) % candidates.Count;
                    var c = candidates[i];
                    c.Reset?.Invoke();
                    long start = Stopwatch.GetTimestamp();
                    c.Body();
                    long ticks = Stopwatch.GetTimestamp() - start;
                    if (c.Body2 != null)
                    {
                        c.Between?.Invoke();
                        start = Stopwatch.GetTimestamp();
                        c.Body2();
                        ticks += Stopwatch.GetTimestamp() - start;
                    }
                    ns[i][s] = ticks * 1_000_000_000.0 / Stopwatch.Frequency;
                    Verify(scenario, c, expected, $"sample {s + 1}");
                }
            }

            var rows = new List<Row>();
            for (int i = 0; i < candidates.Count; i++)
            {
                var sorted = (double[])ns[i].Clone();
                Array.Sort(sorted);
                double median = samples % 2 == 1 ? sorted[samples / 2] : (sorted[samples / 2 - 1] + sorted[samples / 2]) / 2.0;
                var row = new Row { Domain = domain, Scenario = scenario, Adapter = candidates[i].Name, MedianNs = median, MinNs = sorted[0], MaxNs = sorted[samples - 1], Operations = operations };
                rows.Add(row);
                ComparativeReport.Add(row);
                UnityEngine.Debug.Log($"[Comparative] {domain}/{scenario} {candidates[i].Name}: {row.PerOpNs:F1} ns/op (median {median / 1e6:F3} ms over {samples})");
            }
            return rows;
        }

        private static void Verify(string scenario, Candidate c, long expected, string when)
        {
            long sum = c.Checksum();
            SinkValue = sum;
            if (sum != expected)
                throw new InvalidOperationException($"{scenario}: {c.Name} checksum {sum} != expected {expected} ({when}); the candidate did not do the scenario's work");
        }

        /// <summary>Folds several checked quantities into one checksum; the expected side folds the expected quantities the same way.</summary>
        public static long Mix(params long[] parts)
        {
            long h = 17;
            foreach (var p in parts) h = unchecked(h * 1_000_003 + p);
            return h;
        }

        /// <summary>
        /// Whether one call of <paramref name="body"/> allocates managed memory, after priming.
        /// <paramref name="reset"/> runs before every call, outside the measured one, so state
        /// restoration (e.g. disposing the previous container) is not charged to the body.
        /// </summary>
        public static bool Allocates(Action body, Action reset = null)
        {
            for (int i = 0; i < 50; i++) { reset?.Invoke(); body(); }
            reset?.Invoke();
            try
            {
                Assert.That(new TestDelegate(body), UnityConstraints.Is.Not.AllocatingGCMemory());
                return false;
            }
            catch (AssertionException)
            {
                return true;
            }
        }

        public static void RecordAllocation(List<Row> rows, string adapter, bool allocates)
        {
            foreach (var r in rows) if (r.Adapter == adapter) r.AllocatesPerOp = allocates;
        }
    }

    /// <summary>Collects every row and writes JSON + Markdown next to the project when the run ends.</summary>
    [SetUpFixture]
    public class ComparativeReport
    {
        private static readonly List<Row> Rows = new List<Row>();
        public static void Add(Row row) { lock (Rows) Rows.Add(row); }

        [OneTimeTearDown]
        public void Write()
        {
            var dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            var json = new StringBuilder("[\n");
            for (int i = 0; i < Rows.Count; i++)
            {
                var r = Rows[i];
                json.Append("  {\"domain\":\"").Append(r.Domain).Append("\",\"scenario\":\"").Append(r.Scenario).Append("\",\"adapter\":\"").Append(r.Adapter)
                    .Append("\",\"perOpNs\":").Append(r.PerOpNs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(",\"medianNs\":").Append(r.MedianNs.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(",\"minNs\":").Append(r.MinNs.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(",\"maxNs\":").Append(r.MaxNs.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(",\"operations\":").Append(r.Operations)
                    .Append(",\"allocatesPerOp\":").Append(r.AllocatesPerOp.HasValue ? (r.AllocatesPerOp.Value ? "true" : "false") : "null")
                    .Append("}").Append(i + 1 < Rows.Count ? ",\n" : "\n");
            }
            json.Append("]\n");
            File.WriteAllText(Path.Combine(dir, "comparative-results.json"), json.ToString());

#if ENABLE_IL2CPP
            const string backend = "IL2CPP";
#else
            const string backend = "Mono";
#endif
            // The Editor is always a debug build, so only a player names its build kind.
            var runtime = Application.isEditor
                ? $"Editor/{backend}"
                : $"Player/{backend} {(UnityEngine.Debug.isDebugBuild ? "Development" : "Release")}";
            var md = new StringBuilder();
            md.AppendLine($"# Comparative benchmark — {DateTime.Now:yyyy-MM-dd HH:mm}");
            md.AppendLine();
            md.AppendLine($"Unity {Application.unityVersion}, {SystemInfo.processorType} ({SystemInfo.processorCount} cores), {SystemInfo.operatingSystem}, {runtime}, batchmode. " +
                          $"Median of interleaved samples (default {CompBench.Samples} after {CompBench.Warmup} warm-ups per candidate; the heavy build and ECS structural rows use 5 after 1–2); ns per operation.");
            md.AppendLine();
            foreach (var domain in Rows.Select(r => r.Domain).Distinct())
            {
                md.AppendLine($"## {domain}");
                md.AppendLine();
                var adapters = Rows.Where(r => r.Domain == domain).Select(r => r.Adapter).Distinct().ToList();
                md.Append("| Scenario |");
                foreach (var a in adapters) md.Append(' ').Append(a).Append(" |");
                md.AppendLine(" Strada vs best other |");
                md.Append("|---|");
                foreach (var _ in adapters) md.Append("---:|");
                md.AppendLine("---:|");
                foreach (var scenario in Rows.Where(r => r.Domain == domain).Select(r => r.Scenario).Distinct())
                {
                    md.Append("| ").Append(scenario).Append(" |");
                    double strada = double.NaN, bestOther = double.NaN;
                    foreach (var a in adapters)
                    {
                        var r = Rows.FirstOrDefault(x => x.Domain == domain && x.Scenario == scenario && x.Adapter == a);
                        if (r == null) { md.Append(" — |"); continue; }
                        md.Append(' ').Append(Format(r.PerOpNs)).Append(r.AllocatesPerOp == true ? " (alloc)" : r.AllocatesPerOp == false ? "" : " ·").Append(" |");
                        if (a.StartsWith("Strada")) strada = r.PerOpNs;
                        else if (!a.StartsWith("Manual") && !a.StartsWith("Plain") && !a.StartsWith("C# ")) bestOther = double.IsNaN(bestOther) ? r.PerOpNs : Math.Min(bestOther, r.PerOpNs);
                    }
                    if (!double.IsNaN(strada) && !double.IsNaN(bestOther))
                        md.AppendLine($" {(bestOther / strada):F2}x {(strada <= bestOther ? "faster" : "SLOWER")} |");
                    else md.AppendLine(" — |");
                }
                md.AppendLine();
            }
            md.AppendLine("Baselines (Manual new(), C# event, plain arrays) are the floor, not competitors; \"Strada vs best other\" compares against the best framework in the row, using only the cells that are present.");
            md.AppendLine();
            md.AppendLine("- \"(alloc)\": one operation was measured in steady state and allocates managed memory. No marker: measured, and it allocates nothing.");
            md.AppendLine("- \" ·\": allocation was not measured for this cell.");
            md.AppendLine("- \"—\": the framework does not support the scenario or it does not apply to it, so it is not a candidate in that row.");
            File.WriteAllText(Path.Combine(dir, "comparative-results.md"), md.ToString());
            UnityEngine.Debug.Log($"[Comparative] report written to {dir}");
        }

        private static string Format(double ns) => ns >= 1_000_000 ? $"{ns / 1_000_000:F2} ms" : ns >= 1000 ? $"{ns / 1000:F2} µs" : $"{ns:F1} ns";
    }
}
