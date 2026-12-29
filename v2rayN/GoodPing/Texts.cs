namespace GoodPing;

/// <summary>Numbers and dates as they are written in Persian.</summary>
internal static class Texts
{
    private static readonly string[] _months =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    public static string Digits(string text)
    {
        return string.Concat(text.Select(t => t is >= '0' and <= '9' ? (char)(t - '0' + '۰') : t));
    }

    public static string Date(long unixSeconds)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(Math.Min(unixSeconds, 253402300799)).LocalDateTime;
        var calendar = new PersianCalendar();
        return Digits($"{calendar.GetDayOfMonth(time)} {_months[calendar.GetMonth(time) - 1]} {calendar.GetYear(time)}");
    }

    /// <summary>A size as a number and its unit: 42 and گیگ, 3٫5 and گیگ, 512 and مگ.</summary>
    public static (string Number, string Unit) Size(long bytes)
    {
        const double Mega = 1024 * 1024;
        const double Giga = Mega * 1024;
        // Rounded down: what is shown as left is really there.
        var (size, unit) = bytes >= Giga ? (bytes / Giga, "گیگ") : (bytes / Mega, "مگ");
        var number = size >= 10 || bytes < Giga
            ? Math.Floor(size).ToString("0", CultureInfo.InvariantCulture)
            : (Math.Floor(size * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture);
        return (Digits(number.Replace('.', '٫')), unit);
    }
}
