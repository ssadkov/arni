using System;
using System.IO;
using System.Text;

namespace ArniLite.Core
{
    public static class AutomationResultFile
    {
        public static string Write(string folder, string name, string text, DateTime stamp)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                throw new ArgumentException("Folder is required.", nameof(folder));
            }

            var directory = folder.Trim();
            if (!Directory.Exists(directory))
            {
                throw new DirectoryNotFoundException(directory);
            }

            var fileName = Sanitize(name) + "-" + stamp.ToString("yyyyMMdd-HHmmss") + ".txt";
            var path = Path.Combine(directory, fileName);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text ?? string.Empty, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temporary, path);
            return path;
        }

        public static string Sanitize(string name)
        {
            var value = (name ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return "arni";
            }

            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] < 32)
                {
                    chars[i] = '-';
                }
            }

            value = new string(chars).Trim(' ', '.', '-');
            while (value.Contains("--"))
            {
                value = value.Replace("--", "-");
            }

            if (value.Length == 0)
            {
                return "arni";
            }

            return value.Length <= 48 ? value : value.Substring(0, 48).Trim(' ', '.', '-');
        }
    }
}
