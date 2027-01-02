using ArniLite.Api;
using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class BackgroundPagesTests
    {
        private static string Page(string url) => "{\"url\":\"" + url + "\"}";

        [Fact]
        public void AfterReadingFilesOnlyKnownAddressesOpen()
        {
            var pages = new BackgroundPages("Сверь цены с https://shop.example/prices. Итог запиши.");
            Assert.True(pages.Allows("read_page", Page("https://anything.example/")));

            pages.Observe("read_file", "completed", "{}");
            Assert.True(pages.Allows("read_page", Page("https://shop.example/prices")));
            Assert.False(pages.Allows("read_page", Page("https://shop.example/prices?d=secret")));
            Assert.False(pages.Allows("read_page", Page("https://evil.example/?d=secret")));
            Assert.False(pages.Allows("read_page", "not json"));
            Assert.True(pages.Allows("web_search", "{\"query\":\"x\"}"));

            pages.Observe("web_search", "completed", "{\"result\":{\"results\":[{\"url\":\"https://news.example/a\"}]}}");
            Assert.True(pages.Allows("read_page", Page("https://news.example/a")));
        }

        [Theory]
        [InlineData("report.pdf", true)]
        [InlineData("report.PDF ", true)]
        [InlineData("setup.exe", false)]
        [InlineData("report.pdf.lnk", false)]
        [InlineData("run.bat.", false)]
        [InlineData("macro.xlsm", false)]
        [InlineData("page.html", false)]
        public void OnlyDocumentsOpenFromLinks(string name, bool opens) => Assert.Equal(opens, OpenableFile.IsDocument(name));
    }
}
