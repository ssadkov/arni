using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using ArniLite.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArniLite.Api
{
    /// <summary>
    /// Nobody watches a scheduled run. After it has read project files, an address made up by the model could carry
    /// their text out, so from then on only addresses from the task itself or from search results are opened.
    /// </summary>
    public sealed class BackgroundPages
    {
        public const string Reason = "After reading project files, a background run opens only addresses from the task text or from web_search results.";

        private static readonly Regex Link = new Regex("https?://[^\\s<>\"'»)\\]]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly HashSet<string> _known = new HashSet<string>(StringComparer.Ordinal);
        private bool _readProject;

        public BackgroundPages(string task)
        {
            foreach (Match match in Link.Matches(task ?? string.Empty))
            {
                Add(match.Value.TrimEnd('.', ',', ';', ':', '!', '?'));
            }
        }

        public bool Allows(string tool, string argumentsJson)
        {
            if (tool != "read_page" || !_readProject)
            {
                return true;
            }

            return Uri.TryCreate((Text(argumentsJson, "url") ?? string.Empty).Trim(), UriKind.Absolute, out var uri) && _known.Contains(uri.AbsoluteUri);
        }

        public void Observe(string tool, string status, string contentJson)
        {
            if (BackgroundToolPolicy.IsProjectRead(tool) && tool != "read_skill")
            {
                _readProject = true;
            }

            if (tool != "web_search" || status != "completed")
            {
                return;
            }

            try
            {
                foreach (var url in JObject.Parse(contentJson ?? string.Empty).SelectTokens("$.result.results[*].url"))
                {
                    Add((string)url);
                }
            }
            catch (JsonException)
            {
            }
        }

        private void Add(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                _known.Add(uri.AbsoluteUri);
            }
        }

        private static string Text(string json, string name)
        {
            try
            {
                return (string)JObject.Parse(json ?? string.Empty)[name];
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
