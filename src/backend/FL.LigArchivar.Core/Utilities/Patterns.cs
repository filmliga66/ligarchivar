using System.Globalization;
using System.Text.RegularExpressions;

namespace FL.LigArchivar.Core.Utilities;

public sealed class Patterns
{
    private const string ClubPart = @"([A-Z])";
    private const string YearPart = @"([12][0-9]{3})";
    private const string MonthPart = @"(0[0-9]|1[0-2])";
    private const string DayPart = @"(0[0-9]|[12][0-9]|3[01])";

    private const string EventNamePart = @"([a-zA-Z0-9._-]{1,200})";
    private const string NumberPart = @"([0-9]{3})";
    private const string PropertyPart = @"([a-zA-Z0-9\-_]{1,200})";
    private const string DatePrefix = $"{ClubPart}_{YearPart}-{MonthPart}-{DayPart}_";
    private const string LooseDatePrefix = $"{ClubPart}_{YearPart}-([0-9]{{2}})-([0-9]{{2}})_";
    private const string NumberedStem = $"{DatePrefix}{NumberPart}(_{PropertyPart})?";
    private const string LooseDateNumberedStem = $"{LooseDatePrefix}{NumberPart}(_{PropertyPart})?";
    private const string Extension = @"\.[^./\\\r\n]+";

    public const string EventDirectory = $@"\A{DatePrefix}{EventNamePart}\z";
    // Numbered XMP sidecars may have one extra extension, e.g. 001.JPG.xmp.
    public const string DataFile = $@"\A{NumberedStem}{Extension}(?:\.(?i:xmp))?\z";
    internal const string DataFileLooseDate = $@"\A{LooseDateNumberedStem}{Extension}(?:\.(?i:xmp))?\z";

    internal static bool IsValidDate(Match match)
    {
        var year = match.Groups[2].ValueSpan;
        var month = match.Groups[3].ValueSpan;
        var day = match.Groups[4].ValueSpan;
        if (month.SequenceEqual("00"))
            return day.SequenceEqual("00");
        return day.SequenceEqual("00")
            || int.Parse(day, CultureInfo.InvariantCulture) <= DateTime.DaysInMonth(
                int.Parse(year, CultureInfo.InvariantCulture), int.Parse(month, CultureInfo.InvariantCulture));
    }
}
