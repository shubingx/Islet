using System.Globalization;

namespace Islet.Models;

/// <summary>How a todo's due time reads on screen, e.g. "明天 09:30", "週五", "12/10 14:30".</summary>
public static class DueText
{
    private static readonly CultureInfo Zh = CultureInfo.GetCultureInfo("zh-TW");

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
}
