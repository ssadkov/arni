using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ArniLite.Storage
{
    public sealed class SidebarStore
    {
        public const string SortRecent = "recent";
        public const string SortName = "name";

        private readonly string _path;
        private readonly object _gate = new object();
        private readonly Dictionary<string, string> _chatTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _projectNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _projectSort = SortRecent;

        public SidebarStore(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            Load();
        }

        public string ProjectSort
        {
            get { lock (_gate) return _projectSort; }
        }

        public void SetProjectSort(string sort)
        {
            var normalized = NormalizeSort(sort);
            lock (_gate)
            {
                if (string.Equals(_projectSort, normalized, StringComparison.Ordinal)) return;
                _projectSort = normalized;
                Save();
            }
        }

        public string ChatTitle(string chatId)
        {
            if (string.IsNullOrEmpty(chatId)) return string.Empty;
            lock (_gate)
            {
                string title;
                return _chatTitles.TryGetValue(chatId, out title) ? title : string.Empty;
            }
        }

        public void SetChatTitle(string chatId, string title)
        {
            if (string.IsNullOrEmpty(chatId)) return;
            var clean = CleanTitle(title);
            lock (_gate)
            {
                if (clean.Length == 0) _chatTitles.Remove(chatId);
                else _chatTitles[chatId] = clean;
                Save();
            }
        }

        public string ProjectName(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return string.Empty;
            lock (_gate)
            {
                string title;
                return _projectNames.TryGetValue(NormalizePath(projectPath), out title) ? title : string.Empty;
            }
        }

        public void SetProjectName(string projectPath, string title)
        {
            if (string.IsNullOrEmpty(projectPath)) return;
            var key = NormalizePath(projectPath);
            var clean = CleanTitle(title);
            lock (_gate)
            {
                if (clean.Length == 0) _projectNames.Remove(key);
                else _projectNames[key] = clean;
                Save();
            }
        }

        public static string NormalizeSort(string sort)
        {
            return string.Equals(sort, SortName, StringComparison.OrdinalIgnoreCase) ? SortName : SortRecent;
        }

        private void Load()
        {
            if (!File.Exists(_path)) return;
            try
            {
                var data = JsonConvert.DeserializeObject<SidebarFile>(File.ReadAllText(_path));
                if (data == null) return;
                _projectSort = NormalizeSort(data.ProjectSort);
                CopyMap(data.ChatTitles, _chatTitles, false);
                CopyMap(data.ProjectNames, _projectNames, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
            }
        }

        private void Save()
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var data = new SidebarFile
            {
                ProjectSort = _projectSort,
                ChatTitles = new Dictionary<string, string>(_chatTitles, StringComparer.OrdinalIgnoreCase),
                ProjectNames = new Dictionary<string, string>(_projectNames, StringComparer.OrdinalIgnoreCase),
            };
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(data, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }

        private static void CopyMap(Dictionary<string, string> source, Dictionary<string, string> target, bool paths)
        {
            if (source == null) return;
            foreach (var pair in source)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                var title = CleanTitle(pair.Value);
                if (title.Length == 0) continue;
                target[paths ? NormalizePath(pair.Key) : pair.Key.Trim()] = title;
            }
        }

        private static string CleanTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            var clean = title.Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length > 80 ? clean.Substring(0, 80) : clean;
        }

        private static string NormalizePath(string path)
        {
            return path.Trim().TrimEnd('\\', '/');
        }

        private sealed class SidebarFile
        {
            public string ProjectSort { get; set; } = SortRecent;
            public Dictionary<string, string> ChatTitles { get; set; } = new Dictionary<string, string>();
            public Dictionary<string, string> ProjectNames { get; set; } = new Dictionary<string, string>();
        }
    }
}
