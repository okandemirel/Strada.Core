using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Strada.SourceGeneration
{
    /// <summary>
    /// Emits a typed constructor call for every type the compilation registers with a closed
    /// generic registration call (<c>Register&lt;T&gt;()</c>, <c>Register&lt;TService, TImpl&gt;()</c>
    /// and the module builder's equivalents), and registers it with
    /// <c>Strada.Core.DI.GeneratedConstructors</c> on load. A runtime without compiled dynamic code
    /// (IL2CPP) then builds such a type with <c>new</c> instead of <c>ConstructorInfo.Invoke</c>.
    /// </summary>
    /// <remarks>
    /// <para>Only the constructor call is generated. The container still selects the constructor
    /// and resolves the arguments; the generated call takes them in parameter order, and the
    /// container ignores it unless its parameter types are exactly those of the constructor it
    /// selected itself. A throwing constructor is wrapped in the TargetInvocationException
    /// reflection raises, and the arguments are cast before the try, so only the constructor's
    /// own exception is wrapped.</para>
    /// <para>A type is skipped, and keeps being built by reflection, whenever the generated line
    /// might not compile or might not be the container's call: an interface, abstract, static,
    /// generic (open or closed), special or file-local type; a type with required members,
    /// declared or inherited; a type that is, or derives from, a partial class in source, which
    /// another generator may change; a type, constructor or parameter type that this assembly
    /// cannot reach, or whose emitted name does not bind to that very symbol in the generated
    /// file (ambiguous, shadowed, extern-alias only); no public constructor whose parameters are
    /// all reference types passed by value; a dynamic or pointer type inside a parameter;
    /// anything marked [Obsolete] or [Experimental]: the type, a base, the constructor or a
    /// parameter type. Nothing at all is emitted when a name the file itself uses (System.Type,
    /// System.Exception, TargetInvocationException, GeneratedConstructors, Unity's initializer
    /// attribute and load type) does not bind to the type its defining assembly (corlib,
    /// Strada.Core, UnityEngine.CoreModule) declares, or the generated namespace is taken.</para>
    /// </remarks>
    [Generator]
    public sealed class RegistrationConstructorGenerator : IIncrementalGenerator
    {
        private const string RuntimeInitializeOnLoadMethodAttribute = "UnityEngine.RuntimeInitializeOnLoadMethodAttribute";
        private const string GeneratedConstructorsType = "Strada.Core.DI.GeneratedConstructors";
        private const string ObsoleteAttribute = "System.ObsoleteAttribute";
        // Matched by name: older reference sets do not have the type.
        private const string ExperimentalAttribute = "System.Diagnostics.CodeAnalysis.ExperimentalAttribute";
        private const string RuntimeInitializeLoadType = "UnityEngine.RuntimeInitializeLoadType";
        private const string StradaCoreAssembly = "Strada.Core";
        private const string UnityCoreModuleAssembly = "UnityEngine.CoreModule";


        // The registration calls whose last type argument is a type the container constructs, by
        // the declaring type's metadata name. Every one ends in a type registration built by the
        // container's own factory (RegisterController/RegisterService through
        // RegisterWithMemberInjection), which is where the generated call is consulted.
        private static readonly Dictionary<string, string[]> RegistrationMethods = new()
        {
            ["Strada.Core.DI.ContainerBuilder"] = new[] { "Register" },
            ["Strada.Core.DI.IContainerBuilder"] = new[] { "Register" },
            ["Strada.Core.DI.IScopeBuilder"] = new[] { "Register" },
            // RegisterFactory<TInterface, TImplementation>() is a type registration; the
            // one-type-argument RegisterFactory<T>(factory) is a delegate and is not ("`2").
            ["Strada.Core.Modules.ModuleBuilder"] = new[] { "Register", "RegisterModel", "RegisterController", "RegisterService", "RegisterFactory`2" },
            ["Strada.Core.Modules.IModuleBuilder"] = new[] { "Register", "RegisterModel", "RegisterController", "RegisterService", "RegisterFactory`2" },
        };

        private static readonly HashSet<string> MethodNames = new(RegistrationMethods.Values.SelectMany(v => v).Select(n => n.Split('`')[0]), StringComparer.Ordinal);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var registered = context.SyntaxProvider
                .CreateSyntaxProvider(
                    predicate: static (node, _) => node is InvocationExpressionSyntax invocation && InvokedGenericName(invocation) is { } name && MethodNames.Contains(name.Identifier.ValueText),
                    transform: static (ctx, ct) => Extract(ctx, ct))
                .Where(static r => r is not null)
                .Collect();

            // Three facts of the compilation, reduced to values so the cache still holds: whether
            // it can name the runtime's entry point and Unity's load hook, and its name, which
            // keeps each assembly's generated class distinct from another's under InternalsVisibleTo.
            var host = context.CompilationProvider.Select(static (compilation, _) =>
            {
                var api = DefinedIn(compilation, StradaCoreAssembly, GeneratedConstructorsType);
                var runtimeInitialize = DefinedIn(compilation, UnityCoreModuleAssembly, RuntimeInitializeOnLoadMethodAttribute) != null
                                        && DefinedIn(compilation, UnityCoreModuleAssembly, RuntimeInitializeLoadType) != null;
                return (
                    Api: api != null && compilation.IsSymbolAccessibleWithin(api, compilation.Assembly)
                         && FixedNamesBind(compilation, api, runtimeInitialize)
                         && !compilation.GlobalNamespace.GetMembers(NamespaceOf(compilation.AssemblyName ?? string.Empty)).Any(),
                    RuntimeInitialize: runtimeInitialize,
                    Assembly: compilation.AssemblyName ?? string.Empty);
            });

            context.RegisterSourceOutput(registered.Combine(host), static (spc, source) =>
            {
                var (types, (api, runtimeInitialize, assembly)) = source;
                if (!api) return;
                var unique = new SortedDictionary<string, ConstructedType>(StringComparer.Ordinal);
                foreach (var type in types)
                    if (type != null && !unique.ContainsKey(type.TypeName)) unique.Add(type.TypeName, type);
                if (unique.Count == 0) return;
                spc.AddSource("Strada.Generated.Constructors.g.cs",
                    SourceText.From(Generate(unique.Values.ToList(), runtimeInitialize, assembly), Encoding.UTF8));
            });
        }

        private static GenericNameSyntax? InvokedGenericName(InvocationExpressionSyntax invocation) => invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name as GenericNameSyntax,
            MemberBindingExpressionSyntax binding => binding.Name as GenericNameSyntax,
            GenericNameSyntax name => name,
            _ => null,
        };

        private static ConstructedType? Extract(GeneratorSyntaxContext context, System.Threading.CancellationToken cancellationToken)
        {
            if (context.SemanticModel.GetSymbolInfo(context.Node, cancellationToken).Symbol is not IMethodSymbol method)
                return null;
            if (!method.IsGenericMethod || method.TypeArguments.Length is < 1 or > 2)
                return null;
            var declaring = method.ContainingType?.OriginalDefinition;
            if (declaring == null || !RegistrationMethods.TryGetValue(MetadataName(declaring), out var names) ||
                Array.IndexOf(names, method.Name) < 0 && Array.IndexOf(names, method.Name + "`" + method.TypeArguments.Length) < 0)
                return null;

            return Describe(method.TypeArguments[method.TypeArguments.Length - 1], context.SemanticModel, context.Node.SpanStart);
        }

        /// <summary>The type and the parameter types of the constructor the container would call, or null to skip it.</summary>
        internal static ConstructedType? Describe(ITypeSymbol type, SemanticModel model, int position)
        {
            var compilation = model.Compilation;
            if (type is not INamedTypeSymbol symbol || symbol.TypeKind != TypeKind.Class)
                return null;
            if (symbol.IsAbstract || symbol.IsStatic || symbol.SpecialType != SpecialType.None)
                return null;
            for (INamedTypeSymbol? t = symbol; t != null; t = t.ContainingType)
            {
                // Generic, open or closed, anywhere up the chain; [Obsolete], whose error form
                // would not compile and whose warning form would be the generated file's; and a
                // file-local type, which no other file can name.
                if (t.Arity > 0 || IsMarked(t) || HasModifier(t, "file")) return null;
            }
            for (INamedTypeSymbol? t = symbol; t != null; t = t.BaseType)
            {
                // `new T()` does not set required members (CS9035), declared or inherited; an
                // [Experimental] or [Obsolete] base is a diagnostic too. And a partial class in
                // source, the type or a base, may be given another part by another generator
                // (abstract, a required member, a constructor that replaces the implicit one), so
                // what this generator sees is not what the compilation will hold.
                if (HasRequiredMembers(t) || IsMarked(t.OriginalDefinition) || HasModifier(t, "partial")) return null;
            }

            // The constructor's accessibility covers its type's and every containing type's: a
            // private or protected type anywhere up the chain, or another assembly's internal
            // type without InternalsVisibleTo, makes it unreachable from Strada.Generated.
            var assembly = compilation.Assembly;
            var constructor = StradaFactoryGenerator.SelectConstructor(symbol, out _, out _);
            if (constructor == null || constructor.IsVararg || IsMarked(constructor) || !compilation.IsSymbolAccessibleWithin(constructor, assembly))
                return null;
            var typeName = Name(symbol);
            if (!BindsTo(typeName, symbol, model, position))
                return null;

            var parameters = new string[constructor.Parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var parameterType = constructor.Parameters[i].Type;
                if (ContainsUnnameable(parameterType))
                    return null;
                if (!compilation.IsSymbolAccessibleWithin(parameterType, assembly) || ContainsMarked(parameterType))
                    return null;
                parameters[i] = Name(parameterType);
                if (!BindsTo(parameters[i], parameterType, model, position))
                    return null;
            }

            return new ConstructedType(typeName, parameters);
        }

        /// <summary>
        /// Whether <paramref name="name"/>, as the generated file writes it, names
        /// <paramref name="symbol"/> itself. Every emitted name is global::-qualified or a
        /// keyword, so where it is bound does not matter, and binding it here is binding it there:
        /// a type defined twice across references, one the consumer shadows with its own, or one
        /// reachable only through an extern alias, binds to something else or to nothing.
        /// </summary>
        private static bool BindsTo(string name, ITypeSymbol? symbol, SemanticModel model, int position)
        {
            if (symbol == null) return false;
            var bound = model.GetSpeculativeTypeInfo(position, SyntaxFactory.ParseTypeName(name), SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
            return bound != null && bound.TypeKind != TypeKind.Error && SymbolEqualityComparer.Default.Equals(bound, symbol);
        }

        /// <summary>
        /// Whether the names the file itself uses bind to the framework's own types: a consumer's
        /// System.Exception, or a global type named System, would otherwise take their place.
        /// </summary>
        private static bool FixedNamesBind(Compilation compilation, INamedTypeSymbol api, bool runtimeInitialize)
        {
            var tree = compilation.SyntaxTrees.FirstOrDefault();
            if (tree == null) return false;
            var model = compilation.GetSemanticModel(tree);
            // Each against the assembly that defines it: GetTypeByMetadataName would return the
            // consumer's own type of that name, which is what this check is to rule out.
            var corlib = compilation.ObjectType.ContainingAssembly;
            return BindsTo("global::System.Type", corlib.GetTypeByMetadataName("System.Type"), model, 0)
                && BindsTo("global::System.Exception", corlib.GetTypeByMetadataName("System.Exception"), model, 0)
                && BindsTo("global::System.Reflection.TargetInvocationException", corlib.GetTypeByMetadataName("System.Reflection.TargetInvocationException"), model, 0)
                && BindsTo("global::" + GeneratedConstructorsType, api, model, 0)
                && (!runtimeInitialize
                    || BindsTo("global::" + RuntimeInitializeOnLoadMethodAttribute, DefinedIn(compilation, UnityCoreModuleAssembly, RuntimeInitializeOnLoadMethodAttribute), model, 0)
                       && BindsTo("global::" + RuntimeInitializeLoadType, DefinedIn(compilation, UnityCoreModuleAssembly, RuntimeInitializeLoadType), model, 0));
        }

        /// <summary>The type <paramref name="metadataName"/> as <paramref name="assemblyName"/> defines it, whether that is this compilation or a reference; else null.</summary>
        private static INamedTypeSymbol? DefinedIn(Compilation compilation, string assemblyName, string metadataName)
        {
            if (compilation.AssemblyName == assemblyName)
                return compilation.Assembly.GetTypeByMetadataName(metadataName);
            foreach (var referenced in compilation.SourceModule.ReferencedAssemblySymbols)
                if (referenced.Identity.Name == assemblyName)
                    return referenced.GetTypeByMetadataName(metadataName);
            return null;
        }

        private static bool HasModifier(INamedTypeSymbol type, string modifier) =>
            type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax d && d.Modifiers.Any(m => m.ValueText == modifier));

        // IsRequired arrived in Roslyn 4.4; this generator builds against 4.3, so it is read by
        // reflection. The compiler that runs it in Unity is newer; one that lacks it cannot
        // compile C# 11 sources either. Roslyn hides [RequiredMember] from GetAttributes, so
        // the members themselves are asked, which covers source and metadata alike.
        private static readonly System.Reflection.PropertyInfo? PropertyIsRequired = typeof(IPropertySymbol).GetProperty("IsRequired");
        private static readonly System.Reflection.PropertyInfo? FieldIsRequired = typeof(IFieldSymbol).GetProperty("IsRequired");

        private static bool HasRequiredMembers(INamedTypeSymbol type)
        {
            foreach (var member in type.GetMembers())
            {
                var isRequired = member switch
                {
                    IPropertySymbol => PropertyIsRequired,
                    IFieldSymbol => FieldIsRequired,
                    _ => null,
                };
                if (isRequired != null && isRequired.GetValue(member) is true) return true;
            }
            return false;
        }

        /// <summary>The generated file's namespace, its own per assembly, so it collides with nothing the consumer or another assembly declares.</summary>
        private static string NamespaceOf(string assembly) => "StradaGeneratedConstructors_" + StradaFactoryGenerator.StableHash(assembly).ToString("x8");

        private static string Name(ITypeSymbol type) =>
            type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        private static string MetadataName(INamedTypeSymbol type)
        {
            var ns = type.ContainingNamespace;
            return ns == null || ns.IsGlobalNamespace ? type.MetadataName : ns.ToDisplayString() + "." + type.MetadataName;
        }

        // [Obsolete] (an error, or a warning in the generated file) and [Experimental] (an error).
        private static bool IsMarked(ISymbol symbol) =>
            symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is { } name && (name == ObsoleteAttribute || name == ExperimentalAttribute));

        // A type that typeof() cannot name in safe code, at any depth: dynamic (CS1962), a
        // pointer or function pointer (CS0214), a type parameter or an error type.
        private static bool ContainsUnnameable(ITypeSymbol type)
        {
            switch (type.TypeKind)
            {
                case TypeKind.Dynamic:
                case TypeKind.Error:
                case TypeKind.Pointer:
                case TypeKind.FunctionPointer:
                case TypeKind.TypeParameter:
                    return true;
            }
            return type switch
            {
                IArrayTypeSymbol array => ContainsUnnameable(array.ElementType),
                INamedTypeSymbol named => named.TypeArguments.Any(ContainsUnnameable) || (named.ContainingType != null && ContainsUnnameable(named.ContainingType)),
                _ => false,
            };
        }

        private static bool ContainsMarked(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    return ContainsMarked(array.ElementType);
                case INamedTypeSymbol named:
                    for (INamedTypeSymbol? t = named; t != null; t = t.ContainingType)
                        if (IsMarked(t.OriginalDefinition)) return true;
                    return named.TypeArguments.Any(ContainsMarked);
                default:
                    return false;
            }
        }

        private static string Generate(List<ConstructedType> types, bool runtimeInitialize, string assembly)
        {
            var sb = new StringBuilder();
            const string className = "Calls";

            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("// Strada DI Source Generator - constructor calls for plainly registered types");
            sb.AppendLine("#nullable disable");
            sb.AppendLine("#pragma warning disable CS0612, CS0618");
            sb.AppendLine();
            sb.AppendLine("namespace " + NamespaceOf(assembly));
            sb.AppendLine("{");
            sb.AppendLine("    internal static class " + className);
            sb.AppendLine("    {");
            sb.AppendLine("        private static bool _initialized;");
            sb.AppendLine();
            // Without the engine nothing runs it on load; every type then stays on reflection.
            if (runtimeInitialize)
                sb.AppendLine("        [global::UnityEngine.RuntimeInitializeOnLoadMethodAttribute(global::UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]");
            sb.AppendLine("        internal static void Initialize()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (_initialized) return;");
            sb.AppendLine("            _initialized = true;");
            for (int i = 0; i < types.Count; i++)
            {
                sb.Append("            global::Strada.Core.DI.GeneratedConstructors.Register(typeof(").Append(types[i].TypeName).Append("), New").Append(i);
                foreach (var parameter in types[i].Parameters)
                    sb.Append(", typeof(").Append(parameter).Append(')');
                sb.AppendLine(");");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        internal static void Reset()");
            sb.AppendLine("        {");
            sb.AppendLine("            _initialized = false;");
            foreach (var type in types)
                sb.AppendLine("            global::Strada.Core.DI.GeneratedConstructors.Clear(typeof(" + type.TypeName + "));");
            sb.AppendLine("        }");

            for (int i = 0; i < types.Count; i++)
            {
                var type = types[i];
                sb.AppendLine();
                sb.AppendLine("        private static object New" + i + "(object[] a)");
                sb.AppendLine("        {");
                for (int p = 0; p < type.Parameters.Length; p++)
                    // Explicitly typed: `var` binds to a consumer type named @var when there is one.
                    sb.AppendLine("            " + type.Parameters[p] + " p" + p + " = (" + type.Parameters[p] + ")a[" + p + "];");
                sb.Append("            try { return new ").Append(type.TypeName).Append('(');
                for (int p = 0; p < type.Parameters.Length; p++)
                    sb.Append(p == 0 ? "p0" : ", p" + p);
                sb.AppendLine("); }");
                sb.AppendLine("            catch (global::System.Exception e) { throw new global::System.Reflection.TargetInvocationException(e); }");
                sb.AppendLine("        }");
            }

            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>A type to construct and its constructor's parameter types, fully qualified; compared by value for the incremental cache.</summary>
        internal sealed class ConstructedType : IEquatable<ConstructedType>
        {
            public ConstructedType(string typeName, string[] parameters)
            {
                TypeName = typeName;
                Parameters = parameters;
            }

            public string TypeName { get; }
            public string[] Parameters { get; }

            public bool Equals(ConstructedType? other) =>
                other is not null && TypeName == other.TypeName && Parameters.SequenceEqual(other.Parameters, StringComparer.Ordinal);

            public override bool Equals(object? obj) => Equals(obj as ConstructedType);

            public override int GetHashCode() => TypeName.GetHashCode() ^ Parameters.Length;
        }
    }
}
