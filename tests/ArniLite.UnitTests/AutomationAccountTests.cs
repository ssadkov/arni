using System;
using System.IO;
using System.Text;
using ArniLite.Api;
using ArniLite.Storage;
using Xunit;

namespace ArniLite.UnitTests
{
    public class AutomationAccountTests
    {
        [Fact]
        public void LegacyListMovesToTheFirstAccountOnly()
        {
            var root = Path.Combine(Path.GetTempPath(), "arni-automations-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "automations.json"), "[{\"Id\":\"a1\",\"Name\":\"Первая\",\"Prompt\":\"один\",\"Interval\":\"manual\",\"Runs\":[]}]");
                var first = AutomationCatalog.ForAccount(root, "user-a");
                var second = AutomationCatalog.ForAccount(root, "user-b");
                Assert.Equal("Первая", Assert.Single(first.Items).Name);
                Assert.Empty(second.Items);
                Assert.False(File.Exists(Path.Combine(root, "automations.json")));
                Assert.True(File.Exists(Path.Combine(root, "automations", "user-a.json")));
                second.Items.Add(new StoredAutomation { Id = "b1", Name = "Вторая", Prompt = "два" });
                second.Save();
                Assert.Equal("Первая", Assert.Single(AutomationCatalog.ForAccount(root, "user-a").Items).Name);
                Assert.Equal("Вторая", Assert.Single(AutomationCatalog.ForAccount(root, "user-b").Items).Name);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void AccountFileNameStaysInsideTheFolder()
        {
            var name = AutomationCatalog.SafeFileName("../user");
            Assert.DoesNotContain(".", name);
            Assert.DoesNotContain("/", name);
            Assert.DoesNotContain("\\", name);
            Assert.Equal("user-a", AutomationCatalog.SafeFileName("user-a"));
        }

        [Fact]
        public void SessionTokenCarriesTheAccountId()
        {
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"userId\":\"user-a\",\"email\":\"a@example.com\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Assert.Equal("user-a", SessionIdentity.UserId("eyJhbGciOiJIUzI1NiJ9." + payload + ".sig"));
            Assert.Equal(string.Empty, SessionIdentity.UserId("not-a-token"));
            Assert.Equal(string.Empty, SessionIdentity.UserId(string.Empty));
        }
    }
}
