using System.Globalization;

namespace Islet.Models;

/// <summary>How a todo's due time reads on screen.</summary>
public static class DueText
{
    private static readonly CultureInfo Zh = CultureInfo.GetCultureInfo("zh-TW");

    /// <summary>
    /// "35 分後" within the hour, "逾期 30 分" once past, otherwise the moment itself ("明天 09:30",
    /// "週五", "12/10 14:30"). Done todos always show the moment.
    /// </summary>
    public static string Describe(DateTimeOffset due, bool hasTime, DateTime now, bool done)
    {
        if (!done)
        {
            if (IsOverdue(due, hasTime, now)) return Overdue(due, hasTime, now);
            if (hasTime)
            {
                var left = due.LocalDateTime - now;
                if (left < TimeSpan.FromHours(1)) return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} 分後";
            }
        }
        return Format(due, hasTime, now);
    }

    /// <summary>A timed todo is overdue from its minute on; a date-only one once its day is over.</summary>
    public static bool IsOverdue(DateTimeOffset due, bool hasTime, DateTime now) =>
        hasTime ? due.LocalDateTime <= now : due.LocalDateTime.Date < now.Date;

    /// <summary>The moment itself, e.g. "明天 09:30", "週五", "12/10 14:30".</summary>
    public static string Format(DateTimeOffset due, bool hasTime, DateTime now)
    {
        var local = due.LocalDateTime;
        int days = (local.Date - now.Date).Days;
        string day = days switch
        {
            -1 => "昨天",
            0 => "今天",
            1 => "明天",
            2 => "後天",
            > 2 and < 7 => local.ToString("ddd", Zh),   // 週五
            _ => local.Year == now.Year ? local.ToString("M/d", Zh) : local.ToString("yyyy/M/d", Zh),
        };
        return hasTime ? $"{day} {local:HH:mm}" : day;
    }

    private static string Overdue(DateTimeOffset due, bool hasTime, DateTime now)
    {
        if (!hasTime) return $"逾期 {(now.Date - due.LocalDateTime.Date).Days} 天";

        var late = now - due.LocalDateTime;
        if (late < TimeSpan.FromMinutes(1)) return "剛到期";
        if (late < TimeSpan.FromHours(1)) return $"逾期 {(int)late.TotalMinutes} 分";
        if (late < TimeSpan.FromDays(1)) return $"逾期 {(int)late.TotalHours} 小時";
        return $"逾期 {(int)late.TotalDays} 天";
    }
}
