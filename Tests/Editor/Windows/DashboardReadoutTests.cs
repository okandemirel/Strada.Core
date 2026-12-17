using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.Editor.Windows;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// M05-07: the Dashboard's DI lifetime filter mapped "Singleton" to Transient and back,
    /// and its badge printed "S" for Scoped. M05-08: its FPS counted OnInspectorUpdate
    /// calls (about 10 a second), not game frames.
    /// </summary>
    [TestFixture]
    public class DashboardReadoutTests
    {
        [Test]
        public void LifetimeFilter_SelectsTheLifetimeItsLabelNames()
        {
            var options = StradaDashboardWindow.LifetimeFilterOptions;
            for (int i = 0; i < options.Length; i++)
            {
                var lifetime = StradaDashboardWindow.LifetimeFromFilterIndex(i);
                Assert.That(lifetime.HasValue ? lifetime.Value.ToString() : "All", Is.EqualTo(options[i]));
                Assert.That(StradaDashboardWindow.LifetimeFilterIndexOf(lifetime), Is.EqualTo(i), "the popup shows what was selected");
            }
        }

        [Test]
        public void LifetimeBadge_MatchesTheLegend()
        {
            Assert.That(StradaDashboardWindow.LifetimeBadge(Lifetime.Singleton), Is.EqualTo("S"));
            Assert.That(StradaDashboardWindow.LifetimeBadge(Lifetime.Transient), Is.EqualTo("T"));
            Assert.That(StradaDashboardWindow.LifetimeBadge(Lifetime.Scoped), Is.EqualTo("C"));
        }

        [Test]
        public void FrameRate_CountsGameFrames_NotEditorTicks()
        {
            var sampler = new StradaDashboardWindow.FrameRateSampler();
            int frame = 1000;
            double t = 100.0;
            sampler.Sample(frame, t, 1f / 140f);

            // The editor ticks about ten times a second while the game runs 140 frames a second.
            for (int i = 0; i < 11; i++)
            {
                frame += 14;
                t += 0.1;
                sampler.Sample(frame, t, 1f / 140f);
            }

            Assert.That(sampler.Fps, Is.EqualTo(140f).Within(1f));
            Assert.That(sampler.FrameMs, Is.EqualTo(1000f / 140f).Within(0.01f));
        }

        [Test]
        public void FrameRate_DropsToZeroWhenTheRunningGamePauses()
        {
            var sampler = new StradaDashboardWindow.FrameRateSampler();
            int frame = 500;
            double t = 10.0;
            sampler.Sample(frame, t, 1f / 30f);

            // Running at 30 fps for a little over a second: a positive reading first.
            for (int i = 0; i < 12; i++)
            {
                frame += 3;
                t += 0.1;
                sampler.Sample(frame, t, 1f / 30f);
            }
            Assert.That(sampler.Fps, Is.EqualTo(30f).Within(1f), "the game was running");

            // Paused: the frame count holds for more than a full one-second window.
            for (int i = 0; i < 25; i++)
            {
                t += 0.1;
                sampler.Sample(frame, t, 1f / 30f);
            }
            Assert.That(sampler.Fps, Is.EqualTo(0f), "a paused game runs no frames");
        }
    }
}
