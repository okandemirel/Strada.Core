using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Strada.Core.Editor.Validation
{
    /// <summary>
    /// Main architecture validator that manages and executes validation rules.
    /// </summary>
    public class ArchitectureValidator : IArchitectureValidator
    {
        private readonly List<IArchitectureRule> _rules = new List<IArchitectureRule>();
        private static ArchitectureValidator _instance;

        /// <summary>
        /// Gets the singleton instance of the architecture validator.
        /// </summary>
        public static ArchitectureValidator Instance => _instance ??= new ArchitectureValidator();

        public IReadOnlyList<IArchitectureRule> Rules => _rules;

        public ArchitectureValidator()
        {
            RegisterDefaultRules();
        }

        /// <summary>
        /// Registers the default set of Strada architecture rules.
        /// </summary>
        private void RegisterDefaultRules()
        {
            RegisterRule(new ComponentTypeValidator());
            RegisterRule(new ControllerEcsAccessRule());
            RegisterRule(new ViewBusinessLogicRule());
            RegisterRule(new ServiceUnityDependencyRule());
        }

        public void RegisterRule(IArchitectureRule rule)
        {
            if (rule == null)
                throw new ArgumentNullException(nameof(rule));

            if (_rules.Any(r => r.RuleId == rule.RuleId))
                return;

            _rules.Add(rule);
        }

        public bool UnregisterRule(string ruleId)
        {
            return _rules.RemoveAll(r => r.RuleId == ruleId) > 0;
        }

        public IEnumerable<ValidationIssue> ValidateType(Type type)
        {
            if (type == null)
                yield break;

            foreach (var rule in _rules)
            {
                if (!rule.AppliesTo(type))
                    continue;

                foreach (var issue in rule.Validate(type))
                {
                    yield return issue.WithType(type);
                }
            }
        }

        public IEnumerable<ValidationIssue> ValidateAssembly(Assembly assembly)
        {
            if (assembly == null)
                yield break;

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray();
            }

            foreach (var type in types)
            {
                foreach (var issue in ValidateType(type))
                {
                    yield return issue;
                }
            }
        }

        /// <summary>
        /// An assembly is validated when it can contain Strada code at all: it references
        /// Strada.Core, or it is one of the default assemblies. Matching on "Strada" in the
        /// assembly name skipped every generated module (Game.Modules.Inventory and the like),
        /// so ValidateAll found nothing in exactly the code the generator produces (ED-04).
        /// </summary>
        public static bool IsCandidateAssembly(System.Reflection.Assembly assembly)
        {
            var name = assembly.GetName().Name;
            if (name == "Strada.Core" || name.StartsWith("Strada.", StringComparison.Ordinal) || name.StartsWith("Assembly-CSharp", StringComparison.Ordinal))
                return true;
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name == "Strada.Core") return true;
            }
            return false;
        }

        /// <summary>
        /// Validates all Strada-related types in the current domain.
        /// </summary>
        public IEnumerable<ValidationIssue> ValidateAll()
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && IsCandidateAssembly(a));

            foreach (var assembly in assemblies)
            {
                foreach (var issue in ValidateAssembly(assembly))
                {
                    yield return issue;
                }
            }
        }

        /// <summary>
        /// Clears all registered rules.
        /// </summary>
        public void ClearRules()
        {
            _rules.Clear();
        }

        /// <summary>
        /// Resets to default rules.
        /// </summary>
        public void ResetToDefaults()
        {
            ClearRules();
            RegisterDefaultRules();
        }
    }
}
