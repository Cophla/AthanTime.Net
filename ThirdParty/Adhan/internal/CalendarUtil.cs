using System;

namespace Batoulapps.Adhan.Internal
{
    public class CalendarUtil
    {
        public static bool IsLeapYear(int year)
        {
            return year % 4 == 0 && !(year % 100 == 0 && year % 400 != 0);
        }

        /// <summary>
        /// Advances a time with remaining seconds or ticks to the next whole minute.
        /// </summary>
        /// <param name="when">the date and time</param>
        /// <returns>The first whole minute at or after the supplied time.</returns>
        public static DateTime RoundedMinute(DateTime when)
        {
            var remainder = when.Ticks % TimeSpan.TicksPerMinute;
            return remainder == 0 ? when : when.AddTicks(TimeSpan.TicksPerMinute - remainder);
        }

        /// <summary>
        /// Gets a date for the particular date
        /// </summary>
        /// <param name="components">the date components</param>
        /// <returns>the date with a time set to 00:00:00 at utc</returns>
        public static DateTime ResolveTime(DateComponents components) {
            return new DateTime(components.Year, components.Month, components.Day, 0, 0, 0, DateTimeKind.Utc);
        }
    }
}
