using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Patterns;
using Strada.Core.Patterns.Interfaces;

namespace Strada.Core.Editor.Validation
{
    /// <summary>
    /// Validates that Controllers do not directly access ECS components without using the Bridge layer.
    /// Requirements: 14.2
    /// </summary>
    public class ControllerEcsAccessRule : IArchitectureRule
    {
        public string RuleId => "STRADA002";
        public string RuleName => "Controller ECS Access";
        public string Description => "Controllers should not directly access EntityManager or World; use the Sync layer instead";

        // Matched by type, never by simple name: a game's own class called World is not the
        // ECS world (M06-26). The ECS namespace check below covers the rest of the internals.
        private static readonly Type[] ForbiddenTypes = new[]
        {
            typeof(EntityManager),
        };

        public bool AppliesTo(Type type)
        {
            if (type == null || type.IsInterface)
                return false;
            // The framework's own base classes (Controller, TickableController, …) are the
            // ones excluded; a user's abstract controller base is validated like any other,
            // since DeclaredOnly scanning means nobody else looks at its members.
            if (type.Assembly == typeof(Controller).Assembly)
                return false;

            // IController as well as the base class: a class implementing the interface
            // directly is a controller too, and was never looked at (M06-63).
            return typeof(Controller).IsAssignableFrom(type) || typeof(IController).IsAssignableFrom(type);
        }

        public IEnumerable<ValidationIssue> Validate(Type type)
        {
            // DeclaredOnly, like the method scan below: the framework's own Base class gives
            // every controller a World and an EntityManager property, and scanning inherited
            // members reported those two as violations on an empty controller (ED-04). A
            // user base class is validated on its own when the walk reaches it.
            var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Static |
                                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            foreach (var field in fields)
            {
                if (IsEcsType(field.FieldType))
                {
                    yield return new ValidationIssue(
                        ValidationSeverity.Warning,
                        $"Controller '{type.Name}' has field '{field.Name}' of ECS type '{field.FieldType.Name}'",
                        "Use EntityMediator or EventBus to interact with ECS instead of direct access");
                }
            }

            var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Static |
                                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            foreach (var prop in properties)
            {
                if (IsEcsType(prop.PropertyType))
                {
                    yield return new ValidationIssue(
                        ValidationSeverity.Warning,
                        $"Controller '{type.Name}' has property '{prop.Name}' of ECS type '{prop.PropertyType.Name}'",
                        "Use EntityMediator or EventBus to interact with ECS instead of direct access");
                }
            }

            // GetMethods never returns constructors, and constructor injection is exactly how an
            // EntityManager would arrive (M06-26). Method bodies are not inspected: that takes
            // IL reading, which this reflection-only rule does not do.
            foreach (var ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                foreach (var param in ctor.GetParameters())
                {
                    if (IsEcsType(param.ParameterType))
                    {
                        yield return new ValidationIssue(
                            ValidationSeverity.Warning,
                            $"Controller '{type.Name}' constructor has parameter '{param.Name}' of ECS type '{param.ParameterType.Name}'",
                            "Use EntityMediator or EventBus to interact with ECS instead of direct access");
                    }
                }
            }

            var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | 
                                          BindingFlags.Public | BindingFlags.NonPublic | 
                                          BindingFlags.DeclaredOnly);
            foreach (var method in methods)
            {
                if (IsEcsType(method.ReturnType))
                {
                    yield return new ValidationIssue(
                        ValidationSeverity.Warning,
                        $"Controller '{type.Name}' method '{method.Name}' returns ECS type '{method.ReturnType.Name}'",
                        "Use EntityMediator or EventBus to interact with ECS instead of direct access");
                }

                foreach (var param in method.GetParameters())
                {
                    if (IsEcsType(param.ParameterType))
                    {
                        yield return new ValidationIssue(
                            ValidationSeverity.Warning,
                            $"Controller '{type.Name}' method '{method.Name}' has parameter '{param.Name}' of ECS type '{param.ParameterType.Name}'",
                            "Use EntityMediator or EventBus to interact with ECS instead of direct access");
                    }
                }
            }
        }

        /// <summary>
        /// Checks if a type is an ECS-related type that Controllers shouldn't access directly.
        /// </summary>
        public static bool IsEcsType(Type type)
        {
            if (type == null)
                return false;

            foreach (var forbidden in ForbiddenTypes)
            {
                if (type == forbidden || type.IsSubclassOf(forbidden))
                    return true;
            }

            // An Entity is a handle, not ECS internals: Base itself hands controllers
            // CreateEntity() and DestroyEntity(Entity) (M06-26).
            if (type == typeof(Entity))
                return false;

            if (type.Namespace != null &&
                type.Namespace.Contains("Strada.Core.ECS") &&
                !typeof(IComponent).IsAssignableFrom(type) &&
                type != typeof(IComponent))
            {
                return true;
            }

            if (type.IsGenericType)
            {
                foreach (var arg in type.GetGenericArguments())
                {
                    if (IsEcsType(arg))
                        return true;
                }
            }

            return false;
        }
    }
}
