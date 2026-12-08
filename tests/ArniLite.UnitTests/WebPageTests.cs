using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Api;
using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class WebPageTests
    {
        [Fact]
        public void PolicyOpensOnlyPublicWebAddresses()
        {
            var urls = new[]
            {
                "https://example.com/news",
                "http://example.com/a?b=1",
                "file:///C:/secret.txt",
                "ftp://example.com/",
                "https://example.com:8443/",
                "https://user:pass@example.com/",
                "http://localhost/",
                "http://router/",
                "http://printer.local/",
                "http://127.0.0.1/",
                "http://192.168.1.1/",
                "http://10.0.0.5/",
                "http://172.20.0.1/",
                "http://169.254.169.254/latest/meta-data",
                "http://[::1]/",
                "http://[fd00::1]/",
                "http://93.184.216.34/",
                "not a url",
            };
            var opened = urls.Where(url => WebPagePolicy.Check(url, out _) != null).ToArray();
            Assert.Equal(new[] { "https://example.com/news", "http://example.com/a?b=1", "http://93.184.216.34/" }, opened);
        }

        [Fact]
        public void ExtractsArticleTextWithoutScriptsAndChrome()
        {
            const string html = "<html><head><title>AI news &amp; more</title><style>p{}</style></head><body>"
                + "<nav>Home | About</nav><script>alert('x')</script>"
                + "<article><h1>New model</h1><p>First paragraph about the model, long enough to count as the main text of this page and keep it.</p>"
                + "<ul><li>One</li><li>Two</li></ul><p>Second&nbsp;paragraph with more words so the article clears the minimum length.</p></article>"
                + "<footer>Copyright</footer></body></html>";
            Assert.Equal("AI news & more", HtmlText.PageTitle(html));
            Assert.Equal(
                "New model\nFirst paragraph about the model, long enough to count as the main text of this page and keep it.\n\n• One\n• Two\nSecond paragraph with more words so the article clears the minimum length.",
                HtmlText.Extract(html));
        }

        [Fact]
        public async Task ReadsPageAndRefusesRedirectIntoLocalNetwork()
        {
            var handler = new PageHandler(new Dictionary<string, HttpResponseMessage>
            {
                ["https://news.example/a"] = Html("<title>A</title><p>Hello from the page.</p>"),
                ["https://news.example/moved"] = Redirect("http://192.168.0.1/admin"),
                ["https://news.example/pdf"] = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1 }) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf") } } },
                ["https://internal.example/"] = Html("<p>secret</p>"),
            });
            var client = new WebPageClient(new HttpClient(handler), (host, _) => Task.FromResult(new[] { host == "internal.example" ? IPAddress.Parse("10.1.2.3") : IPAddress.Parse("93.184.216.34") }));

            var page = await client.ReadAsync("https://news.example/a", CancellationToken.None);
            var refusals = new List<string>();
            foreach (var url in new[] { "https://news.example/moved", "https://news.example/pdf", "https://internal.example/" })
            {
                refusals.Add((await Assert.ThrowsAsync<WebPageException>(() => client.ReadAsync(url, CancellationToken.None))).Message);
            }

            Assert.Equal(("https://news.example/a", "A", "Hello from the page.", false), (page.Url, page.Title, page.Text, page.Truncated));
            Assert.Equal(new[] { WebPagePolicy.LocalNetworkReason, "This address is not a text page (application/pdf).", WebPagePolicy.LocalNetworkReason }, refusals);
            Assert.DoesNotContain("http://192.168.0.1/admin", handler.Requested);
            Assert.DoesNotContain("https://internal.example/", handler.Requested);
        }

        private static HttpResponseMessage Html(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };
        }

        private static HttpResponseMessage Redirect(string location)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(location);
            return response;
        }

        private sealed class PageHandler : HttpMessageHandler
        {
            private readonly Dictionary<string, HttpResponseMessage> _pages;

            public PageHandler(Dictionary<string, HttpResponseMessage> pages)
            {
                _pages = pages;
            }

            public List<string> Requested { get; } = new List<string>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri!.ToString();
                Requested.Add(url);
                return Task.FromResult(_pages.TryGetValue(url, out var response) ? response : new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }
    }
}
