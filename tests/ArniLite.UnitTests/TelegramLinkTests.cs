using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class TelegramLinkTests
    {
        [Fact]
        public void AllowsTelegramHostsAndScheme()
        {
            Assert.True(TelegramLink.TryValidate("https://t.me/arni_bot?start=abc123", out _));
            Assert.True(TelegramLink.TryValidate("https://telegram.me/arni_bot?start=abc123", out _));
            Assert.True(TelegramLink.TryValidate("https://telegram.dog/arni_bot?start=abc123", out _));
            Assert.True(TelegramLink.TryValidate("tg://resolve?domain=arni_bot&start=abc123", out _));
        }

        [Fact]
        public void RejectsOtherHostsAndSchemes()
        {
            Assert.False(TelegramLink.TryValidate("https://evil.example/arni_bot", out _));
            Assert.False(TelegramLink.TryValidate("http://t.me/arni_bot", out _));
            Assert.False(TelegramLink.TryValidate("javascript:alert(1)", out _));
            Assert.False(TelegramLink.TryValidate("https://chat.arnion.kz/", out _));
        }
    }
}
