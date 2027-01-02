using System.Globalization;
using System.Text;

namespace ArniLite.Core
{
    /// <summary>
    /// Text the user approves. Characters that are invisible or reorder the line are written as \uXXXX,
    /// so what is shown is exactly what will be run or saved.
    /// </summary>
    public static class ApprovalText
    {
        public static string Visible(string text)
        {
            text = text ?? string.Empty;
            StringBuilder builder = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var hidden = c != '\r' && c != '\n' && c != '\t'
                    && (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || c == '\u2028' || c == '\u2029');
                if (hidden && builder == null)
                {
                    builder = new StringBuilder(text, 0, i, text.Length + 16);
                }

                if (builder != null)
                {
                    if (hidden)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }
                }
            }

            return builder == null ? text : builder.ToString();
        }
    }
}
