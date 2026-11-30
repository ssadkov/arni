using System;
using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class AutomationScheduleTests
    {
        [Fact]
        public void DailyFiresLaterTodayThenTomorrow()
        {
            var morning = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Local);
            var later = AutomationSchedule.NextRun("daily", 9, 15, 0, morning);
            Assert.Equal(LocalWall(2026, 11, 30, 9, 15), later);

            var evening = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Local);
            var tomorrow = AutomationSchedule.NextRun("daily", 9, 15, 0, evening);
            Assert.Equal(LocalWall(2026, 12, 1, 9, 15), tomorrow);
        }

        [Fact]
        public void WeeklySkipsAPassedSlotUntilNextWeek()
        {
            var mondayAfternoon = new DateTime(2026, 11, 30, 15, 0, 0, DateTimeKind.Local);
            Assert.Equal(DayOfWeek.Monday, mondayAfternoon.DayOfWeek);
            var next = AutomationSchedule.NextRun("weekly", 9, 0, (int)DayOfWeek.Monday, mondayAfternoon);
            Assert.Equal(LocalWall(2026, 12, 7, 9, 0), next);
        }

        [Fact]
        public void ManualHasNoNextRunAndHourlyIsOneHourAhead()
        {
            var now = new DateTime(2026, 11, 30, 12, 30, 0, DateTimeKind.Local);
            Assert.Null(AutomationSchedule.NextRun("manual", 0, 0, 0, now));
            Assert.Equal(LocalWall(2026, 11, 30, 13, 30), AutomationSchedule.NextRun("hourly", 0, 0, 0, now));
        }

        [Fact]
        public void DueMeansEnabledAndNextRunIsNotInTheFuture()
        {
            var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            var past = AutomationSchedule.FormatUtc(now.AddMinutes(-1));
            var future = AutomationSchedule.FormatUtc(now.AddMinutes(5));
            Assert.True(AutomationSchedule.IsDue(true, past, now));
            Assert.False(AutomationSchedule.IsDue(true, future, now));
            Assert.False(AutomationSchedule.IsDue(false, past, now));
            Assert.False(AutomationSchedule.IsDue(true, string.Empty, now));
            Assert.False(AutomationSchedule.IsDue(true, past, now, paused: true));
        }

        [Fact]
        public void WeekdaysSkipTheWeekendAndKeepTheSavedZone()
        {
            var fridayMorning = new DateTime(2026, 11, 27, 8, 0, 0, DateTimeKind.Local);
            Assert.Equal(DayOfWeek.Friday, fridayMorning.DayOfWeek);
            Assert.Equal(LocalWall(2026, 11, 27, 9, 0), AutomationSchedule.NextRun("weekdays", 9, 0, 0, fridayMorning));
            Assert.Equal(LocalWall(2026, 11, 30, 9, 0), AutomationSchedule.NextRun("weekdays", 9, 0, 0, new DateTime(2026, 11, 27, 18, 0, 0, DateTimeKind.Local)));
            Assert.Equal(LocalWall(2026, 11, 30, 9, 0), AutomationSchedule.NextRun("weekdays", 9, 0, 0, new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Local)));
            Assert.Equal(LocalWall(2026, 12, 1, 9, 0), AutomationSchedule.NextRun("weekdays", 9, 0, 0, new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Local)));

            var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
            var eastern = AutomationSchedule.NextRun("daily", 9, 0, 0, now, "Eastern Standard Time");
            var tokyo = AutomationSchedule.NextRun("daily", 9, 0, 0, now, "Tokyo Standard Time");
            Assert.NotEqual(eastern, tokyo);
            var eastWall = TimeZoneInfo.ConvertTimeFromUtc(eastern.Value, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
            Assert.Equal(new DateTime(2026, 6, 15, 9, 0, 0), new DateTime(eastWall.Year, eastWall.Month, eastWall.Day, eastWall.Hour, eastWall.Minute, 0));
        }

        [Fact]
        public void MissingLocalTimeIsSkippedAndARepeatedLocalTimeRunsOnce()
        {
            const string eastern = "Eastern Standard Time";
            var zone = TimeZoneInfo.FindSystemTimeZoneById(eastern);
            var skipped = AutomationSchedule.NextRun("daily", 2, 30, 0, new DateTime(2026, 3, 8, 6, 0, 0, DateTimeKind.Utc), eastern).Value;
            Assert.Equal(new DateTime(2026, 3, 9, 2, 30, 0), Clock(skipped, zone));

            var first = AutomationSchedule.NextRun("daily", 1, 30, 0, new DateTime(2026, 11, 1, 5, 0, 0, DateTimeKind.Utc), eastern).Value;
            Assert.Equal(new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc), first);
            var once = AutomationSchedule.NextRun("daily", 1, 30, 0, new DateTime(2026, 11, 1, 5, 45, 0, DateTimeKind.Utc), eastern).Value;
            Assert.Equal(new DateTime(2026, 11, 2, 1, 30, 0), Clock(once, zone));
        }

        private static DateTime LocalWall(int year, int month, int day, int hour, int minute)
        {
            return TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified), TimeZoneInfo.Local);
        }

        private static DateTime Clock(DateTime utc, TimeZoneInfo zone)
        {
            var wall = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            return new DateTime(wall.Year, wall.Month, wall.Day, wall.Hour, wall.Minute, 0);
        }
    }
}
