using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class QuoteTextTests
    {
        [Fact]
        public void FormatsEachLineAsMarkdownQuote()
        {
            Assert.Equal("> one\n> two", QuoteText.Format("one\r\ntwo\n"));
        }

        [Fact]
        public void ReturnsEmptyForBlankSelection()
        {
            Assert.Equal(string.Empty, QuoteText.Format("  \n "));
        }
    }
}
