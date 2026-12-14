using System;
using System.IO;
using NUnit.Framework;
using Strada.Core.Play;

namespace Strada.Core.DotnetTests.Play
{
    /// <summary>
    /// The runner's session request and record file, as pure functions.
    /// M04-09 / M10-18: `all`, ranges and lists were cut to twelve sessions with nothing
    /// recorded. M04-08: a bare file name lost the record (CreateDirectory("") throws).
    /// </summary>
    [TestFixture]
    public class PlaythroughRunTests
    {
        const int Max = PlaythroughVerdict.MaxSessionsPerRun;

        [Test]
        public void All_OverALargerCatalog_PlaysTheLimit_AndReportsEveryRequestedSession()
        {
            var played = PlaythroughSessions.Parse("all", defaultIndex: 1, catalogCount: 30, Max, out var requested);

            Assert.That(played, Has.Count.EqualTo(Max));
            Assert.That(played[0], Is.EqualTo(1));
            Assert.That(played[Max - 1], Is.EqualTo(Max));
            Assert.That(requested, Is.EqualTo(30));
        }

        [Test]
        public void RangeAndList_CountEverySessionRequested()
        {
            var played = PlaythroughSessions.Parse("1-20,25,30", 1, 0, Max, out var requested);

            Assert.That(played, Has.Count.EqualTo(Max));
            Assert.That(requested, Is.EqualTo(22));
        }

        [Test]
        public void AHugeRange_IsCountedWithoutBeingListed()
        {
            var played = PlaythroughSessions.Parse("1-2000000000", 1, 0, Max, out var requested);

            Assert.That(played, Has.Count.EqualTo(Max));
            Assert.That(requested, Is.EqualTo(2000000000));
        }

        [Test]
        public void WithinTheLimit_NothingIsDropped()
        {
            var played = PlaythroughSessions.Parse("3-5", 1, 0, Max, out var requested);
            Assert.That(played, Is.EqualTo(new[] { 3, 4, 5 }));
            Assert.That(requested, Is.EqualTo(3));

            played = PlaythroughSessions.Parse(null, 7, 0, Max, out requested);
            Assert.That(played, Is.EqualTo(new[] { 7 }));
            Assert.That(requested, Is.EqualTo(1));

            played = PlaythroughSessions.Parse("all", 2, 0, Max, out requested);
            Assert.That(played, Is.EqualTo(new[] { 2 }), "no catalog: the default session");
            Assert.That(requested, Is.EqualTo(1));
        }

        [Test]
        public void ARecordWithABareFileName_IsWrittenToTheWorkingDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), "strada-record-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var cwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = dir;
                var ok = PlaythroughRecordFile.TryWrite("playthrough.json", "{}", out var error);

                Assert.That(ok, Is.True, error);
                Assert.That(File.ReadAllText(Path.Combine(dir, "playthrough.json")), Is.EqualTo("{}"));
            }
            finally
            {
                Environment.CurrentDirectory = cwd;
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ARecordInAMissingDirectory_CreatesIt()
        {
            var dir = Path.Combine(Path.GetTempPath(), "strada-record-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(PlaythroughRecordFile.TryWrite(Path.Combine(dir, "a", "b.json"), "{}", out var error), Is.True, error);
                Assert.That(File.Exists(Path.Combine(dir, "a", "b.json")), Is.True);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ARecordThatCannotBeWritten_ReportsFalseWithTheReason()
        {
            var file = Path.Combine(Path.GetTempPath(), "strada-record-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(file, "x");
            try
            {
                // A path "under" a regular file cannot be created.
                var ok = PlaythroughRecordFile.TryWrite(Path.Combine(file, "record.json"), "{}", out var error);

                Assert.That(ok, Is.False);
                Assert.That(error, Is.Not.Null.And.Not.Empty);
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
