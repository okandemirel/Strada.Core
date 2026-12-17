using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    /// <summary>
    /// The one way a benchmark here measures: warm-up first, several samples, the median
    /// reported in nanoseconds from Stopwatch ticks, and a checksum handed to
    /// <see cref="BenchmarkSink"/> so the work cannot be optimised away. A benchmark that
    /// compared one cold Stopwatch reading against one warmed reading, in whole
    /// milliseconds, published a ratio that said nothing (QA-02).
    /// </summary>
    public static class Bench
    {
        public readonly struct Result
        {
            public readonly string Label;
            public readonly double MedianNs, MinNs, MaxNs;
            public readonly int Samples;
            public Result(string label, double medianNs, double minNs, double maxNs, int samples)
            {
                Label = label; MedianNs = medianNs; MinNs = minNs; MaxNs = maxNs; Samples = samples;
            }
            public double MedianMs => MedianNs / 1_000_000.0;
            /// <summary>Median cost of one of <paramref name="operations"/> operations, in ns.</summary>
            public double PerOpNs(long operations) => MedianNs / operations;
        }

        public static double TicksToNs(long ticks) => ticks * 1_000_000_000.0 / Stopwatch.Frequency;

        /// <summary>
        /// Runs <paramref name="body"/> <paramref name="warmup"/> times unmeasured, then
        /// <paramref name="samples"/> times measured, and returns the median. When
        /// <paramref name="checksum"/> is given its value after each sample is consumed, and
        /// compared with <paramref name="expectedChecksum"/> when that is given.
        /// </summary>
        public static Result Measure(string label, Action body, int warmup = 3, int samples = 7,
            Func<long> checksum = null, long? expectedChecksum = null, Action reset = null)
        {
            if (samples < 1) throw new ArgumentOutOfRangeException(nameof(samples));
            for (int i = 0; i < warmup; i++) { reset?.Invoke(); body(); }

            var ns = new double[samples];
            for (int i = 0; i < samples; i++)
            {
                // Every sample starts from the same state (untimed), so the checksum after it
                // is the same known value every time — a body that does less work than it
                // claims cannot pass.
                reset?.Invoke();
                long start = Stopwatch.GetTimestamp();
                body();
                ns[i] = TicksToNs(Stopwatch.GetTimestamp() - start);
                if (checksum != null)
                {
                    long sum = checksum();
                    BenchmarkSink.Consume(sum);
                    if (expectedChecksum.HasValue && sum != expectedChecksum.Value)
                        throw new InvalidOperationException($"{label}: checksum {sum} != expected {expectedChecksum.Value}; the benchmark body is not doing the work it claims");
                }
            }
            return Summarize(label, ns);
        }

        /// <summary>
        /// <see cref="Measure"/> for a body that must be awaited (an async test). Same warm-up,
        /// sampling, reset and checksum rules; the summary and the log line come from the same
        /// place, so an async benchmark reports exactly like a synchronous one.
        /// </summary>
        public static async Task<Result> MeasureAsync(string label, Func<Task> body, int warmup = 3, int samples = 7,
            Func<long> checksum = null, long? expectedChecksum = null, Action reset = null)
        {
            if (samples < 1) throw new ArgumentOutOfRangeException(nameof(samples));
            for (int i = 0; i < warmup; i++) { reset?.Invoke(); await body(); }

            var ns = new double[samples];
            for (int i = 0; i < samples; i++)
            {
                reset?.Invoke();
                long start = Stopwatch.GetTimestamp();
                await body();
                ns[i] = TicksToNs(Stopwatch.GetTimestamp() - start);
                if (checksum != null)
                {
                    long sum = checksum();
                    BenchmarkSink.Consume(sum);
                    if (expectedChecksum.HasValue && sum != expectedChecksum.Value)
                        throw new InvalidOperationException($"{label}: checksum {sum} != expected {expectedChecksum.Value}; the benchmark body is not doing the work it claims");
                }
            }
            return Summarize(label, ns);
        }

        /// <summary>The one place samples are sorted, the median taken and the result logged.</summary>
        private static Result Summarize(string label, double[] ns)
        {
            int samples = ns.Length;
            Array.Sort(ns);
            double median = samples % 2 == 1 ? ns[samples / 2] : (ns[samples / 2 - 1] + ns[samples / 2]) / 2.0;
            var result = new Result(label, median, ns[0], ns[samples - 1], samples);
            UnityEngine.Debug.Log($"[Bench] {label}: median {result.MedianMs:F3} ms (min {ns[0] / 1e6:F3}, max {ns[samples - 1] / 1e6:F3}, n={samples})");
            return result;
        }
    }
}
