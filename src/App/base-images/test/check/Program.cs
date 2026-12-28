using System.Globalization;

// Fails unless the image has the globalization and time zone data that apps format dates with, such as the time in a
// PDF's footer. Without ICU the culture throws, and without tzdata the time zone does.
var norwegian = CultureInfo.GetCultureInfo("nb-NO");
var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
var summer = TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), oslo);
var text = summer.ToString("d. MMMM yyyy HH:mm", norwegian);
if (text != "1. juli 2026 14:00")
{
    Console.Error.WriteLine($"Noon UTC on 1 July 2026 in Oslo is '{text}', not '1. juli 2026 14:00'");
    return 1;
}
Console.WriteLine($"Globalization and time zones work: {text}");
return 0;
