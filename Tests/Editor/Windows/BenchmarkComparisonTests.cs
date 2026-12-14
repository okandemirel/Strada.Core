using System;
using NUnit.Framework;
using Strada.Core.Editor.Benchmarking;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// M05-05: a benchmark that threw has all-zero timings, so comparing it with a passing
    /// baseline gave −100% — drawn as an improvement, and hidden by "Show Only Regressions".
    /// </summary>
    [TestFixture]
    public class BenchmarkComparisonTests
    {
        private static BenchmarkResult Ran(double avgMs, bool passed = true) => new BenchmarkResult
        {
            Name = "Spawn", Category = "ECS", Timestamp = DateTime.Now, Iterations = 100,
            TotalTimeMs = avgMs * 100, AverageTimeMs = avgMs, MinTimeMs = avgMs, MaxTimeMs = avgMs,
            Passed = passed, ErrorMessage = passed ? null : "over threshold"
        };

        private static BenchmarkResult Threw() => new BenchmarkResult
        {
            Name = "Spawn", Category = "ECS", Timestamp = DateTime.Now, Iterations = 100,
            Passed = false, ErrorMessage = "NullReferenceException"
        };

        [Test]
        public void ABenchmarkThatThrew_IsARegression_NotAnImprovement()
        {
            var c = BenchmarkComparison.Compare(Ran(1.0), Threw());
            Assert.That(c.IsRegression, Is.True, "a crash must show in the regression view");
            Assert.That(c.PercentageChange, Is.EqualTo(0), "there is no timing to compare, so no −100%");
            Assert.That(c.CurrentFailed, Is.True);
        }

        [Test]
        public void AThresholdFailureWithRealTimings_KeepsItsPercentage()
        {
            var c = BenchmarkComparison.Compare(Ran(1.0), Ran(1.5, passed: false));
            Assert.That(c.PercentageChange, Is.EqualTo(50.0).Within(1e-9));
            Assert.That(c.IsRegression, Is.True);
            Assert.That(c.CurrentFailed, Is.False);
        }

        [Test]
        public void AFasterRun_IsStillAnImprovement()
        {
            var c = BenchmarkComparison.Compare(Ran(1.0), Ran(0.5));
            Assert.That(c.PercentageChange, Is.EqualTo(-50.0).Within(1e-9));
            Assert.That(c.IsRegression, Is.False);
        }
    }
}
