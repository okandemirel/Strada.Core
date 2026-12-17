using System.Linq;
using NUnit.Framework;
using Strada.Core.Logging;

namespace Strada.Core.Tests.Tests.Runtime.Logging
{
    /// <summary>
    /// M10-57: the log buffer is a ring, and a MaxLogEntries change after it had wrapped left it
    /// out of order. Shrinking kept the first physical slots (a mix of the newest and the
    /// oldest entries) and growing appended behind a head that still pointed mid-buffer.
    /// Either way LogEntries must stay oldest-first and keep the newest entries.
    /// </summary>
    [TestFixture]
    public sealed class StradaLogBufferTests
    {
        private int _maxEntries;
        private bool _showLogs;

        [SetUp]
        public void SetUp()
        {
            var settings = StradaLogSettings.Instance;
            _maxEntries = settings.MaxLogEntries;
            _showLogs = settings.ShowLogs;
            settings.ShowLogs = false;
            StradaLog.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            var settings = StradaLogSettings.Instance;
            settings.MaxLogEntries = _maxEntries;
            settings.ShowLogs = _showLogs;
            StradaLog.Clear();
        }

        private static void LogRange(int from, int to)
        {
            for (int i = from; i < to; i++) StradaLog.Log("m" + i);
        }

        private static string[] Expected(int from, int to) =>
            Enumerable.Range(from, to - from).Select(i => "m" + i).ToArray();

        private static string[] Messages() => StradaLog.LogEntries.Select(e => e.Message).ToArray();

        [Test]
        public void Shrinking_AfterTheBufferWrapped_KeepsTheNewestEntries_OldestFirst()
        {
            StradaLogSettings.Instance.MaxLogEntries = 200;
            LogRange(0, 250);

            StradaLogSettings.Instance.MaxLogEntries = 100;
            LogRange(250, 251);

            Assert.That(Messages(), Is.EqualTo(Expected(151, 251)));
        }

        [Test]
        public void Growing_AfterTheBufferWrapped_AppendsAfterTheNewestEntry()
        {
            StradaLogSettings.Instance.MaxLogEntries = 100;
            LogRange(0, 150);

            StradaLogSettings.Instance.MaxLogEntries = 200;
            LogRange(150, 151);

            Assert.That(Messages(), Is.EqualTo(Expected(50, 151)));
        }

        [Test]
        public void Shrinking_BeforeTheBufferWrapped_KeepsTheNewestEntries()
        {
            StradaLogSettings.Instance.MaxLogEntries = 200;
            LogRange(0, 150);

            StradaLogSettings.Instance.MaxLogEntries = 100;
            LogRange(150, 151);

            Assert.That(Messages(), Is.EqualTo(Expected(51, 151)));
        }
    }
}
