using System.Text;

namespace Strada.Core.Editor.CodeGen
{
    /// <summary>
    /// JSON string escaping for the files the editor tools write by hand (.asmdef files and the
    /// headless builders' result files). No UnityEngine reference, so the dotnet tests compile
    /// it as is.
    /// </summary>
    internal static class JsonText
    {
        /// <summary>
        /// Escapes <paramref name="value"/> for the inside of a JSON string literal: quote,
        /// backslash and every control character, so neither a name nor an exception message
        /// can break out of the string or leave the file unparsable.
        /// </summary>
        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";

            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }

        /// <summary><paramref name="value"/> as a quoted JSON string; null becomes "".</summary>
        public static string Quote(string value) => "\"" + Escape(value) + "\"";
    }
}
