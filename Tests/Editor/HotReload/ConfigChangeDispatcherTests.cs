using NUnit.Framework;
using Strada.Core.Editor.HotReload;

namespace Strada.Core.Editor.Tests.HotReload
{
    /// <summary>
    /// M07-57: one save of a CD_ asset is detected twice, and the dispatcher dropped the
    /// second detection by time (1 s per path), so a real second edit saved within that second
    /// was dropped too. Duplicates are now recognised by content.
    /// </summary>
    [TestFixture]
    public class ConfigChangeDispatcherTests
    {
        [SetUp]
        public void SetUp() => ConfigChangeDispatcher.Reset();

        [TearDown]
        public void TearDown() => ConfigChangeDispatcher.Reset();

        [Test]
        public void TheSecondDetectionOfOneSave_IsADuplicate()
        {
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_A.asset", "{\"v\":1}", 10.0), Is.False);
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_A.asset", "{\"v\":1}", 10.1), Is.True);
        }

        [Test]
        public void ASecondEditWithinTheSameSecond_IsNotDropped()
        {
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_A.asset", "{\"v\":1}", 10.0), Is.False);
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_A.asset", "{\"v\":2}", 10.2), Is.False);
        }

        [Test]
        public void OtherAssets_AreIndependent()
        {
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_A.asset", "{\"v\":1}", 10.0), Is.False);
            Assert.That(ConfigChangeDispatcher.IsDuplicate("Assets/CD_B.asset", "{\"v\":1}", 10.0), Is.False);
        }
    }
}
