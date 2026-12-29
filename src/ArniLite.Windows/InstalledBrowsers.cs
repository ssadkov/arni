using System;
using System.Collections.Generic;
using System.IO;
using ArniLite.Core;
using Microsoft.Win32;

namespace ArniLite.Windows
{
    public static class InstalledBrowsers
    {
        public static IList<BrowserInstall> Find()
        {
            var found = new List<BrowserInstall>();
            var edge = Locate("msedge.exe", "Microsoft\\Edge\\Application\\msedge.exe");
            if (edge != null)
            {
                found.Add(new BrowserInstall(BrowserInstall.Edge, edge));
            }

            var chrome = Locate("chrome.exe", "Google\\Chrome\\Application\\chrome.exe");
            if (chrome != null)
            {
                found.Add(new BrowserInstall(BrowserInstall.Chrome, chrome));
            }

            return found;
        }

        private static string Locate(string exeName, string relative)
        {
            var registered = FromAppPaths(exeName);
            if (registered != null)
            {
                return registered;
            }

            foreach (var root in ProgramRoots())
            {
                var candidate = Path.Combine(root, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), relative);
            return File.Exists(local) ? local : null;
        }

        private static string FromAppPaths(string exeName)
        {
            var hives = new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser };
            var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };
            foreach (var hive in hives)
            {
                foreach (var view in views)
                {
                    try
                    {
                        using (var root = RegistryKey.OpenBaseKey(hive, view))
                        using (var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName))
                        {
                            if (key == null)
                            {
                                continue;
                            }

                            var direct = Clean(key.GetValue(null) as string);
                            if (File.Exists(direct))
                            {
                                return direct;
                            }

                            var folder = Clean(key.GetValue("Path") as string);
                            if (folder.Length > 0)
                            {
                                var combined = Path.Combine(folder, exeName);
                                if (File.Exists(combined))
                                {
                                    return combined;
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is ArgumentException)
                    {
                    }
                }
            }

            return null;
        }

        private static IEnumerable<string> ProgramRoots()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Add(seen, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Add(seen, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            Add(seen, Environment.GetEnvironmentVariable("ProgramW6432"));
            Add(seen, Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
            return seen;
        }

        private static void Add(HashSet<string> seen, string path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                seen.Add(path.Trim());
            }
        }

        private static string Clean(string path)
        {
            return (path ?? string.Empty).Trim().Trim('"');
        }
    }

    public static class DebuggingPolicy
    {
        public static int? RemoteDebuggingAllowed(string kind)
        {
            var subkey = BrowserInstall.Normalize(kind) == BrowserInstall.Chrome
                ? @"SOFTWARE\Policies\Google\Chrome"
                : @"SOFTWARE\Policies\Microsoft\Edge";
            int? allowed = null;
            var hives = new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser };
            var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };
            foreach (var hive in hives)
            {
                foreach (var view in views)
                {
                    var value = ReadDword(hive, view, subkey, "RemoteDebuggingAllowed");
                    if (value == 0)
                    {
                        return 0;
                    }

                    if (value.HasValue)
                    {
                        allowed = value;
                    }
                }
            }

            return allowed;
        }

        private static int? ReadDword(RegistryHive hive, RegistryView view, string subkey, string name)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var key = root.OpenSubKey(subkey))
                {
                    var value = key?.GetValue(name);
                    if (value is int number)
                    {
                        return number;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is ArgumentException)
            {
            }

            return null;
        }
    }
}
