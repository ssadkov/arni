using System;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ArniLite.Api
{
    public static class SessionIdentity
    {
        public static string UserId(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return string.Empty;
            }

            var parts = token.Split('.');
            if (parts.Length < 2 || parts[1].Length == 0)
            {
                return string.Empty;
            }

            try
            {
                var json = Encoding.UTF8.GetString(Decode(parts[1]));
                var userId = (string)JObject.Parse(json)["userId"];
                return string.IsNullOrWhiteSpace(userId) ? string.Empty : userId.Trim();
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is Newtonsoft.Json.JsonException || ex is DecoderFallbackException)
            {
                return string.Empty;
            }
        }

        private static byte[] Decode(string segment)
        {
            var text = segment.Replace('-', '+').Replace('_', '/');
            switch (text.Length % 4)
            {
                case 2: text += "=="; break;
                case 3: text += "="; break;
            }

            return Convert.FromBase64String(text);
        }
    }
}
