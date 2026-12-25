using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ArniLite.Storage
{
    public sealed class ChatArchive
    {
        private readonly string _path;
        private readonly object _gate = new object();
        private readonly HashSet<string> _chats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ChatArchive(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            Load();
        }

        public IReadOnlyCollection<string> Chats
        {
            get { lock (_gate) return new List<string>(_chats); }
        }

        public IReadOnlyCollection<string> Projects
        {
            get { lock (_gate) return new List<string>(_projects); }
        }

        public bool IsChatArchived(string chatId)
        {
            if (string.IsNullOrEmpty(chatId)) return false;
            lock (_gate) return _chats.Contains(chatId);
        }

        public bool IsProjectArchived(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return false;
            lock (_gate) return _projects.Contains(Normalize(projectPath));
        }

        public void ArchiveChat(string chatId)
        {
            if (string.IsNullOrEmpty(chatId)) return;
            lock (_gate)
            {
                if (_chats.Add(chatId)) Save();
            }
        }

        public void UnarchiveChat(string chatId)
        {
            if (string.IsNullOrEmpty(chatId)) return;
            lock (_gate)
            {
                if (_chats.Remove(chatId)) Save();
            }
        }

        public void ArchiveProject(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return;
            lock (_gate)
            {
                if (_projects.Add(Normalize(projectPath))) Save();
            }
        }

        public void UnarchiveProject(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return;
            lock (_gate)
            {
                if (_projects.Remove(Normalize(projectPath))) Save();
            }
        }

        private void Load()
        {
            if (!File.Exists(_path)) return;
            try
            {
                var data = JsonConvert.DeserializeObject<ArchiveFile>(File.ReadAllText(_path));
                if (data == null) return;
                if (data.Chats != null)
                {
                    foreach (var id in data.Chats)
                    {
                        if (!string.IsNullOrWhiteSpace(id)) _chats.Add(id.Trim());
                    }
                }

                if (data.Projects != null)
                {
                    foreach (var path in data.Projects)
                    {
                        if (!string.IsNullOrWhiteSpace(path)) _projects.Add(Normalize(path));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
            }
        }

        private void Save()
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var data = new ArchiveFile
            {
                Chats = new List<string>(_chats),
                Projects = new List<string>(_projects),
            };
            data.Chats.Sort(StringComparer.OrdinalIgnoreCase);
            data.Projects.Sort(StringComparer.OrdinalIgnoreCase);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(data, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }

        private static string Normalize(string path)
        {
            return path.Trim().TrimEnd('\\', '/');
        }

        private sealed class ArchiveFile
        {
            public List<string> Chats { get; set; } = new List<string>();
            public List<string> Projects { get; set; } = new List<string>();
        }
    }
}
