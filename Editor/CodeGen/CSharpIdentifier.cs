using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Strada.Core.Editor.CodeGen
{
    /// <summary>
    /// The one place the editor tools decide whether a name can be written into generated C#:
    /// the class-name field of the Assets/Create templates, the module generator's namespace,
    /// the .asmdef step and the system registry all use it.
    /// </summary>
    /// <remarks>
    /// Each of those used to carry its own regex, and none of them rejected a reserved keyword,
    /// so <c>Game.class</c> or a class named <c>event</c> passed validation and produced a file
    /// that did not compile. No UnityEngine reference, so the dotnet tests compile it as is.
    /// </remarks>
    internal static class CSharpIdentifier
    {
        // C# reserved keywords (contextual keywords such as `var` or `async` are legal names).
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
            "checked", "class", "const", "continue", "decimal", "default", "delegate", "do",
            "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
            "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int",
            "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
            "object", "operator", "out", "override", "params", "private", "protected", "public",
            "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc",
            "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
            "volatile", "while"
        };

        private static readonly Regex Shape = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        // An identifier token not already escaped and not the tail of a longer word.
        private static readonly Regex Token = new Regex(@"(?<![@\w])[A-Za-z_]\w*", RegexOptions.Compiled);

        /// <summary>True for a C# reserved keyword (case-sensitive, as the language is).</summary>
        public static bool IsKeyword(string name) => name != null && Keywords.Contains(name);

        /// <summary>
        /// True when <paramref name="name"/> is a bare ASCII C# identifier that is not a keyword:
        /// safe to emit as a type name, a namespace segment or a file name.
        /// </summary>
        public static bool IsValid(string name) =>
            !string.IsNullOrEmpty(name) && Shape.IsMatch(name) && !IsKeyword(name);

        /// <summary>
        /// True when every dot-separated segment of <paramref name="ns"/> passes
        /// <see cref="IsValid"/>; <paramref name="badSegment"/> names the first one that fails.
        /// </summary>
        public static bool IsValidNamespace(string ns, out string badSegment)
        {
            badSegment = ns ?? string.Empty;
            if (string.IsNullOrEmpty(ns)) return false;

            foreach (var segment in ns.Split('.'))
            {
                if (!IsValid(segment))
                {
                    badSegment = segment;
                    return false;
                }
            }

            badSegment = null;
            return true;
        }

        /// <summary>
        /// Prefixes every keyword token of a type name with <c>@</c>, so a type that lives in a
        /// namespace such as <c>Game.@event</c> (reflection reports <c>Game.event</c>) can be
        /// named in generated source.
        /// </summary>
        public static string EscapeKeywords(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return typeName;
            return Token.Replace(typeName, m => IsKeyword(m.Value) ? "@" + m.Value : m.Value);
        }
    }
}
