using System;
using System.Text;
using System.Text.RegularExpressions;
using Gdterm.KeePass.Models;

namespace Gdterm.ApplicationServices
{
    public static class AutoTypeSequence
    {
        public static string Build(KeePassEntry entry, string customSequence = null)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            string template = customSequence ?? entry.AutoTypeSequence;
            if (string.IsNullOrEmpty(template))
                template = string.Equals(entry.Protocol, "RDP", StringComparison.OrdinalIgnoreCase)
                    ? "{USERNAME}{TAB}{PASSWORD}{ENTER}" : "{USERNAME}{ENTER}{PASSWORD}{ENTER}";
            return Regex.Replace(template, @"\{(?:USERNAME|PASSWORD)\}", match => Escape(
                match.Value == "{USERNAME}" ? entry.Username : entry.Password));
        }

        private static string Escape(string value)
        {
            var result = new StringBuilder();
            foreach (char character in value ?? "")
            {
                if (character == '{') result.Append("{{}");
                else if (character == '}') result.Append("{}}");
                else if ("+^%~()[]".IndexOf(character) >= 0) result.Append('{').Append(character).Append('}');
                else if (character == '\r') result.Append("{ENTER}");
                else if (character == '\n') result.Append("{ENTER}");
                else if (character == '\t') result.Append("{TAB}");
                else result.Append(character);
            }
            return result.ToString();
        }
    }
}
