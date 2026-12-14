using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Editor.Headless;

namespace Strada.Core.Editor.Tests.Headless
{
    /// <summary>
    /// M07-01: a plain reference list (ModuleConfig._dependencies) serialises as a block
    /// sequence, which the on-disk check never matched, so a correct file failed with
    /// exit 13. M07-02: a prefab's verification read only the root's own components, so a
    /// child's lost wiring exited 0, and the scene still demanded the fields of children
    /// of a template that had been removed from it.
    /// Run() is not called here: it replaces the open scene and writes into Assets.
    /// </summary>
    [TestFixture]
    public class SceneBuilderVerificationTests
    {
        [SetUp]
        public void SetUp() => StradaSceneBuilder.Problems.Clear();

        [TearDown]
        public void TearDown() => StradaSceneBuilder.Problems.Clear();

        private static StradaSceneBuilder.LinkDemand Scalar(string key, string scope = null) =>
            new StradaSceneBuilder.LinkDemand(scope, key, plainList: false);

        private static StradaSceneBuilder.LinkDemand List(string key, string scope = null) =>
            new StradaSceneBuilder.LinkDemand(scope, key, plainList: true);

        private static void Verify(string yaml, StradaSceneBuilder.LinkDemand demand, int count) =>
            StradaSceneBuilder.VerifyLinks(yaml, "test", new Dictionary<StradaSceneBuilder.LinkDemand, int> { [demand] = count });

        private static int DemandOf(Dictionary<StradaSceneBuilder.LinkDemand, int> demands, StradaSceneBuilder.LinkDemand d) =>
            demands.TryGetValue(d, out var n) ? n : 0;

        [Test]
        public void PlainReferenceList_WithRealLinks_Passes()
        {
            Verify("  _dependencies:\n  - {fileID: 11400000, guid: abc, type: 2}\n  - {fileID: 11400000, guid: def, type: 2}\n  _other: 1\n",
                List("_dependencies"), 2);
            Assert.That(StradaSceneBuilder.Problems, Is.Empty);
        }

        [Test]
        public void PlainReferenceList_WithANullEntry_Fails()
        {
            Verify("  _dependencies:\n  - {fileID: 11400000, guid: abc, type: 2}\n  - {fileID: 0}\n", List("_dependencies"), 2);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        [Test]
        public void PlainReferenceList_Empty_Fails()
        {
            Verify("  _dependencies: []\n", List("_dependencies"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        [Test]
        public void WrapperList_StillCountedUnderItsInnerField()
        {
            Verify("  _modules:\n  - _config: {fileID: 11400000, guid: abc, type: 2}\n    _enabled: 1\n", Scalar("_config"), 1);
            Assert.That(StradaSceneBuilder.Problems, Is.Empty);
        }

        [Test]
        public void InlineReference_StillChecked()
        {
            Verify("  _target: {fileID: 0}\n", Scalar("_target"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        private static SceneSpecField Prefab(string name, string reference) =>
            new SceneSpecField { name = name, kind = "prefab", reference = reference };

        private static SceneSpecObject Obj(string id, string parent = null, string prefabPath = null, bool keep = true,
            params SceneSpecField[] fields) => new SceneSpecObject
        {
            id = id, name = id, parent = parent, prefabPath = prefabPath, keepInScene = keep,
            components = new List<SceneSpecComponent> { new SceneSpecComponent { type = "T", fields = new List<SceneSpecField>(fields) } }
        };

        private static SceneSpec Spec(params SceneSpecObject[] objects) =>
            new SceneSpec { objects = new List<SceneSpecObject>(objects) };

        [Test]
        public void PrefabDemands_IncludeTheChildrensWiring()
        {
            var enemy = Obj("enemy", prefabPath: "Assets/Enemy.prefab", keep: false);
            var gun = Obj("gun", parent: "enemy", fields: Prefab("_bulletPrefab", "bullet"));
            var spec = Spec(enemy, gun, Obj("bullet", prefabPath: "Assets/Bullet.prefab", keep: false));

            var demands = StradaSceneBuilder.PrefabDemands(spec, enemy);
            Assert.That(DemandOf(demands, Scalar("_bulletPrefab")), Is.EqualTo(1));
        }

        [Test]
        public void PrefabDemands_IncludeReferenceLists()
        {
            var list = new SceneSpecField { name = "_dependencies", kind = "referenceList", references = new List<string> { "a", "b" } };
            var root = Obj("root", prefabPath: "Assets/Root.prefab", fields: list);

            var demands = StradaSceneBuilder.PrefabDemands(Spec(root), root);
            Assert.That(DemandOf(demands, List("_dependencies")), Is.EqualTo(2));
        }

        [Test]
        public void PrefabDemands_SkipANestedTemplateRemovedBeforeTheFinalSave()
        {
            var parent = Obj("parent", prefabPath: "Assets/Parent.prefab");
            var nested = Obj("nested", parent: "parent", prefabPath: "Assets/Nested.prefab", keep: false,
                fields: Prefab("_fx", "parent"));
            var grandchild = Obj("grandchild", parent: "nested", fields: Prefab("_fx2", "parent"));

            var demands = StradaSceneBuilder.PrefabDemands(Spec(parent, nested, grandchild), parent);
            Assert.That(DemandOf(demands, Scalar("_fx")), Is.EqualTo(0), "the nested template is not in the parent's final prefab");
            Assert.That(DemandOf(demands, Scalar("_fx2")), Is.EqualTo(0));
        }

        [Test]
        public void SceneDemands_SkipTheChildrenOfARemovedTemplate()
        {
            var enemy = Obj("enemy", prefabPath: "Assets/Enemy.prefab", keep: false);
            var gun = Obj("gun", parent: "enemy", fields: Prefab("_bulletPrefab", "bullet"));
            var spawner = Obj("spawner", fields: Prefab("_enemyPrefab", "enemy"));

            var demands = StradaSceneBuilder.SceneDemands(Spec(enemy, gun, spawner));
            Assert.That(DemandOf(demands, Scalar("_bulletPrefab")), Is.EqualTo(0), "the gun left the scene with its parent");
            Assert.That(DemandOf(demands, Scalar("_enemyPrefab")), Is.EqualTo(1));
        }

        // Codex review: a child's null _target passed because another component had a
        // populated LIST named _target, and the check counted the list's entries.
        private const string ChildNullTargetBesideAList =
            "--- !u!114 &100\nMonoBehaviour:\n  m_Script: {fileID: 11500000, guid: aaa, type: 3}\n  _target: {fileID: 0}\n" +
            "--- !u!114 &200\nMonoBehaviour:\n  m_Script: {fileID: 11500000, guid: bbb, type: 3}\n  _target:\n  - {fileID: 123}\n";

        [Test]
        public void AScalarReference_IsNotSatisfiedByAListOfTheSameName()
        {
            Verify(ChildNullTargetBesideAList, Scalar("_target"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        [Test]
        public void AScalarReference_IsNotSatisfiedByAListOfTheSameName_WhenScoped()
        {
            Verify(ChildNullTargetBesideAList, Scalar("_target", scope: "aaa"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        [Test]
        public void AScopedReference_IsNotSatisfiedByAnotherComponentsLink()
        {
            const string yaml =
                "--- !u!114 &100\nMonoBehaviour:\n  m_Script: {fileID: 11500000, guid: aaa, type: 3}\n  _target: {fileID: 0}\n" +
                "--- !u!114 &200\nMonoBehaviour:\n  m_Script: {fileID: 11500000, guid: bbb, type: 3}\n  _target: {fileID: 55}\n";
            Verify(yaml, Scalar("_target", scope: "aaa"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1), "bbb's link is not aaa's");

            StradaSceneBuilder.Problems.Clear();
            Verify(yaml, Scalar("_target", scope: "bbb"), 1);
            Assert.That(StradaSceneBuilder.Problems, Is.Empty);
        }

        [Test]
        public void AScopeNoDocumentCarries_FallsBackToTheWholeFile()
        {
            Assert.That(StradaSceneBuilder.ScopeText(ChildNullTargetBesideAList, "zzz"), Is.EqualTo(ChildNullTargetBesideAList));
            Assert.That(StradaSceneBuilder.ScopeText(ChildNullTargetBesideAList, "bbb"), Does.Not.Contain("guid: aaa"));
        }

        [Test]
        public void APlainList_IsNotSatisfiedByAScalarOfTheSameName()
        {
            Verify("  _deps: {fileID: 77}\n", List("_deps"), 1);
            Assert.That(StradaSceneBuilder.Problems, Has.Count.EqualTo(1));
        }

        [Test]
        public void Demands_CarryTheOwningComponentsScope()
        {
            var child = Obj("child", fields: Prefab("_bulletPrefab", "b"));
            var demands = StradaSceneBuilder.SceneDemands(Spec(child), type => type == "T" ? "aaa" : null);
            Assert.That(DemandOf(demands, Scalar("_bulletPrefab", scope: "aaa")), Is.EqualTo(1));
        }
    }
}
