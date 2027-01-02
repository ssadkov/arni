using System;
using System.Collections.Generic;
using System.IO;

namespace ArniLite.Core
{
    /// <summary>Files a link in an answer may open directly. Everything else, programs and macro documents included, is only shown in its folder.</summary>
    public static class OpenableFile
    {
        private static readonly HashSet<string> Documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".csv", ".log", ".json", ".xml", ".yml", ".yaml", ".pdf", ".rtf",
            ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp",
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff",
            ".mp3", ".wav", ".mp4", ".zip",
        };

        public static bool IsDocument(string path)
        {
            // Windows drops trailing dots and spaces, so "a.pdf " is judged by the name it really opens.
            return Documents.Contains(Path.GetExtension((path ?? string.Empty).TrimEnd('.', ' ')));
        }
    }
}
