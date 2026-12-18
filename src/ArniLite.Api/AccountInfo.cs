using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using ArniLite.Core;

namespace ArniLite.Api
{
    public sealed class AccountInfo
    {
        private readonly HashSet<string> _bonusModels = new HashSet<string>(StringComparer.Ordinal);
        private string _source = string.Empty;
        public string Email { get; private set; } = string.Empty;
        public string AuthProvider { get; private set; } = string.Empty;
        public string Plan { get; private set; } = string.Empty;
        public string AccountType { get; private set; } = string.Empty;
        public string Summary => string.Join(" · ", LimitLines);
        public IList<string> LimitLines { get; } = new List<string>();
        public string ResetInfo { get; private set; } = string.Empty;
        public bool HasBudget { get; private set; }
        public string ChipText { get; private set; } = string.Empty;
        public string ChipTooltip { get; private set; } = string.Empty;
        public string BalanceText { get; private set; } = string.Empty;
        public string BonusSummary { get; private set; } = string.Empty;
        public IList<string> BonusLimits { get; } = new List<string>();
        public bool HasBonus => BonusSummary.Length > 0;
        public bool HasActiveTariffPlan { get; private set; }
        public bool ShowLegacySummary => !HasActiveTariffPlan;
        public bool ShowTopUp { get; private set; } = true;
        public string PlanHeaderTitle { get; private set; } = string.Empty;
        public string PlanUntilShort { get; private set; } = string.Empty;
        public bool HasPlanUntilShort => PlanUntilShort.Length > 0;
        public int PeriodRemainingPercent { get; private set; }
        public string PeriodRemainingPercentText => $"{PeriodRemainingPercent}%";
        public string PeriodLevel { get; private set; } = "ok";
        public string PeriodMeta { get; private set; } = string.Empty;
        public bool HasPeriodMeta => PeriodMeta.Length > 0;
        public string ExtraBalanceText { get; private set; } = string.Empty;
        public bool HasExtraBalance => ExtraBalanceText.Length > 0;
        public bool HasAmazonBonus { get; private set; }
        public bool ShowAmazonBar { get; private set; }
        public int AmazonRemainingPercent { get; private set; }
        public string AmazonValueText { get; private set; } = string.Empty;
        public string AmazonLevel { get; private set; } = "bonus";
        public IList<AccountWindowRow> PlanWindows { get; } = new List<AccountWindowRow>();
        public bool HasPlanWindows => PlanWindows.Count > 0;
        public string FooterStepsText { get; private set; } = string.Empty;
        public bool HasFooterSteps => FooterStepsText.Length > 0;
        public string PaidAccessWarning { get; private set; } = string.Empty;
        public bool HasPaidAccessWarning => PaidAccessWarning.Length > 0;
        public IList<string> PanelLines { get; } = new List<string>();
        public IList<AccountWindowRow> Windows { get; } = new List<AccountWindowRow>();
        public AccountInfo Relocalize() => Parse(_source);
        public bool HasBonusFor(string modelId) => _bonusModels.Contains(modelId);

        public static AccountInfo Parse(string body)
        {
            var root = JObject.Parse(body);
            var user = root["user"] as JObject;
            if (user == null) throw new FormatException(StringCatalog.Get("InvalidAccount"));
            var budget = user["budget"] as JObject;
            var free = user["freeSteps"] as JObject;
            var tariffPlan = user["tariffPlan"] as JObject;
            var plansOpen = (bool?)user["plansOpen"] == true;
            var rates = user["billingRates"] as JObject ?? root["billingRates"] as JObject;
            var info = new AccountInfo
            {
                _source = body,
                Email = Text(user["email"]),
                AuthProvider = Text(user["authProvider"]) switch
                {
                    "yandex" => "yandex",
                    "google" => "google",
                    "vk" => "vk",
                    _ => string.Empty,
                },
                Plan = Text(user["plan"]),
                HasBudget = budget != null,
            };
            info.AccountType = budget != null ? StringCatalog.Get("BudgetAccess")
                : info.Plan == "FREE" ? StringCatalog.Get("FreeAccount") : StringCatalog.Get("PlanFormat", info.Plan.Length > 0 ? info.Plan : StringCatalog.Get("NotSpecified"));
            if (budget != null)
            {
                var balance = Number(budget["balanceMicros"]);
                if (balance.HasValue) info.LimitLines.Add(StringCatalog.Get("BalanceFormat", Money(balance.Value, rates)));
                AddWindow(info.LimitLines, StringCatalog.Get("FiveHours"), budget["fiveHour"] as JObject, rates);
                AddWindow(info.LimitLines, StringCatalog.Get("SevenDays"), budget["weekly"] as JObject, rates);
                if ((bool?)budget["expired"] == true) info.LimitLines.Add(StringCatalog.Get("PaidExpired"));
                else if ((bool?)budget["enabled"] == false) info.LimitLines.Add(StringCatalog.Get("PaidPaused"));
                else if (TryDate(budget["validUntil"], out var until)) info.ResetInfo = StringCatalog.Get("PaidUntil", until.ToLocalTime().ToString("d", StringCatalog.Culture));
            }

            var remaining = Number(free?["remaining"]);
            var limit = Number(free?["limit"]);
            if (remaining.HasValue && limit.HasValue)
            {
                info.LimitLines.Add(StringCatalog.Get("FreeStepsFormat", remaining.Value, limit.Value));
                if (TryDate(free?["resetsAt"], out var resets))
                {
                    if (info.ResetInfo.Length > 0) info.ResetInfo += "\n";
                    info.ResetInfo += StringCatalog.Get("FreeResetFormat", resets.ToLocalTime().ToString("g", StringCatalog.Culture));
                }
            }
            if (info.LimitLines.Count == 0) info.LimitLines.Add(StringCatalog.Get("NoLimits"));
            FillPanel(info, budget, free, tariffPlan, plansOpen, rates);
            return info;
        }

        private long FillBonus(JObject bonus, bool enabled, JObject? rates)
        {
            var balance = Number(bonus["balanceMicros"]);
            var granted = Number(bonus["grantedMicros"]);
            if (!balance.HasValue || !granted.HasValue || !TryDate(bonus["expiresAt"], out var expiresAt)) return 0;
            if ((bool?)bonus["expired"] == true || expiresAt <= DateTimeOffset.UtcNow)
            {
                BonusSummary = StringCatalog.Get("DeepSeekBonusExpired");
                return 0;
            }
            if (!enabled)
            {
                BonusSummary = StringCatalog.Get("DeepSeekBonusPaused");
                return 0;
            }

            BonusSummary = StringCatalog.Get("DeepSeekBonusBalance", Money(balance.Value, rates), Money(granted.Value, rates),
                expiresAt.ToLocalTime().ToString("g", StringCatalog.Culture));
            AddBonusLimit("DeepSeekBonusFiveHours", bonus["fiveHour"] as JObject, balance.Value, rates);
            AddBonusLimit("DeepSeekBonusWeek", bonus["weekly"] as JObject, balance.Value, rates);
            if (balance.Value > 0 && bonus["models"] is JArray models)
            {
                foreach (var model in models)
                {
                    var id = Text(model);
                    if (id.Length > 0) _bonusModels.Add(id);
                }
            }
            return Math.Max(0, balance.Value);
        }

        private void AddBonusLimit(string resource, JObject? window, long balance, JObject? rates)
        {
            var remaining = Number(window?["remainingMicros"]);
            if (remaining.HasValue)
                BonusLimits.Add(StringCatalog.Get(resource, Money(Math.Min(balance, remaining.Value), rates)));
        }

        private static void FillPanel(AccountInfo info, JObject? budget, JObject? free, JObject? tariffPlan, bool plansOpen, JObject? rates)
        {
            var mainBalance = 0L;
            var active = false;
            var limitsEnabled = (bool?)budget?["limitsEnabled"] != false;
            if (budget != null)
            {
                var balance = Math.Max(0, Number(budget["balanceMicros"]) ?? 0);
                active = (bool?)budget["enabled"] == true && (bool?)budget["expired"] != true;
                mainBalance = active ? balance : 0;
            }

            var activePlan = IsActiveTariffPlan(tariffPlan) ? tariffPlan : null;
            info.HasActiveTariffPlan = activePlan != null;
            info.ShowTopUp = !plansOpen || activePlan != null;

            var bonusBalance = budget?["bonus"] is JObject bonus
                ? info.FillBonus(bonus, (bool?)budget["enabled"] == true, rates)
                : 0;

            var stepsRemaining = Number(free?["remaining"]);
            var stepsLimit = Number(free?["limit"]);

            if (activePlan != null)
            {
                var planTitle = Text(activePlan["title"]);
                if (planTitle.Length == 0) planTitle = info.Plan;
                info.PlanHeaderTitle = StringCatalog.Get("AccountPlanHeader", planTitle);
                if (TryDate(activePlan["paidUntil"], out var paidUntil))
                {
                    info.PlanUntilShort = StringCatalog.Get("AccountPlanUntilShort", paidUntil.ToLocalTime().ToString("d MMM yyyy", StringCatalog.Culture));
                }

                var periodLeft = Math.Max(0L, Number(activePlan["periodLeftMicros"]) ?? 0);
                var periodGranted = Math.Max(0L, Number(activePlan["periodGrantedMicros"]) ?? 0);
                var periodPct = RemainingPercent(periodLeft, periodGranted);
                info.PeriodRemainingPercent = periodPct;
                info.PeriodLevel = periodPct <= 0 ? "exhausted" : periodPct <= 20 ? "warning" : "ok";
                if (TryDate(activePlan["periodEndsAt"], out var periodEndsAt))
                {
                    info.PeriodMeta = StringCatalog.Get("AccountPlanRenewsAt", periodEndsAt.ToLocalTime().ToString("d MMMM yyyy", StringCatalog.Culture));
                }
                if (active && mainBalance > 0)
                {
                    info.ExtraBalanceText = StringCatalog.Get("AccountExtraTopUp", Money(mainBalance, rates));
                }

                var amazonLeft = Math.Max(0L, Number(activePlan["amazonLeftMicros"]) ?? 0);
                var amazonGranted = Math.Max(0L, Number(activePlan["amazonGrantedMicros"]) ?? 0);
                if (amazonLeft > 0)
                {
                    info.HasAmazonBonus = true;
                    if (amazonGranted > 0)
                    {
                        var amazonPct = RemainingPercent(amazonLeft, amazonGranted);
                        info.ShowAmazonBar = true;
                        info.AmazonRemainingPercent = amazonPct;
                        info.AmazonValueText = $"{amazonPct}%";
                        info.AmazonLevel = amazonPct <= 0 ? "exhausted" : amazonPct <= 20 ? "warning" : "bonus";
                    }
                    else
                    {
                        info.ShowAmazonBar = false;
                        info.AmazonValueText = Money(amazonLeft, rates);
                    }
                }

                if (budget != null && limitsEnabled)
                {
                    AddPlanWindowRow(info, StringCatalog.Get("FiveHours"), budget["fiveHour"] as JObject);
                    AddPlanWindowRow(info, StringCatalog.Get("AccountWindowWeek"), budget["weekly"] as JObject);
                }
                if (budget != null && ((bool?)budget["expired"] == true || (bool?)budget["enabled"] != true))
                {
                    var state = (bool?)budget["expired"] == true ? StringCatalog.Get("AccountAccessExpired") : StringCatalog.Get("AccountAccessPaused");
                    info.PaidAccessWarning = StringCatalog.Get("AccountPaidAccess", state);
                }
                if (stepsRemaining.HasValue && stepsLimit.HasValue)
                {
                    info.FooterStepsText = StringCatalog.Get("AccountSteps", stepsRemaining.Value, stepsLimit.Value);
                }

                var available = mainBalance + periodLeft;
                var limitKind = 0;
                JObject? limitingWindow = null;
                if (limitsEnabled && budget != null)
                {
                    if (ConsiderPlanWindow(budget["fiveHour"] as JObject, 1, ref available, ref limitKind))
                        limitingWindow = budget["fiveHour"] as JObject;
                    if (ConsiderPlanWindow(budget["weekly"] as JObject, 2, ref available, ref limitKind))
                        limitingWindow = budget["weekly"] as JObject;
                }

                if (bonusBalance > 0)
                {
                    info.ChipText = Money(mainBalance + bonusBalance, rates) + "*";
                    info.ChipTooltip = StringCatalog.Get("AccountBonusTooltip", Money(bonusBalance, rates)) + "\n"
                        + (info.Email.Length > 0 ? info.Email : StringCatalog.Get("AccountArni"));
                }
                else
                {
                    var limitShort = limitKind == 1 ? StringCatalog.Get("AccountShortFiveHours")
                        : limitKind == 2 ? StringCatalog.Get("AccountShortWeek")
                        : string.Empty;
                    var winPct = limitingWindow != null ? WindowRemainingPercent(limitingWindow) : (int?)null;
                    info.ChipText = StringCatalog.Get("AccountChipPlan", planTitle, periodPct)
                        + (limitShort.Length > 0 && winPct.HasValue && winPct.Value < periodPct ? $" ({limitShort}: {winPct.Value}%)" : string.Empty);
                    var headerTip = StringCatalog.Get("AccountPlanTooltip", planTitle, periodPct);
                    info.ChipTooltip = info.Email.Length > 0 ? headerTip + "\n" + info.Email : headerTip;
                }
                return;
            }

            var availableLegacy = mainBalance;
            var legacyLimitKind = 0;
            if (active && budget != null && limitsEnabled)
            {
                ConsiderWindow(budget["fiveHour"] as JObject, 1, ref availableLegacy, ref legacyLimitKind);
                ConsiderWindow(budget["weekly"] as JObject, 2, ref availableLegacy, ref legacyLimitKind);
            }

            if (tariffPlan != null)
            {
                var planTitle = Text(tariffPlan["title"]);
                if (planTitle.Length == 0) planTitle = info.Plan;
                var endedText = TryDate(tariffPlan["paidUntil"], out var ended)
                    ? " " + ended.ToLocalTime().ToString("d MMMM yyyy", StringCatalog.Culture)
                    : string.Empty;
                info.BalanceText = StringCatalog.Get("AccountPlanExpiredHeader", planTitle, endedText);
                if (mainBalance > 0)
                {
                    info.PanelLines.Add(StringCatalog.Get("AccountBalance", Money(mainBalance, rates)));
                }
            }
            else
            {
                info.BalanceText = StringCatalog.Get(info.HasBonus ? "AccountMainBalance" : "AccountBalance", Money(mainBalance, rates));
            }
            if (budget != null && TryDate(budget["validUntil"], out var until))
            {
                info.PanelLines.Add(until.UtcDateTime.Year >= 2099
                    ? StringCatalog.Get("AccountOpenEnded")
                    : StringCatalog.Get("AccountValidUntil", until.ToLocalTime().ToString("d MMMM yyyy", StringCatalog.Culture)));
            }
            if (active)
            {
                info.PanelLines.Add(legacyLimitKind == 0
                    ? StringCatalog.Get("AccountAvailableBalance", Money(availableLegacy, rates))
                    : StringCatalog.Get("AccountAvailableLimited", Money(availableLegacy, rates), legacyLimitKind == 1 ? StringCatalog.Get("FiveHours") : StringCatalog.Get("AccountWindowWeek")));
            }
            if (tariffPlan == null)
            {
                var plan = info.Plan == "FREE" || info.Plan.Length == 0 ? StringCatalog.Get("AccountFreePlan") : info.Plan;
                info.PanelLines.Add(StringCatalog.Get("AccountPlan", plan));
            }
            if (stepsRemaining.HasValue && stepsLimit.HasValue)
            {
                info.PanelLines.Add(StringCatalog.Get("AccountSteps", stepsRemaining.Value, stepsLimit.Value));
            }
            if (budget != null)
            {
                var state = (bool?)budget["expired"] == true ? StringCatalog.Get("AccountAccessExpired")
                    : (bool?)budget["enabled"] == true ? StringCatalog.Get("AccountAccessActive") : StringCatalog.Get("AccountAccessPaused");
                info.PanelLines.Add(StringCatalog.Get("AccountPaidAccess", state));
                if (limitsEnabled)
                {
                    AddWindowRow(info, StringCatalog.Get("FiveHours"), budget["fiveHour"] as JObject, rates, mainBalance);
                    AddWindowRow(info, StringCatalog.Get("AccountWindowWeek"), budget["weekly"] as JObject, rates, mainBalance);
                }
            }

            info.ChipText = Money(mainBalance + bonusBalance, rates);
            info.ChipTooltip = info.Email.Length > 0 ? info.Email : StringCatalog.Get("AccountArni");
            if (bonusBalance > 0)
            {
                info.ChipText += "*";
                info.ChipTooltip = StringCatalog.Get("AccountBonusTooltip", Money(bonusBalance, rates)) + "\n" + info.ChipTooltip;
            }
        }

        private static bool IsActiveTariffPlan(JObject? plan)
        {
            if (plan == null) return false;
            if (plan["active"] != null) return (bool?)plan["active"] == true;
            return TryDate(plan["paidUntil"], out var paidUntil) && paidUntil > DateTimeOffset.UtcNow;
        }

        private static int RemainingPercent(long leftMicros, long grantedMicros)
        {
            if (grantedMicros <= 0) return 0;
            return Math.Max(0, Math.Min(100, (int)Math.Round(leftMicros * 100.0 / grantedMicros)));
        }

        private static bool ConsiderPlanWindow(JObject? window, int kind, ref long available, ref int limitKind)
        {
            if (window == null) return false;
            var limit = Number(window["limitMicros"]);
            var used = Number(window["usedMicros"]);
            long remaining;
            if (limit.HasValue && used.HasValue) remaining = Math.Max(0L, limit.Value - used.Value);
            else remaining = Number(window["remainingMicros"]) ?? long.MaxValue;
            if (remaining < available)
            {
                available = remaining;
                limitKind = kind;
                return true;
            }
            return false;
        }

        private static int? WindowRemainingPercent(JObject window)
        {
            var limit = Number(window["limitMicros"]);
            var used = Number(window["usedMicros"]);
            if (!limit.HasValue || !used.HasValue) return null;
            return RemainingPercent(Math.Max(0L, limit.Value - used.Value), limit.Value);
        }

        private static void AddPlanWindowRow(AccountInfo info, string title, JObject? window)
        {
            if (window == null) return;
            var used = Number(window["usedMicros"]);
            var limit = Number(window["limitMicros"]);
            if (!used.HasValue || !limit.HasValue) return;
            var remPct = RemainingPercent(Math.Max(0L, limit.Value - used.Value), limit.Value);
            var reset = TryDate(window["resetsAt"], out var resets)
                ? StringCatalog.Get("AccountWindowReset", resets.ToLocalTime().ToString("ddd HH:mm", StringCatalog.Culture))
                : StringCatalog.Get("AccountWindowNotStarted");
            info.PlanWindows.Add(new AccountWindowRow
            {
                Title = title,
                Percent = remPct,
                PercentText = $"{remPct}%",
                Meta = reset,
                ShowBar = true,
                Level = remPct <= 0 ? "exhausted" : remPct <= 20 ? "warning" : "ok",
            });
        }

        private static void ConsiderWindow(JObject? window, int kind, ref long available, ref int limitKind)
        {
            if (window == null) return;
            var remaining = WindowRemaining(window);
            if (remaining < available)
            {
                available = remaining;
                limitKind = kind;
            }
        }

        private static long WindowRemaining(JObject? window)
        {
            if (window == null) return long.MaxValue;
            var requests = Number(window["requests"]) ?? 0;
            var requestLimit = Number(window["requestLimit"]) ?? 0;
            if (requestLimit > 0 && requests >= requestLimit) return 0;
            var limit = Number(window["limitMicros"]);
            var used = Number(window["usedMicros"]);
            if (limit.HasValue && used.HasValue) return Math.Max(0, limit.Value - used.Value);
            return Number(window["remainingMicros"]) ?? long.MaxValue;
        }

        private static void AddWindowRow(AccountInfo info, string title, JObject? window, JObject? rates, long total)
        {
            if (window == null) return;
            var used = Number(window["usedMicros"]);
            var limit = Number(window["limitMicros"]);
            var requests = Number(window["requests"]) ?? 0;
            var requestLimit = Number(window["requestLimit"]) ?? 0;
            var reset = TryDate(window["resetsAt"], out var resets)
                ? StringCatalog.Get("AccountWindowReset", resets.ToLocalTime().ToString("ddd HH:mm", StringCatalog.Culture))
                : StringCatalog.Get("AccountWindowNotStarted");
            string text;
            double share = 0;
            var showBar = false;
            if (used.HasValue && limit.HasValue)
            {
                var remaining = requestLimit > 0 && requests >= requestLimit ? 0 : Math.Max(0, limit.Value - used.Value);
                var moneyShare = limit.Value > 0 ? (double)used.Value / limit.Value : 1;
                var requestShare = requestLimit > 0 ? (double)requests / requestLimit : 1;
                share = Math.Min(1, Math.Max(0, Math.Max(moneyShare, requestShare)));
                showBar = true;
                var spent = StringCatalog.Get("AccountWindowSpent", title, Money(used.Value, rates), Money(limit.Value, rates));
                var requestsText = StringCatalog.Get("AccountWindowRequests", requests, requestLimit);
                text = remaining < total
                    ? spent + " · " + StringCatalog.Get("AccountWindowLeft", Money(remaining, rates)) + " · " + requestsText + " · " + reset
                    : StringCatalog.Get("AccountWindowCeiling", title, Money(used.Value, rates), Money(limit.Value, rates)) + " · " + requestsText + " · " + reset;
            }
            else
            {
                var parts = new List<string>();
                var remaining = Number(window["remainingMicros"]);
                if (remaining.HasValue) parts.Add(Money(remaining.Value, rates));
                if (requestLimit > 0) parts.Add(StringCatalog.Get("RequestsRemaining", Math.Max(0, requestLimit - requests), requestLimit));
                if (parts.Count == 0) return;
                text = StringCatalog.Get("WindowRemaining", title, string.Join(" · ", parts)) + " · " + reset;
                if (requestLimit > 0)
                {
                    share = Math.Min(1, (double)requests / requestLimit);
                    showBar = true;
                }
            }
            info.Windows.Add(new AccountWindowRow
            {
                Text = text,
                BarPixels = showBar ? share * 320 : 0,
                ShowBar = showBar,
                Level = share >= 1 ? "exhausted" : share >= 0.8 ? "warning" : "ok",
            });
        }

        private static void AddWindow(IList<string> lines, string title, JObject? window, JObject? rates)
        {
            if (window == null) return;
            var remaining = Number(window["remainingMicros"]);
            var limit = Number(window["requestLimit"]);
            var used = Number(window["requests"]);
            var parts = new List<string>();
            if (remaining.HasValue) parts.Add(Money(remaining.Value, rates));
            if (limit.HasValue && used.HasValue) parts.Add(StringCatalog.Get("RequestsRemaining", Math.Max(0, limit.Value - used.Value), limit.Value));
            if (parts.Count > 0) lines.Add(StringCatalog.Get("WindowRemaining", title, string.Join(" · ", parts)));
        }

        private static string Money(long micros, JObject? rates)
        {
            var usd = micros / 1000000m;
            if (rates?["RUB"] is JValue rate
                && decimal.TryParse(rate.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var rub)
                && rub > 0)
            {
                return "≈ " + (usd * rub).ToString("N2", StringCatalog.Culture) + " ₽";
            }
            return "$" + usd.ToString("0.00##", CultureInfo.InvariantCulture);
        }

        private static long? Number(JToken? value) => value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.String)
            && long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : (long?)null;

        private static string Text(JToken? value) => value?.Type == JTokenType.String ? value.ToString() : string.Empty;

        public sealed class AccountWindowRow
        {
            public string Title { get; set; } = string.Empty;
            public string PercentText { get; set; } = string.Empty;
            public double Percent { get; set; }
            public string Meta { get; set; } = string.Empty;
            public string Text { get; set; } = string.Empty;
            public double BarPixels { get; set; }
            public bool ShowBar { get; set; }
            public string Level { get; set; } = "ok";
        }

        private static bool TryDate(JToken? value, out DateTimeOffset date)
        {
            if (value is JValue scalar && scalar.Value is DateTimeOffset offset) { date = offset; return true; }
            if (value is JValue dateValue && dateValue.Value is DateTime time) { date = new DateTimeOffset(time); return true; }
            return DateTimeOffset.TryParse(Text(value), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date);
        }
    }
}
