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
        public readonly Func<long> Checksum;
        /// <summary>Restores the start state before every run (untimed), so each checksum is the same known number.</summary>
        public readonly Action Reset;
        public Candidate(string name, Action body, Func<long> checksum = null, Action reset = null) { Name = name; Body = body; Checksum = checksum; Reset = reset; }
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

        public static List<Row> Run(string domain, string scenario, long operations, IList<Candidate> candidates, int warmup = Warmup, int samples = Samples)
        {
            foreach (var c in candidates)
                for (int i = 0; i < warmup; i++) { c.Reset?.Invoke(); c.Body(); if (c.Checksum != null) SinkValue = c.Checksum(); }

            var ns = new double[candidates.Count][];
            for (int i = 0; i < candidates.Count; i++) ns[i] = new double[samples];
            long expected = long.MinValue;
            for (int s = 0; s < samples; s++)
            {
                for (int k = 0; k < candidates.Count; k++)
                {
                    int i = (k + s) % candidates.Count;
                    var c = candidates[i];
                    c.Reset?.Invoke();
                    long start = Stopwatch.GetTimestamp();
                    c.Body();
                    ns[i][s] = (Stopwatch.GetTimestamp() - start) * 1_000_000_000.0 / Stopwatch.Frequency;
                    if (c.Checksum != null)
                    {
                        long sum = c.Checksum();
                        SinkValue = sum;
                        if (expected == long.MinValue) expected = sum;
                        else if (sum != expected)
                            throw new InvalidOperationException($"{scenario}: {c.Name} checksum {sum} != {expected}; the candidates are not doing the same work");
                    }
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

        /// <summary>Whether one call of <paramref name="body"/> allocates managed memory, after priming.</summary>
        public static bool Allocates(Action body)
        {
            for (int i = 0; i < 50; i++) body();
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

            var md = new StringBuilder();
            md.AppendLine($"# Comparative benchmark — {DateTime.Now:yyyy-MM-dd HH:mm}");
            md.AppendLine();
            md.AppendLine($"Unity {Application.unityVersion}, {SystemInfo.processorType} ({SystemInfo.processorCount} cores), {SystemInfo.operatingSystem}, Editor/Mono, batchmode. " +
                          $"Median of {CompBench.Samples} interleaved samples after {CompBench.Warmup} warm-ups per candidate; ns per operation; \"alloc\" = one operation allocates managed memory in steady state.");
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
                        md.Append(' ').Append(Format(r.PerOpNs)).Append(r.AllocatesPerOp == true ? " (alloc)" : "").Append(" |");
                        if (a.StartsWith("Strada")) strada = r.PerOpNs;
                        else if (!a.StartsWith("Manual") && !a.StartsWith("Plain") && !a.StartsWith("C# ")) bestOther = double.IsNaN(bestOther) ? r.PerOpNs : Math.Min(bestOther, r.PerOpNs);
                    }
                    if (!double.IsNaN(strada) && !double.IsNaN(bestOther))
                        md.AppendLine($" {(bestOther / strada):F2}x {(strada <= bestOther ? "faster" : "SLOWER")} |");
                    else md.AppendLine(" — |");
                }
                md.AppendLine();
            }
            md.AppendLine("Baselines (Manual new(), C# event, plain arrays) are the floor, not competitors; \"Strada vs best other\" compares against the best framework in the row.");
            File.WriteAllText(Path.Combine(dir, "comparative-results.md"), md.ToString());
            UnityEngine.Debug.Log($"[Comparative] report written to {dir}");
        }

        private static string Format(double ns) => ns >= 1_000_000 ? $"{ns / 1_000_000:F2} ms" : ns >= 1000 ? $"{ns / 1000:F2} µs" : $"{ns:F1} ns";
    }
}
