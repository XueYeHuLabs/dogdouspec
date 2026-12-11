using System.Globalization;

namespace DogdouSpec.Core.Time;

/// <summary>A task timestamp with the full fractional precision allowed by XML dateTime.</summary>
public readonly struct TaskEventTime
{
    private readonly DateTimeOffset _second;
    private readonly string? _fraction;

    private TaskEventTime(DateTimeOffset second, string? fraction)
    {
        _second = second;
        _fraction = fraction;
    }

    public string IdPrefix => _second.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    public string WholeSecondUtc => _second.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public string Utc => string.IsNullOrEmpty(_fraction)
        ? WholeSecondUtc
        : _second.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "." + _fraction + "Z";

    internal int CompareTo(TaskEventTime other)
    {
        int seconds = _second.CompareTo(other._second);
        // Fractions have no trailing zeroes, so ordinal order is decimal order.
        return seconds != 0 ? seconds : string.CompareOrdinal(_fraction ?? string.Empty, other._fraction ?? string.Empty);
    }

    internal static TaskEventTime FromClock(DateTimeOffset time, bool wholeSecond = false)
    {
        long ticks = time.UtcTicks;
        var second = new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var fraction = wholeSecond ? null : time.UtcDateTime.ToString("fffffff", CultureInfo.InvariantCulture).TrimEnd('0');
        return new TaskEventTime(second, fraction);
    }

    public static bool TryParse(string? value, out TaskEventTime timestamp, bool assumeUniversal = true)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.AsSpan().Trim();
        var styles = DateTimeStyles.AdjustToUniversal;
        if (assumeUniversal) styles |= DateTimeStyles.AssumeUniversal;
        int dot = FindFractionSeparator(text);
        if (dot >= 0)
        {
            int end = dot + 1;
            while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
            var suffix = text[end..];
            if (end == dot + 1) return false;
            // Keep the separator in the string validated by .NET, so removing
            // the digits cannot make an extra decimal separator look valid.
            if (!DateTimeOffset.TryParse(string.Concat(text[..(dot + 1)], "0".AsSpan(), suffix), CultureInfo.InvariantCulture, styles, out var whole))
                return false;
            timestamp = new TaskEventTime(whole, text[(dot + 1)..end].TrimEnd('0').ToString());
            return true;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed)) return false;
        timestamp = FromClock(parsed);
        return true;
    }

    private static int FindFractionSeparator(ReadOnlySpan<char> text)
    {
        // Locate the seconds field independently of the date/time separator.
        // DateTimeOffset also accepts spaces and single-digit time components.
        int hourColon = text.IndexOf(':');
        if (hourColon < 0) return -1;
        var rest = text[(hourColon + 1)..];
        int minuteColon = rest.IndexOf(':');
        if (minuteColon < 0) return -1;
        var minutes = rest[..minuteColon].Trim();
        if (minutes.IsEmpty || minutes.IndexOfAnyExceptInRange('0', '9') >= 0) return -1;
        int start = hourColon + minuteColon + 2;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        int dot = start;
        while (dot < text.Length && char.IsAsciiDigit(text[dot])) dot++;
        return dot > start && dot < text.Length && text[dot] is '.' or ',' ? dot : -1;
    }

    internal static bool TryParseUtc(string? value, out TaskEventTime timestamp)
    {
        timestamp = default;
        return value?.EndsWith('Z') == true && TryParse(value, out timestamp);
    }
}
