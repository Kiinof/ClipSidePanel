using System;
using System.Globalization;

namespace ClipSidePanel.Core;

public static class RelativeTimeFormatter
{
    private static readonly CultureInfo FrenchCulture = CultureInfo.GetCultureInfo("fr-FR");

    public static string Format(DateTime utcTimestamp)
    {
        DateTime now = DateTime.UtcNow;
        TimeSpan elapsed = now - utcTimestamp;

        if (elapsed.TotalSeconds < 10)
        {
            return "À l'instant";
        }

        if (elapsed.TotalSeconds < 60)
        {
            int seconds = (int)elapsed.TotalSeconds;
            return $"il y a {seconds} s";
        }

        if (elapsed.TotalMinutes < 60)
        {
            int minutes = (int)elapsed.TotalMinutes;
            return $"il y a {minutes} min";
        }

        if (elapsed.TotalHours < 24)
        {
            int hours = (int)elapsed.TotalHours;
            return $"il y a {hours} h";
        }

        if (elapsed.TotalDays < 7)
        {
            int days = (int)elapsed.TotalDays;
            return $"il y a {days} j";
        }

        DateTime localTime = utcTimestamp.ToLocalTime();
        return localTime.ToString("d MMM", FrenchCulture);
    }
}
