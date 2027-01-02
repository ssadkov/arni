using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ArniLite.Core
{
    public static class WorkspacePath
    {
        public static bool TryCombine(string root, string relative, out string fullPath, out string error)
        {
            fullPath = string.Empty;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(root))
            {
                error = "Choose a project folder first.";
                return false;
            }

            relative = (relative ?? string.Empty).Replace('/', '\\').Trim();
            if (relative.IndexOf(':') >= 0 || relative.IndexOf('|') >= 0)
            {
                error = "Drive paths and alternate data streams are rejected.";
                return false;
            }

            if (relative.StartsWith("\\\\", StringComparison.Ordinal) || relative.StartsWith("//", StringComparison.Ordinal))
            {
                error = "UNC paths are rejected.";
                return false;
            }

            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(root);
            }
            catch (Exception)
            {
                error = "The project folder path is invalid.";
                return false;
            }

            if (rootFull.StartsWith("\\\\", StringComparison.Ordinal))
            {
                error = "UNC projects are rejected.";
                return false;
            }

            if (Path.IsPathRooted(relative))
            {
                error = "Absolute paths are rejected.";
                return false;
            }

            string combined;
            try
            {
                combined = Path.GetFullPath(Path.Combine(rootFull, relative));
            }
            catch (Exception)
            {
                error = "The path is invalid.";
                return false;
            }

            var rootPrefix = rootFull.TrimEnd('\\') + "\\";
            if (!combined.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
                && !combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                error = "The path leaves the project folder.";
                return false;
            }

            var name = Path.GetFileName(combined.TrimEnd('\\'));
            if (IsReserved(name))
            {
                error = "Reserved Windows device names are rejected.";
                return false;
            }

            fullPath = combined;
            return true;
        }

        public static bool IsReserved(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return false;
            }

            var stem = fileName;
            var dot = stem.IndexOf('.');
            if (dot >= 0)
            {
                stem = stem.Substring(0, dot);
            }

            stem = stem.ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL")
            {
                return true;
            }

            if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)))
            {
                return stem[3] >= '1' && stem[3] <= '9';
            }

            return false;
        }
    }

    public static class SecretPaths
    {
        private static readonly HashSet<string> SecretFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", ".ssh", ".aws", ".gnupg" };
        private static readonly HashSet<string> BuildFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", ".vs", "dist", "packages" };
        private static readonly HashSet<string> SecretNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".env", ".npmrc", ".pypirc", ".netrc", "_netrc", ".git-credentials", "credentials.json", "client_secret.json",
            "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519",
        };
        private static readonly HashSet<string> SecretExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pem", ".key", ".pfx", ".p12", ".ppk", ".jks", ".keystore", ".kdbx", ".dpapi",
        };

        /// <summary>Hidden from lists and search: secrets and folders with generated files.</summary>
        public static bool IsExcluded(string relativePath)
        {
            return IsSecret(relativePath) || Parts(relativePath).Any(BuildFolders.Contains);
        }

        /// <summary>Never read for the model, even when it names the file directly.</summary>
        public static bool IsSecret(string relativePath)
        {
            var parts = Parts(relativePath);
            if (parts.Any(SecretFolders.Contains))
            {
                return true;
            }

            var name = parts.Length == 0 ? string.Empty : parts[parts.Length - 1];
            return SecretNames.Contains(name)
                || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
                || SecretExtensions.Contains(Path.GetExtension(name));
        }

        /// <summary>Git runs hooks and reads commands from its config, so nothing is written there even with approval.</summary>
        public static bool IsGitData(string relativePath)
        {
            return Parts(relativePath).Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase));
        }

        private static string[] Parts(string relativePath)
        {
            return (relativePath ?? string.Empty).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.TrimEnd('.', ' ')).ToArray();
        }
    }

    /// <summary>Junctions and symbolic links inside a project may point anywhere on the disk.</summary>
    public static class LinkedPath
    {
        /// <summary>True when the file, or a folder between it and the project root, is a link.</summary>
        public static bool IsLinked(string root, string full)
        {
            var current = full;
            while (current != null && current.Length > root.TrimEnd('\\').Length)
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return true;
                }

                current = Path.GetDirectoryName(current);
            }

            return false;
        }
    }
}
