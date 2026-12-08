using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace ArniLite.Core
{
    /// <summary>
    /// Which addresses read_page may open. The model chooses the URL, so the
    /// page must be public: no other schemes or ports, and no address on the
    /// user's own computer or local network.
    /// </summary>
    public static class WebPagePolicy
    {
        public const int MaxRedirects = 3;

        /// <summary>Returns the URL to open, or null with the reason the model is told.</summary>
        public static Uri? Check(string url, out string reason)
        {
            reason = string.Empty;
            if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri))
            {
                reason = "Give a full http or https address.";
                return null;
            }

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                reason = "Only http and https pages can be read.";
                return null;
            }

            if (!uri.IsDefaultPort)
            {
                reason = "Only pages on the standard web ports can be read.";
                return null;
            }

            if (uri.UserInfo.Length > 0)
            {
                reason = "Addresses with a user name or password are not read.";
                return null;
            }

            if (uri.HostNameType == UriHostNameType.IPv4 || uri.HostNameType == UriHostNameType.IPv6)
            {
                if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var literal) && IsPrivate(literal))
                {
                    reason = LocalNetworkReason;
                    return null;
                }
            }
            else if (uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains(".") || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                reason = LocalNetworkReason;
                return null;
            }

            return uri;
        }

        public const string LocalNetworkReason = "Pages on this computer or the local network are not read.";

        /// <summary>True for loopback, private, link-local, shared, multicast and reserved addresses.</summary>
        public static bool IsPrivate(IPAddress address)
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (address.IsIPv4MappedToIPv6)
                {
                    return IsPrivate(address.MapToIPv4());
                }

                var v6 = address.GetAddressBytes();
                var unspecified = true;
                for (var i = 0; i < 15; i++)
                {
                    unspecified &= v6[i] == 0;
                }

                return IPAddress.IPv6Loopback.Equals(address)
                    || (unspecified && v6[15] == 0)
                    || (v6[0] & 0xFE) == 0xFC
                    || (v6[0] == 0xFE && (v6[1] & 0xC0) == 0x80)
                    || v6[0] == 0xFF;
            }

            var b = address.GetAddressBytes();
            if (b.Length != 4)
            {
                return true;
            }

            return b[0] == 0
                || b[0] == 10
                || b[0] == 127
                || (b[0] == 100 && (b[1] & 0xC0) == 64)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                || (b[0] == 198 && (b[1] & 0xFE) == 18)
                || b[0] >= 224;
        }
    }

    /// <summary>Plain text of an HTML page, for the model to read.</summary>
    public static class HtmlText
    {
        public const int MaxChars = 12000;

        private static readonly RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
        private static readonly Regex Title = new Regex("<title[^>]*>(?<title>.*?)</title>", Options);
        private static readonly Regex Hidden = new Regex("<(?<tag>script|style|noscript|svg|template|iframe|head|title)\\b[^>]*>.*?</\\k<tag>\\s*>|<!--.*?-->", Options);
        private static readonly Regex Chrome = new Regex("<(?<tag>nav|header|footer|aside|form)\\b[^>]*>.*?</\\k<tag>\\s*>", Options);
        private static readonly Regex Main = new Regex("<(?<tag>article|main)\\b[^>]*>(?<body>.*)</\\k<tag>\\s*>", Options);
        private static readonly Regex Block = new Regex("<(br|/p|/div|/ul|/ol|/tr|/h[1-6]|/section|/article|/blockquote|/pre)\\b[^>]*>", Options);
        private static readonly Regex Item = new Regex("<li\\b[^>]*>", Options);
        private static readonly Regex Tag = new Regex("<[^>]*>", Options);
        private static readonly Regex Spaces = new Regex("[ \\t\\f\\v\\u00A0]+", RegexOptions.CultureInvariant);
        private static readonly Regex Lines = new Regex("\\s*\\n\\s*(\\n\\s*)+", RegexOptions.CultureInvariant);

        public static string PageTitle(string html)
        {
            var match = Title.Match(html ?? string.Empty);
            return match.Success ? Clean(match.Groups["title"].Value).Replace("\n", " ") : string.Empty;
        }

        public static string Extract(string html)
        {
            var text = Hidden.Replace(html ?? string.Empty, " ");
            var main = Main.Match(text);
            if (main.Success && Clean(Tag.Replace(main.Groups["body"].Value, " ")).Length >= 200)
            {
                text = main.Groups["body"].Value;
            }

            text = Chrome.Replace(text, " ");
            text = Block.Replace(text, "\n");
            text = Item.Replace(text, "\n• ");
            text = Tag.Replace(text, " ");
            return Clean(text);
        }

        public static string Clip(string text, out bool truncated)
        {
            text = text ?? string.Empty;
            truncated = text.Length > MaxChars;
            return truncated ? text.Substring(0, MaxChars) : text;
        }

        private static string Clean(string text)
        {
            text = WebUtility.HtmlDecode(text).Replace("\r", string.Empty);
            text = Spaces.Replace(text, " ");
            text = Lines.Replace(text, "\n\n");
            var lines = text.Split('\n');
            var builder = new StringBuilder();
            foreach (var line in lines)
            {
                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(line.Trim());
            }

            return builder.ToString().Trim();
        }
    }
}
