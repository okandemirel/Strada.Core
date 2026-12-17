using NUnit.Framework;
using Strada.Core.Editor.Windows;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// M10-75: the Time Machine diff compared active index sets only, so an entity destroyed
    /// and a new one created on the same index between two snapshots showed as unchanged.
    /// </summary>
    [TestFixture]
    public class TimeMachineDiffTests
    {
        private static WorldSnapshot Snapshot(int[] active, int[] versions) =>
            new WorldSnapshot { ActiveIndices = active, Versions = versions, NextEntityIndex = versions.Length };

        [Test]
        public void ARecycledIndex_IsADestroyAndACreate()
        {
            var before = Snapshot(new[] { 1, 2 }, new[] { 0, 1, 1 });
            var after = Snapshot(new[] { 1, 2 }, new[] { 0, 1, 2 });

            var diff = TimeMachineWindow.ComputeDiff(before, after);

            Assert.That(diff.DestroyedEntities, Is.EqualTo(new[] { 2 }));
            Assert.That(diff.CreatedEntities, Is.EqualTo(new[] { 2 }));

            after.ComputeLifecycleFlags(before);
            Assert.That(after.HasEntityCreations, Is.True);
            Assert.That(after.HasEntityDestructions, Is.True);
        }

        [Test]
        public void AnUnchangedEntity_IsNeither()
        {
            var before = Snapshot(new[] { 1 }, new[] { 0, 1 });
            var after = Snapshot(new[] { 1, 2 }, new[] { 0, 1, 1 });

            var diff = TimeMachineWindow.ComputeDiff(before, after);

            Assert.That(diff.DestroyedEntities, Is.Empty);
            Assert.That(diff.CreatedEntities, Is.EqualTo(new[] { 2 }));
        }
    }
}
