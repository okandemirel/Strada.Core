using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Strada.Core.Editor.Headless;

namespace Strada.Core.Editor.Tests.Headless
{
    /// <summary>
    /// M10-61: exception messages go into the result files' arrays, and the builders escaped
    /// only quote and backslash (the player builder also \n), so a \r or a tab left the file
    /// unparsable. M07-64: the player result said "playthrough": false for a build that
    /// compiled the runner in through the project's own scripting defines.
    /// </summary>
    [TestFixture]
    public class ResultJsonEscapingTests
    {
        string _path;

        [SetUp]
        public void SetUp()
        {
            _path = Path.GetTempFileName();
            StradaPlayerBuilder.ResetState();
            StradaSceneBuilder.Problems.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            StradaPlayerBuilder.ResetState();
            StradaSceneBuilder.Problems.Clear();
            if (File.Exists(_path)) File.Delete(_path);
        }

        static void AssertNoRawControlCharacters(string text)
        {
            // Compared as ints: NUnit's ordering constraints do not order chars numerically.
            foreach (var c in text)
                Assert.That((int)c, Is.GreaterThanOrEqualTo(0x20), $"raw control character U+{(int)c:X4} in {text}");
        }

        [Test]
        public void PlayerResult_EscapesEveryControlCharacter()
        {
            StradaPlayerBuilder.Errors.Add("line one\r\nline two\tend\u0001");
            StradaPlayerBuilder.WriteResult(_path, StradaPlayerBuilder.ExitBuildFailed, "macos", null, 0, 1, new List<string>());

            var text = File.ReadAllText(_path);
            AssertNoRawControlCharacters(text);
            Assert.That(text, Does.Contain("line one\\r\\nline two\\tend\\u0001"));
        }

        [Test]
        public void SceneResult_EscapesEveryControlCharacter()
        {
            StradaSceneBuilder.Problems.Add("bad\r\nthing\t");
            StradaSceneBuilder.WriteResult(_path, 1);

            var text = File.ReadAllText(_path);
            AssertNoRawControlCharacters(text);
            Assert.That(text, Does.Contain("bad\\r\\nthing\\t"));
        }

        [TestCase(true, "", true)]
        [TestCase(false, "", false)]
        [TestCase(false, "FOO;STRADA_PLAYTHROUGH;BAR", true)]
        [TestCase(false, "STRADA_PLAYTHROUGH_OFF", false)]
        public void Playthrough_IsReportedWhenTheProjectDefinesItToo(bool requested, string projectDefines, bool expected)
        {
            Assert.That(StradaPlayerBuilder.CompilesPlaythrough(requested, projectDefines), Is.EqualTo(expected));
        }
    }
}
