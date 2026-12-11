using System.Text;

namespace ArniLite.Core
{
    public static class QuoteText
    {
        public static string Format(string selection)
        {
            var text = (selection ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (text.Length == 0)
            {
                return string.Empty;
            }

            var lines = text.Split('\n');
            var builder = new StringBuilder(text.Length + lines.Length * 2);
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append('\n');
                }

                builder.Append("> ").Append(lines[i]);
            }

            return builder.ToString();
        }
    }
}
