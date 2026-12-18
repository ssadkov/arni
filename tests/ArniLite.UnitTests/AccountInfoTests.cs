using System;
using System.Globalization;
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
    public class AccountInfoTests
    {
        [Theory]
        [InlineData("null")]
        [InlineData("false")]
        [InlineData("\"legacy\"")]
        public void FreeAccountWithoutBudgetStillShowsIdentityAndLimits(string budget)
        {
            var account = AccountInfo.Parse("{\"user\":{\"email\":\"user@example.com\",\"plan\":\"FREE\",\"budget\":" + budget
                + ",\"freeSteps\":{\"remaining\":102,\"limit\":150,\"resetsAt\":\"2026-11-12T00:00:00.000Z\"}}}");
            Assert.Equal("user@example.com", account.Email);
            Assert.Equal("Бесплатный аккаунт", account.AccountType);
            Assert.False(account.HasBudget);
            Assert.Contains("Бесплатные шаги: 102 из 150", account.LimitLines);
            Assert.Contains("Бесплатные шаги обновятся", account.ResetInfo);
        }

        [Fact]
        public void PaidAccountShowsBalanceAndBothRemainingWindows()
        {
            var account = AccountInfo.Parse("{\"user\":{\"email\":\"user@example.com\",\"plan\":\"PRO\",\"budget\":{\"enabled\":true,\"expired\":false,"
                + "\"balanceMicros\":1250000,\"validUntil\":\"2026-12-01T00:00:00Z\","
                + "\"fiveHour\":{\"remainingMicros\":500000,\"requestLimit\":10,\"requests\":3},"
                + "\"weekly\":{\"remainingMicros\":1000000,\"requestLimit\":50,\"requests\":49}},\"freeSteps\":null}}");
            Assert.Equal("Доступ по бюджету", account.AccountType);
            Assert.Equal(new[] { "Баланс: $1.25", "5 часов: осталось $0.50 · 7 из 10 запросов", "7 дней: осталось $1.00 · 1 из 50 запросов" }, account.LimitLines);
            Assert.Contains("01.12.2026", account.ResetInfo);
        }

        [Fact]
        public void DecimalServerRateIsReadUnderRussianCulture()
        {
            var previousCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
                var account = AccountInfo.Parse("{\"user\":{\"budget\":{\"enabled\":true,\"balanceMicros\":1960700,"
                    + "\"bonus\":{\"balanceMicros\":15000000,\"grantedMicros\":15000000,\"expiresAt\":\"2099-12-14T18:59:59Z\"}},"
                    + "\"billingRates\":{\"RUB\":82.1911}}}");
                Assert.Equal("Основной баланс: ≈ 161,15 ₽", account.BalanceText);
                var total = 1394.02m.ToString("N2", StringCatalog.Culture);
                var bonus = 1232.87m.ToString("N2", StringCatalog.Culture);
                Assert.Equal($"≈ {total} ₽*", account.ChipText);
                Assert.StartsWith($"* Из этой суммы ≈ {bonus} ₽ доступны только для DeepSeek V4.1 Flash.", account.ChipTooltip);
                Assert.StartsWith($"≈ {bonus} ₽ из ≈ {bonus} ₽", account.BonusSummary);
            }
            finally { CultureInfo.CurrentCulture = previousCulture; }
        }

        [Fact]
        public void UsesServerExchangeRateAndDoesNotInventMissingLimits()
        {
            var account = AccountInfo.Parse("{\"user\":{\"email\":\"user@example.com\",\"plan\":\"PRO\",\"budget\":{\"balanceMicros\":2000000},\"billingRates\":{\"RUB\":100}}}");
            Assert.Contains("200", account.LimitLines.Single());
            Assert.Contains("₽", account.LimitLines.Single());
            var missing = AccountInfo.Parse("{\"user\":{\"email\":\"user@example.com\",\"budget\":null,\"freeSteps\":null}}");
            Assert.Equal(new[] { "Данные о лимитах не предоставлены" }, missing.LimitLines);
            Assert.Throws<FormatException>(() => AccountInfo.Parse("{\"user\":null}"));
        }

        [Theory]
        [InlineData(true, "2000-12-14T18:59:59Z", "Срок действия истёк")]
        [InlineData(false, "2099-12-14T18:59:59Z", "Бонус приостановлен")]
        public void UnavailableBonusShowsItsStatusWithoutAdvertisingTheModel(bool enabled, string expiresAt, string status)
        {
            var account = AccountInfo.Parse("{\"user\":{\"budget\":{\"enabled\":" + (enabled ? "true" : "false")
                + ",\"bonus\":{\"balanceMicros\":15000000,\"grantedMicros\":15000000,\"expiresAt\":\"" + expiresAt
                + "\",\"models\":[\"deepseek/deepseek-v4.1-flash-1017\"],\"fiveHour\":{\"remainingMicros\":5000000}}}}}");
            Assert.True(account.HasBonus);
            Assert.Equal(status, account.BonusSummary);
            Assert.Empty(account.BonusLimits);
            Assert.False(account.HasBonusFor("deepseek/deepseek-v4.1-flash-1017"));
            Assert.Equal("$0.00", account.ChipText);
            Assert.DoesNotContain("DeepSeek", account.ChipTooltip);
        }

        [Fact]
        public async Task CatalogExcludesRefusedFreeEndpointsButKeepsOtherModels()
        {
            const string body = "{\"data\":[{\"id\":\"thinkingmachines/inkling:free\"},{\"id\":\"thinkingmachines/inkling-2-small:free\"},{\"id\":\"thinkingmachines/inkling-2-small\"},{\"id\":\"another/model:free\"}]}";
            using var http = new HttpClient(new JsonHandler(body));
            var models = await new ArniApiClient(http).ListModelsAsync("fake-token", CancellationToken.None);
            Assert.Equal(new[] { "another/model:free", "thinkingmachines/inkling-2-small" }, models.Select(model => model.Id));
            Assert.Equal("Провайдер отклонил эту модель для Arni. Выберите другую модель.",
                ApiErrorText.ForUser("thinkingmachines/inkling-2-small:free is only available on agentic harnesses."));
        }

        [Fact]
        public void ActiveTariffPlanPopulatesPercentCardsAndChip()
        {
            var account = AccountInfo.Parse("{\"user\":{\"email\":\"mail@sheremetev.info\",\"authProvider\":\"google\",\"plansOpen\":true,"
                + "\"tariffPlan\":{\"id\":\"entry\",\"title\":\"Старт\",\"active\":true,\"paidUntil\":\"2099-01-17T00:00:00Z\","
                + "\"periodEndsAt\":\"2099-01-17T00:00:00Z\",\"periodLeftMicros\":1000000,\"periodGrantedMicros\":1000000,"
                + "\"amazonLeftMicros\":500000,\"amazonGrantedMicros\":500000},"
                + "\"budget\":{\"enabled\":true,\"expired\":false,\"balanceMicros\":0,\"limitsEnabled\":true,"
                + "\"fiveHour\":{\"usedMicros\":0,\"limitMicros\":500000,\"requests\":0,\"requestLimit\":50,\"resetsAt\":null},"
                + "\"weekly\":{\"usedMicros\":0,\"limitMicros\":1500000,\"requests\":0,\"requestLimit\":200,\"resetsAt\":null}},"
                + "\"freeSteps\":{\"remaining\":150,\"limit\":150}}}");
            Assert.True(account.HasActiveTariffPlan);
            Assert.True(account.ShowTopUp);
            Assert.Equal("Старт · осталось 100%", account.ChipText);
            Assert.Equal("Тариф «Старт»", account.PlanHeaderTitle);
            Assert.Equal(100, account.PeriodRemainingPercent);
            Assert.Equal("100%", account.PeriodRemainingPercentText);
            Assert.True(account.HasAmazonBonus);
            Assert.Equal(100, account.AmazonRemainingPercent);
            Assert.Equal("100%", account.AmazonValueText);
            Assert.Equal(2, account.PlanWindows.Count);
            Assert.Equal("Бесплатные шаги: 150 из 150", account.FooterStepsText);
        }

        [Fact]
        public void TighterShortWindowAppearsInTariffChipAndPlansOpenHidesTopUpWhenNoPlan()
        {
            var tighter = AccountInfo.Parse("{\"user\":{\"email\":\"u@example.com\",\"plansOpen\":true,"
                + "\"tariffPlan\":{\"id\":\"entry\",\"title\":\"Старт\",\"active\":true,\"paidUntil\":\"2099-01-17T00:00:00Z\","
                + "\"periodEndsAt\":\"2099-01-17T00:00:00Z\",\"periodLeftMicros\":800000,\"periodGrantedMicros\":1000000,"
                + "\"amazonLeftMicros\":0,\"amazonGrantedMicros\":500000},"
                + "\"budget\":{\"enabled\":true,\"expired\":false,\"balanceMicros\":0,\"limitsEnabled\":true,"
                + "\"fiveHour\":{\"usedMicros\":410000,\"limitMicros\":500000,\"requests\":10,\"requestLimit\":50,\"resetsAt\":\"2099-01-01T12:00:00Z\"},"
                + "\"weekly\":{\"usedMicros\":410000,\"limitMicros\":1500000,\"requests\":10,\"requestLimit\":200,\"resetsAt\":\"2099-01-05T12:00:00Z\"}}}}");
            Assert.Equal("Старт · осталось 80% (5 ч: 18%)", tighter.ChipText);
            Assert.False(tighter.HasAmazonBonus);

            var noPlan = AccountInfo.Parse("{\"user\":{\"email\":\"u@example.com\",\"plansOpen\":true,\"tariffPlan\":null,\"budget\":null}}");
            Assert.False(noPlan.HasActiveTariffPlan);
            Assert.False(noPlan.ShowTopUp);
        }

        private sealed class JsonHandler : HttpMessageHandler
        {
            private readonly string _body;
            public JsonHandler(string body) { _body = body; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_body, Encoding.UTF8, "application/json") });
        }
    }
}
