using System;
using System.Linq;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Editor.Validation;
using Strada.Core.Patterns;
using Strada.Core.Patterns.Interfaces;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Validation
{
    /// <summary>
    /// Faz 14 rows on the architecture rules:
    /// M06-25 (substring matching flagged Reload as Load, compiler-generated lambdas were
    /// scanned, and any *Handler/*Manager counted as a service), M06-26 (an Entity handle,
    /// which Base itself hands out, was forbidden; any type named World was flagged;
    /// constructors were never looked at), M06-62 (a ScriptableObject config counted as a
    /// Unity dependency), M06-63 (a class implementing IController/IService/IView directly
    /// was never validated).
    /// </summary>
    [TestFixture]
    public class ArchitectureRuleTargetingTests
    {
        [TestCase("Reload", false)]
        [TestCase("Download", false)]
        [TestCase("Processor", false)]
        [TestCase("LoadLevel", true)]
        [TestCase("SaveGame", true)]
        [TestCase("RecalculateLayout", false)]
        [TestCase("CalculateDamage", true)]
        [TestCase("DoCalculate", true)]
        public void BusinessLogicNames_MatchWholeWords(string method, bool expected)
        {
            Assert.That(ViewBusinessLogicRule.HasBusinessLogicMethodName(method), Is.EqualTo(expected));
        }

        public class ClickHandler { }
        public class AudioManager { }

        public class LambdaView : View
        {
            private int _clicks;
            private ClickHandler _handler;
            private AudioManager _audio;

            // OnLoad is an allowed name; the capturing lambda inside it compiles to an
            // instance method <OnLoad>b__N_0 on this type, which is not.
            private void OnLoad() { Action a = () => _clicks++; a(); }
        }

        [Test]
        public void AViewIsNotFlaggedForItsLambdas_OrForHandlerAndManagerFields()
        {
            var issues = new ViewBusinessLogicRule().Validate(typeof(LambdaView)).ToList();

            Assert.That(issues.Select(i => i.Message), Is.Empty);
        }

        public class World { }

        [Test]
        public void AnEntityHandle_AndSomeoneElsesWorld_AreNotEcsInternals()
        {
            Assert.That(ControllerEcsAccessRule.IsEcsType(typeof(Entity)), Is.False);
            Assert.That(ControllerEcsAccessRule.IsEcsType(typeof(World)), Is.False);
            Assert.That(ControllerEcsAccessRule.IsEcsType(typeof(EntityManager)), Is.True);
            Assert.That(ControllerEcsAccessRule.IsEcsType(typeof(Strada.Core.ECS.World.World)), Is.True);
        }

        public class CtorController : Controller
        {
            public CtorController(EntityManager entities) { }
        }

        [Test]
        public void AControllerTakingTheEntityManagerInItsConstructor_IsFlagged()
        {
            var issues = new ControllerEcsAccessRule().Validate(typeof(CtorController)).ToList();

            Assert.That(issues.Any(i => i.Message.Contains("constructor")), Is.True,
                string.Join("\n", issues.Select(i => i.Message)));
        }

        [Test]
        public void AScriptableObjectConfig_IsNotAUnityDependency()
        {
            Assert.That(ServiceUnityDependencyRule.IsUnityType(typeof(ScriptableObject)), Is.False);
            Assert.That(ServiceUnityDependencyRule.IsUnityType(typeof(GameObject)), Is.True);
        }

        public class PlainService : IService { public void Initialize() { } }
        public class PlainController : IController { public void Initialize() { } }

        public class PlainView : MonoBehaviour, IView
        {
            public void Initialize() { }
            public void Show() { }
            public void Hide() { }
            public bool IsVisible => true;
        }

        [Test]
        public void ClassesImplementingThePatternInterfacesDirectly_AreValidated()
        {
            Assert.That(new ServiceUnityDependencyRule().AppliesTo(typeof(PlainService)), Is.True);
            Assert.That(new ControllerEcsAccessRule().AppliesTo(typeof(PlainController)), Is.True);
            Assert.That(new ViewBusinessLogicRule().AppliesTo(typeof(PlainView)), Is.True);
        }

        [Test]
        public void TheFrameworksOwnTypes_StayOutOfScope()
        {
            Assert.That(new ServiceUnityDependencyRule().AppliesTo(typeof(Service)), Is.False);
            Assert.That(new ControllerEcsAccessRule().AppliesTo(typeof(Controller)), Is.False);
            Assert.That(new ViewBusinessLogicRule().AppliesTo(typeof(View)), Is.False);
        }
    }
}
