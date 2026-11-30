using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class AutomationDeliveryTextTests
    {
        [Fact]
        public void SummaryKeepsTheTitleAndCutsAtThreeThousandCharacters()
        {
            var text = AutomationDeliveryText.Summary("Отчёт", "30.11.2026 09:00", new string('я', 4000));
            Assert.StartsWith("Отчёт\n30.11.2026 09:00\n\n", text);
            Assert.Equal(AutomationDeliveryText.MaxLength, text.Length);
        }
    }
}
