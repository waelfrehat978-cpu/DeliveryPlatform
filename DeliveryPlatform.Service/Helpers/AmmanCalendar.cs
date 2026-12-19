
namespace DeliveryPlatform.Service.Helpers;

public static class AmmanCalendar
{
    private static readonly TimeZoneInfo Amman =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Amman");

    public static DateTime Today(DateTime utcNow)
    {
        var nowInAmman =
            TimeZoneInfo.ConvertTimeFromUtc(utcNow, Amman);

        return nowInAmman.Date;
    }

    public static DateTime DayStartUtc(DateTime day)
    {
        var dayInAmman = DateTime.SpecifyKind(
            day.Date,
            DateTimeKind.Unspecified);

        return TimeZoneInfo.ConvertTimeToUtc(
            dayInAmman,
            Amman);
    }
}
