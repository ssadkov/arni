using System;

namespace ArniLite.Core
{
    /// <summary>
    /// Accepts HTTPS Telegram deep links used to bind a personal chat to the bot.
    /// </summary>
    public static class TelegramLink
    {
        public static void EnsureSafe(string uri)
        {
            if (!TryValidate(uri, out var error))
            {
                throw new AuthLinkException(error ?? "Telegram link is invalid.");
            }
        }

        public static bool TryValidate(string uri, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            {
                error = "Telegram link is invalid.";
                return false;
            }

            if (!string.IsNullOrEmpty(parsed.UserInfo))
            {
                error = "Telegram link host is not allowed.";
                return false;
            }

            if (parsed.Scheme.Equals("tg", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (parsed.Scheme != Uri.UriSchemeHttps)
            {
                error = "Telegram link must use HTTPS.";
                return false;
            }

            if (!HostAllowed(parsed.Host))
            {
                error = "Telegram link host is not allowed.";
                return false;
            }

            return true;
        }

        private static bool HostAllowed(string host)
        {
            return host.Equals("t.me", StringComparison.OrdinalIgnoreCase)
                || host.Equals("telegram.me", StringComparison.OrdinalIgnoreCase)
                || host.Equals("telegram.dog", StringComparison.OrdinalIgnoreCase);
        }
    }
}
