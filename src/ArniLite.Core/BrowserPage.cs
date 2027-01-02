using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ArniLite.Core
{
    public sealed class BrowserPage
    {
        private BrowserPage(bool ok, string error, string tab, int snapshot, string url, string tree, bool truncated)
        {
            Ok = ok;
            Error = error ?? string.Empty;
            Tab = tab ?? string.Empty;
            Snapshot = snapshot;
            Url = url ?? string.Empty;
            Tree = tree ?? string.Empty;
            Truncated = truncated;
        }

        public bool Ok { get; }
        public string Error { get; }
        public string Tab { get; }
        public int Snapshot { get; }
        public string Url { get; }
        public string Tree { get; }
        public bool Truncated { get; }

        public static BrowserPage Fail(string error) => new BrowserPage(false, error, string.Empty, 0, string.Empty, string.Empty, false);

        public static BrowserPage Ready(string tab, int snapshot, string url, string tree, bool truncated)
        {
            return new BrowserPage(true, string.Empty, tab, snapshot, url, tree, truncated);
        }
    }

    public interface IBrowserPages
    {
        Task<BrowserPage> OpenAsync(string url, CancellationToken cancellationToken);

        Task<BrowserPage> ReadAsync(string tab, CancellationToken cancellationToken);

        Task<BrowserTarget> DescribeAsync(string tab, int snapshot, string reference, CancellationToken cancellationToken);

        Task<BrowserPage> ClickAsync(string tab, int snapshot, string reference, CancellationToken cancellationToken);

        Task<BrowserTypeResult> TypeAsync(string tab, int snapshot, string reference, string text, CancellationToken cancellationToken);
    }

    public sealed class BrowserTarget
    {
        private BrowserTarget(bool ok, string error, string role, string name, string url, bool expanded, bool editable, bool sensitive, bool inspected)
        {
            Ok = ok;
            Error = error ?? string.Empty;
            Role = role ?? string.Empty;
            Name = name ?? string.Empty;
            Url = url ?? string.Empty;
            Expanded = expanded;
            Editable = editable;
            Sensitive = sensitive;
            Inspected = inspected;
        }

        public bool Ok { get; }
        public string Error { get; }
        public string Role { get; }
        public string Name { get; }
        public string Url { get; }
        public bool Expanded { get; }
        public bool Editable { get; }
        public bool Sensitive { get; }
        public bool Inspected { get; }

        public static BrowserTarget Fail(string error) => new BrowserTarget(false, error, string.Empty, string.Empty, string.Empty, false, false, false, false);

        public static BrowserTarget Ready(string role, string name, string url, bool expanded, bool editable, bool sensitive, bool inspected)
        {
            return new BrowserTarget(true, string.Empty, role, name, url, expanded, editable, sensitive, inspected);
        }
    }

    public sealed class BrowserTypeResult
    {
        private BrowserTypeResult(bool ok, string error, string typed, string actual, BrowserPage page)
        {
            Ok = ok;
            Error = error ?? string.Empty;
            Typed = typed ?? string.Empty;
            Actual = actual ?? string.Empty;
            Page = page;
        }

        public bool Ok { get; }
        public string Error { get; }
        public string Typed { get; }
        public string Actual { get; }
        public BrowserPage Page { get; }

        public static BrowserTypeResult Fail(string error) => new BrowserTypeResult(false, error, string.Empty, string.Empty, null);

        public static BrowserTypeResult Mismatch(string typed, string actual, BrowserPage page) => new BrowserTypeResult(false, "mismatch", typed, actual, page);

        public static BrowserTypeResult Done(string actual, BrowserPage page) => new BrowserTypeResult(true, string.Empty, string.Empty, actual, page);
    }

    public static class BrowserAction
    {
        public const string SensitiveField = "Ask the person to type this in the browser window.";
        public const string StaleRef = "Read the page again. That ref is from an old snapshot.";

        public static bool NeedsPrompt(bool typing, string role, bool expanded, bool turnConfirmed)
        {
            if (!typing && !SafeClick(role, expanded))
            {
                return true;
            }

            return !turnConfirmed;
        }

        public static bool SafeClick(string role, bool expanded)
        {
            if (Commits(role))
            {
                return false;
            }

            var name = (role ?? string.Empty).Trim().ToLowerInvariant();
            if (name == "checkbox" || name == "radio" || name == "combobox" || name == "listbox" || name == "option" || name == "tab" || name == "switch")
            {
                return true;
            }

            return expanded;
        }

        private static readonly Regex SensitiveName = new Regex(
            "парол|password|passphrase|passcode|\\b(otp|2fa|cvv|cvc|pin|iban|ssn)\\b|\\bпин\\b|пин-?код|код из (смс|sms|письма)|(one[- ]time|verification|security) code|(номер|срок).{0,12}карт|card (number|expir)|seed phrase|recovery phrase|private key|secret key|api[- ]?key|приватн\\w* ключ|секретн\\w* ключ",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>A field the person fills in: by its type, by what the site calls it for autofill, or by its visible label.</summary>
        public static bool IsSensitive(string type, string autocomplete, string label = "")
        {
            if (SensitiveName.IsMatch(label ?? string.Empty))
            {
                return true;
            }

            if (string.Equals((type ?? string.Empty).Trim(), "password", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var tokens = (autocomplete ?? string.Empty).Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] == "one-time-code" || tokens[i] == "current-password" || tokens[i] == "new-password" || tokens[i].StartsWith("cc-", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool ValuesMatch(string typed, string actual)
        {
            if (Fold(typed) == Fold(actual))
            {
                return true;
            }

            var typedDigits = Digits(typed);
            var actualDigits = Digits(actual);
            return typedDigits.Length > 0 && typedDigits == actualDigits && MaskPunctuation(typed);
        }

        private static bool Commits(string role)
        {
            var name = (role ?? string.Empty).Trim().ToLowerInvariant();
            return name == "button" || name == "link" || name == "menuitem" || name == "menuitemcheckbox" || name == "menuitemradio";
        }

        private static string Fold(string value)
        {
            var text = (value ?? string.Empty).Trim();
            var builder = new StringBuilder();
            var space = false;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    space = builder.Length > 0;
                    continue;
                }

                if (space)
                {
                    builder.Append(' ');
                    space = false;
                }

                builder.Append(text[i]);
            }

            return builder.ToString();
        }

        private static string Digits(string value)
        {
            var builder = new StringBuilder();
            var text = value ?? string.Empty;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsDigit(text[i]))
                {
                    builder.Append(text[i]);
                }
            }

            return builder.ToString();
        }

        private static bool MaskPunctuation(string value)
        {
            var text = value ?? string.Empty;
            var digit = false;
            for (var i = 0; i < text.Length; i++)
            {
                var character = text[i];
                if (char.IsDigit(character))
                {
                    digit = true;
                    continue;
                }

                if (char.IsWhiteSpace(character) || character == '-' || character == '(' || character == ')' || character == '+' || character == '.')
                {
                    continue;
                }

                return false;
            }

            return digit;
        }
    }

    public static class BrowserAddress
    {
        public static Uri Check(string url, out string reason)
        {
            reason = string.Empty;
            var text = (url ?? string.Empty).Trim();
            if (text.Length == 0 || text.Length > 2000 || !Uri.TryCreate(text, UriKind.Absolute, out var uri))
            {
                reason = "Give a full http or https address.";
                return null;
            }

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                reason = "Only http and https pages can be opened.";
                return null;
            }

            if (uri.UserInfo.Length > 0)
            {
                reason = "Addresses with a user name or password are not opened.";
                return null;
            }

            if (uri.Host.Length == 0)
            {
                reason = "Give a full http or https address.";
                return null;
            }

            return uri;
        }

        /// <summary>Scheme, host and port: what one confirmation covers.</summary>
        public static string Origin(string url)
        {
            return Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out var uri) && uri.Host.Length > 0
                ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
                : string.Empty;
        }

        /// <summary>This computer or the local network by name or literal address. Other names are not resolved here.</summary>
        public static bool IsLocal(string url)
        {
            if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            {
                return false;
            }

            var host = uri.DnsSafeHost.TrimEnd('.');
            if (IPAddress.TryParse(host, out var address))
            {
                return WebPagePolicy.IsPrivate(address);
            }

            return host.IndexOf('.') < 0
                || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Scheme, host, port and path. The query and fragment stay out of the journal.</summary>
        public static string ForLog(Uri uri)
        {
            if (uri == null)
            {
                return string.Empty;
            }

            return uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped);
        }
    }

    public sealed class AxElement
    {
        public string Role { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public int BackendNodeId { get; set; }
        public bool Interactive { get; set; }
        public bool Expanded { get; set; }
    }

    public sealed class AxBinding
    {
        public string Ref { get; set; } = string.Empty;
        public int BackendNodeId { get; set; }
        public string Role { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Expanded { get; set; }
    }

    public static class AxSnapshot
    {
        public static string Format(IList<AxElement> nodes, int limit, out bool truncated, out IList<AxBinding> bindings)
        {
            truncated = false;
            bindings = new List<AxBinding>();
            if (nodes == null || nodes.Count == 0 || limit < 1)
            {
                return string.Empty;
            }

            var lines = new List<string>();
            var ordered = new List<AxElement>();
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] != null && nodes[i].Interactive)
                {
                    ordered.Add(nodes[i]);
                }
            }

            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] != null && !nodes[i].Interactive && HasText(nodes[i]))
                {
                    ordered.Add(nodes[i]);
                }
            }

            var builder = new StringBuilder();
            for (var i = 0; i < ordered.Count; i++)
            {
                var reference = "e" + (bindings.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var line = Line(reference, ordered[i]);
                var extra = builder.Length == 0 ? line.Length : line.Length + 1;
                if (builder.Length > 0 && builder.Length + extra > limit)
                {
                    truncated = true;
                    break;
                }

                if (builder.Length == 0 && line.Length > limit)
                {
                    line = line.Substring(0, limit);
                    truncated = true;
                }

                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(line);
                bindings.Add(new AxBinding
                {
                    Ref = reference,
                    BackendNodeId = ordered[i].BackendNodeId,
                    Role = ordered[i].Role ?? string.Empty,
                    Name = ordered[i].Name ?? string.Empty,
                    Expanded = ordered[i].Expanded,
                });
                if (truncated)
                {
                    break;
                }
            }

            return builder.ToString();
        }

        private static bool HasText(AxElement node)
        {
            return !string.IsNullOrWhiteSpace(node.Name) || !string.IsNullOrWhiteSpace(node.Value);
        }

        private static string Line(string reference, AxElement node)
        {
            var builder = new StringBuilder();
            builder.Append(reference).Append(' ').Append(OneLine(node.Role));
            var name = OneLine(node.Name);
            if (name.Length > 0)
            {
                builder.Append(" \"").Append(name).Append('"');
            }

            var value = OneLine(node.Value);
            if (value.Length > 0)
            {
                builder.Append(" value=\"").Append(value).Append('"');
            }

            return builder.ToString();
        }

        private static string OneLine(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ").Trim();
        }
    }

    /// <summary>Counts identical snapshots for one turn and tab. The third one, with no different snapshot between them, stops the turn.</summary>
    public sealed class SnapshotStall
    {
        private readonly Dictionary<string, Count> _counts = new Dictionary<string, Count>(StringComparer.Ordinal);

        public bool Observe(string turnId, string tab, string tree)
        {
            var key = (turnId ?? string.Empty) + "\n" + (tab ?? string.Empty);
            var text = tree ?? string.Empty;
            if (!_counts.TryGetValue(key, out var count) || count.Tree != text)
            {
                _counts[key] = new Count { Tree = text, Times = 1 };
                return false;
            }

            count.Times++;
            return count.Times >= 3;
        }

        public void Act(string turnId, string tab)
        {
            _counts.Remove((turnId ?? string.Empty) + "\n" + (tab ?? string.Empty));
        }

        private sealed class Count
        {
            public string Tree = string.Empty;
            public int Times;
        }
    }

    public static class BrowserJournal
    {
        public static string Entry(string action, string url)
        {
            return "{\"schema_version\":1,\"status\":\"completed\",\"result\":{\"action\":\""
                + SideEffectGuard.Escape(action)
                + "\",\"url\":\""
                + SideEffectGuard.Escape(url)
                + "\"}}";
        }
    }
}
