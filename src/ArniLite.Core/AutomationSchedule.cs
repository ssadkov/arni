using System;
using System.Globalization;

namespace ArniLite.Core
{
    public static class AutomationSchedule
    {
        public static DateTime? NextRun(string interval, int hour, int minute, int day, DateTime now, string timeZoneId = null)
        {
            var zone = Resolve(timeZoneId);
            var nowUtc = ToUtc(now);
            var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            switch (interval)
            {
                case "hourly":
                    return HourlyUtc(local, zone, nowUtc);
                case "daily":
                    return ClockUtc(local, zone, nowUtc, hour, minute, 4, _ => true);
                case "weekdays":
                    return ClockUtc(local, zone, nowUtc, hour, minute, 10, wall =>
                    {
                        var weekday = wall.DayOfWeek;
                        return weekday != DayOfWeek.Saturday && weekday != DayOfWeek.Sunday;
                    });
                case "weekly":
                    if (day < 0 || day > 6)
                    {
                        return null;
                    }

                    return ClockUtc(local, zone, nowUtc, hour, minute, 22, wall => (int)wall.DayOfWeek == day);
                default:
                    return null;
            }
        }

        public static bool IsDue(bool enabled, string nextRunAt, DateTime now, bool paused = false)
        {
            if (!enabled || paused || string.IsNullOrEmpty(nextRunAt))
            {
                return false;
            }

            if (!DateTime.TryParse(nextRunAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var next))
            {
                return false;
            }

            var instant = next.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(next, DateTimeKind.Utc) : next.ToUniversalTime();
            var current = now.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(now, DateTimeKind.Local).ToUniversalTime() : now.ToUniversalTime();
            return instant <= current;
        }

        public static string FormatUtc(DateTime value)
        {
            var utc = value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
            return utc.ToString("o", CultureInfo.InvariantCulture);
        }

        public static string ZoneLabel(string timeZoneId)
        {
            return Resolve(timeZoneId).DisplayName;
        }

        public static string FormatWall(string utcText, string timeZoneId, CultureInfo culture)
        {
            if (!DateTime.TryParse(utcText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
            {
                return utcText ?? string.Empty;
            }

            var utc = value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
            var wall = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Resolve(timeZoneId));
            return wall.ToString("g", culture ?? CultureInfo.CurrentCulture);
        }

        private static TimeZoneInfo Resolve(string timeZoneId)
        {
            if (!string.IsNullOrWhiteSpace(timeZoneId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
                }
                catch (TimeZoneNotFoundException)
                {
                }
                catch (InvalidTimeZoneException)
                {
                }
            }

            return TimeZoneInfo.Local;
        }

        private static bool ValidClock(int hour, int minute)
        {
            return hour >= 0 && hour <= 23 && minute >= 0 && minute <= 59;
        }

        private static DateTime ToUtc(DateTime now)
        {
            if (now.Kind == DateTimeKind.Utc)
            {
                return now;
            }

            if (now.Kind == DateTimeKind.Local)
            {
                return now.ToUniversalTime();
            }

            return DateTime.SpecifyKind(now, DateTimeKind.Local).ToUniversalTime();
        }

        private static DateTime? HourlyUtc(DateTime local, TimeZoneInfo zone, DateTime nowUtc)
        {
            var candidate = DateTime.SpecifyKind(local, DateTimeKind.Unspecified).AddHours(1);
            for (var step = 0; step < 180 && zone.IsInvalidTime(candidate); step++)
            {
                candidate = candidate.AddMinutes(1);
            }

            if (zone.IsInvalidTime(candidate))
            {
                return null;
            }

            var utc = WallToUtc(candidate, zone);
            return utc > nowUtc ? utc : (DateTime?)null;
        }

        private static DateTime? ClockUtc(DateTime local, TimeZoneInfo zone, DateTime nowUtc, int hour, int minute, int horizonDays, Func<DateTime, bool> dayOk)
        {
            if (!ValidClock(hour, minute))
            {
                return null;
            }

            for (var extra = 0; extra < horizonDays; extra++)
            {
                var date = local.Date.AddDays(extra);
                var wall = new DateTime(date.Year, date.Month, date.Day, hour, minute, 0, DateTimeKind.Unspecified);
                if (!dayOk(wall) || zone.IsInvalidTime(wall))
                {
                    continue;
                }

                var utc = WallToUtc(wall, zone);
                if (utc > nowUtc)
                {
                    return utc;
                }
            }

            return null;
        }

        private static DateTime WallToUtc(DateTime wall, TimeZoneInfo zone)
        {
            var unspecified = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (!zone.IsAmbiguousTime(unspecified))
            {
                return TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
            }

            var offsets = zone.GetAmbiguousTimeOffsets(unspecified);
            var earlier = offsets[0];
            for (var i = 1; i < offsets.Length; i++)
            {
                if (offsets[i] > earlier)
                {
                    earlier = offsets[i];
                }
            }

            return DateTime.SpecifyKind(unspecified - earlier, DateTimeKind.Utc);
        }
    }
}
