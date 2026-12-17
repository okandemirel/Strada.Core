using NUnit.Framework;
using Strada.Core.Editor.CodeGen;

namespace Strada.Core.DotnetTests.CodeGen
{
    /// <summary>
    /// M10-77, M06-36, M06-55, M06-68: the module generator's namespace check, the .asmdef
    /// step and the Assets/Create class-name check accepted reserved keywords (`Game.class`, a
    /// class named `event`), and the system registry emitted a keyword namespace unescaped.
    /// </summary>
    [TestFixture]
    public class CSharpIdentifierTests
    {
        [TestCase("Player", true)]
        [TestCase("_private", true)]
        [TestCase("var", true)] // contextual keyword: a legal name
        [TestCase("class", false)]
        [TestCase("event", false)]
        [TestCase("1Player", false)]
        [TestCase("New System", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsValid(string name, bool expected)
        {
            Assert.That(CSharpIdentifier.IsValid(name), Is.EqualTo(expected));
        }

        [Test]
        public void ANamespaceWithAKeywordSegment_IsRejected_AndTheSegmentIsNamed()
        {
            Assert.That(CSharpIdentifier.IsValidNamespace("Game.class", out var bad), Is.False);
            Assert.That(bad, Is.EqualTo("class"));
        }

        [TestCase("Game.Modules")]
        [TestCase("Game")]
        public void AnOrdinaryNamespace_IsAccepted(string ns)
        {
            Assert.That(CSharpIdentifier.IsValidNamespace(ns, out var bad), Is.True);
            Assert.That(bad, Is.Null);
        }

        [TestCase("Game..Modules")]
        [TestCase("Game.1st")]
        [TestCase("")]
        public void AMalformedNamespace_IsRejected(string ns)
        {
            Assert.That(CSharpIdentifier.IsValidNamespace(ns, out _), Is.False);
        }

        [Test]
        public void EscapeKeywords_PrefixesOnlyKeywordTokens()
        {
            Assert.That(CSharpIdentifier.EscapeKeywords("Game.event.MoveSystem"), Is.EqualTo("Game.@event.MoveSystem"));
            Assert.That(CSharpIdentifier.EscapeKeywords("Game.Systems.Repeat<Game.@class.Item, int>"),
                Is.EqualTo("Game.Systems.Repeat<Game.@class.Item, @int>"));
            Assert.That(CSharpIdentifier.EscapeKeywords("Game.Eventful.Classy"), Is.EqualTo("Game.Eventful.Classy"));
        }
    }
}
