using NUnit.Framework;
using Strada.Core.Editor.CodeGen;

namespace Strada.Core.DotnetTests.CodeGen
{
    /// <summary>
    /// M10-61: the headless builders escaped only quote and backslash (the player builder
    /// also \n), so an exception message with \r, a tab or another control character left the
    /// result file unparsable. They now share the .asmdef step's escaping.
    /// </summary>
    [TestFixture]
    public class JsonTextTests
    {
        [Test]
        public void EveryControlCharacter_IsEscaped()
        {
            var escaped = JsonText.Escape("a\"b\\c\nd\re\tf\u0001g");
            Assert.That(escaped, Is.EqualTo("a\\\"b\\\\c\\nd\\re\\tf\\u0001g"));
            foreach (var c in escaped)
                Assert.That(c, Is.GreaterThanOrEqualTo(' '), "a raw control character survived");
        }

        [Test]
        public void Quote_WrapsAndTreatsNullAsEmpty()
        {
            Assert.That(JsonText.Quote(null), Is.EqualTo("\"\""));
            Assert.That(JsonText.Quote("x"), Is.EqualTo("\"x\""));
        }
    }
}
