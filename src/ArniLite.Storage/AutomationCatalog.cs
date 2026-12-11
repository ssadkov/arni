using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace ArniLite.Storage
{
    public sealed class StoredAutomation
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Prompt { get; set; } = string.Empty;
        public string Interval { get; set; } = "manual";
        public int Hour { get; set; } = 9;
        public int Minute { get; set; }
        public int Day { get; set; } = 1;
        public string Folder { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public string TimeZoneId { get; set; } = string.Empty;
        public string Delivery { get; set; } = "arni";
        public bool Enabled { get; set; } = true;
        public bool Paused { get; set; }
        public string NextRunAt { get; set; } = string.Empty;
        public List<StoredAutomationRun> Runs { get; set; } = new List<StoredAutomationRun>();
    }

    public sealed class StoredAutomationRun
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Trigger { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public string StartedAt { get; set; } = string.Empty;
        public string CompletedAt { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public string DeliveryStatus { get; set; } = string.Empty;
        public string DeliveryError { get; set; } = string.Empty;
        public string DeliveryText { get; set; } = string.Empty;
        public string DeliveryPath { get; set; } = string.Empty;
        public string BindingId { get; set; } = string.Empty;
        public string DeliveryRetryAt { get; set; } = string.Empty;
        public string ChatId { get; set; } = string.Empty;
    }

    public sealed class AutomationCatalog
    {
        private readonly string _path;
        public List<StoredAutomation> Items { get; } = new List<StoredAutomation>();

        public AutomationCatalog(string path)
        {
            _path = path ?? string.Empty;
            if (_path.Length > 0)
            {
                Load();
            }
        }

        public static AutomationCatalog Empty()
        {
            return new AutomationCatalog(string.Empty);
        }

        public static AutomationCatalog InDataDirectory()
        {
            return new AutomationCatalog(Path.Combine(AppPaths.DataDirectory, "automations.json"));
        }

        /// <summary>The account file under dataDirectory/automations. The legacy shared file is moved to the first account that opens it.</summary>
        public static AutomationCatalog ForAccount(string dataDirectory, string accountId)
        {
            if (string.IsNullOrWhiteSpace(dataDirectory))
            {
                throw new ArgumentException("A data directory is required.", nameof(dataDirectory));
            }

            if (string.IsNullOrWhiteSpace(accountId))
            {
                throw new ArgumentException("An account id is required.", nameof(accountId));
            }

            var folder = Path.Combine(dataDirectory, "automations");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, SafeFileName(accountId) + ".json");
            var legacy = Path.Combine(dataDirectory, "automations.json");
            if (!File.Exists(path) && File.Exists(legacy))
            {
                File.Move(legacy, path);
            }

            return new AutomationCatalog(path);
        }

        public static string SafeFileName(string accountId)
        {
            var id = accountId ?? string.Empty;
            var plain = id.Length > 0 && id.Length <= 80;
            for (var i = 0; plain && i < id.Length; i++)
            {
                var c = id[i];
                plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            }

            if (plain)
            {
                return id;
            }

            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(id));
                var text = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    text.Append(b.ToString("x2"));
                }

                return text.ToString();
            }
        }

        public void Save()
        {
            if (_path.Length == 0)
            {
                return;
            }

            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonConvert.SerializeObject(Items, Formatting.Indented);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, json);
            if (File.Exists(_path))
            {
                File.Replace(temporary, _path, null);
            }
            else
            {
                File.Move(temporary, _path);
            }
        }

        private void Load()
        {
            if (!File.Exists(_path))
            {
                return;
            }

            try
            {
                var loaded = JsonConvert.DeserializeObject<List<StoredAutomation>>(File.ReadAllText(_path));
                if (loaded == null)
                {
                    return;
                }

                var changed = false;
                foreach (var item in loaded)
                {
                    if (item == null || string.IsNullOrEmpty(item.Id))
                    {
                        continue;
                    }

                    item.Runs ??= new List<StoredAutomationRun>();
                    foreach (var run in item.Runs)
                    {
                        if (run != null && run.Status == "running")
                        {
                            run.Status = "failed";
                            run.Error = "Interrupted by app shutdown";
                            run.CompletedAt = DateTime.UtcNow.ToString("o");
                            changed = true;
                        }
                    }

                    Items.Add(item);
                }

                if (changed)
                {
                    Save();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
            }
        }
    }
}
