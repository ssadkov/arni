using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;

namespace ArniLite.Api
{
    public sealed class WebPage
    {
        public string Url { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public bool Truncated { get; set; }
    }

    /// <summary>A page read_page could not open; the message goes to the model.</summary>
    public sealed class WebPageException : Exception
    {
        public WebPageException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Reads one public web page as text. Every hop, redirects included, is
    /// checked by <see cref="WebPagePolicy"/> and by the addresses its host
    /// resolves to, so a page cannot lead the agent into the local network.
    /// No cookies or Arni credentials are sent.
    /// </summary>
    public sealed class WebPageClient
    {
        public const int MaxBytes = 2 * 1024 * 1024;

        private static readonly Regex MetaCharset = new Regex("<meta[^>]+charset\\s*=\\s*[\"']?(?<charset>[A-Za-z0-9_\\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly HttpClient _http;
        private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

        public WebPageClient()
            : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(30) }, (host, _) => Dns.GetHostAddressesAsync(host))
        {
        }

        /// <param name="http">Must not follow redirects itself.</param>
        public WebPageClient(HttpClient http, Func<string, CancellationToken, Task<IPAddress[]>> resolve)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        }

        public async Task<WebPage> ReadAsync(string url, CancellationToken cancellationToken)
        {
            var next = url;
            for (var hop = 0; hop <= WebPagePolicy.MaxRedirects; hop++)
            {
                var uri = WebPagePolicy.Check(next, out var reason) ?? throw new WebPageException(reason);
                await EnsurePublicAsync(uri, cancellationToken).ConfigureAwait(false);

                PinToPublicAddresses(uri);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0) ArniLite");
                request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9");
                request.Headers.AcceptLanguage.ParseAdd("ru,en;q=0.8");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status >= 300 && status < 400)
                {
                    var location = response.Headers.Location ?? throw new WebPageException("The page redirected without an address.");
                    next = (location.IsAbsoluteUri ? location : new Uri(uri, location)).ToString();
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new WebPageException("The page answered HTTP " + status + ".");
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "text/html";
                var html = mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
                if (!html && !mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    throw new WebPageException("This address is not a text page (" + mediaType + ").");
                }

                var bytes = await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
                var body = Decode(bytes, response.Content.Headers.ContentType);
                var text = HtmlText.Clip(html ? HtmlText.Extract(body) : body.Trim(), out var truncated);
                if (text.Length == 0)
                {
                    throw new WebPageException("The page has no readable text; it may need JavaScript.");
                }

                return new WebPage
                {
                    Url = uri.ToString(),
                    Title = html ? HtmlText.PageTitle(body) : string.Empty,
                    Text = text,
                    Truncated = truncated,
                };
            }

            throw new WebPageException("The page redirected too many times.");
        }

        /// <summary>
        /// The host is resolved once more when the connection opens and may then answer with a local address.
        /// This checks the address actually being connected to. Behind a proxy the proxy resolves the name.
        /// </summary>
        private static void PinToPublicAddresses(Uri uri)
        {
#pragma warning disable SYSLIB0014 // HttpClient on .NET Framework connects through this service point.
            var point = ServicePointManager.FindServicePoint(uri);
#pragma warning restore SYSLIB0014
            if (string.Equals(point.Address.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
            {
                point.BindIPEndPointDelegate = RefuseLocalAddress;
            }
        }

        private static IPEndPoint RefuseLocalAddress(ServicePoint point, IPEndPoint remote, int retryCount)
        {
            if (WebPagePolicy.IsPrivate(remote.Address))
            {
                throw new WebPageException(WebPagePolicy.LocalNetworkReason);
            }

            return null!;
        }

        private async Task EnsurePublicAsync(Uri uri, CancellationToken cancellationToken)
        {
            if (uri.HostNameType == UriHostNameType.IPv4 || uri.HostNameType == UriHostNameType.IPv6)
            {
                return;
            }

            IPAddress[] addresses;
            try
            {
                addresses = await _resolve(uri.DnsSafeHost, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                throw new WebPageException("The site address could not be found.");
            }

            if (addresses.Length == 0)
            {
                throw new WebPageException("The site address could not be found.");
            }

            foreach (var address in addresses)
            {
                if (WebPagePolicy.IsPrivate(address))
                {
                    throw new WebPageException(WebPagePolicy.LocalNetworkReason);
                }
            }
        }

        private static async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
        {
            using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            while (buffer.Length < MaxBytes)
            {
                var read = await stream.ReadAsync(chunk, 0, (int)Math.Min(chunk.Length, MaxBytes - buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }

        private static string Decode(byte[] bytes, MediaTypeHeaderValue? contentType)
        {
            var charset = contentType?.CharSet?.Trim('"', ' ');
            if (string.IsNullOrEmpty(charset))
            {
                var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
                var match = MetaCharset.Match(head);
                charset = match.Success ? match.Groups["charset"].Value : null;
            }

            Encoding encoding;
            try
            {
                encoding = string.IsNullOrEmpty(charset) ? new UTF8Encoding(false) : Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                encoding = new UTF8Encoding(false);
            }

            return encoding.GetString(bytes);
        }
    }
}
