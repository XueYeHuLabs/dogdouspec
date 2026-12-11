using System.Globalization;
using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;

namespace DogdouSpec.Core.Time;

/// <summary>Bounds new timestamps while allowing monotonic continuation of existing task state.</summary>
public static class TaskTimestampPolicy
{
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    // Keep the DateTimeOffset API for existing Core callers. Managed mutations
    // use TaskEventTime so XML precision survives comparison and serialization.
    public static DateTimeOffset Automatic(XElement task, DateTimeOffset now)
    {
        foreach (var name in new[] { "created_at", "updated_at" })
            if (DateTimeOffset.TryParse((string?)task.Attribute(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var existing) && existing > now)
                now = existing;
        return now.ToUniversalTime();
    }

    private static TaskEventTime LatestTaskTime(XElement? task, TaskEventTime time)
    {
        foreach (var name in new[] { "created_at", "updated_at" })
            if (TaskEventTime.TryParse((string?)task?.Attribute(name), out var existing) && existing.CompareTo(time) > 0)
                time = existing;
        return time;
    }

    /// <summary>Uses the clock's whole second while preserving any later task timestamp exactly.</summary>
    public static TaskEventTime AutomaticMutationTime(XElement? task, DateTimeOffset now) =>
        LatestTaskTime(task, TaskEventTime.FromClock(now, wholeSecond: true));

    public static Diagnostic? ValidateRequest(XElement request, IClock clock, string document, XElement? existingTask = null)
    {
        var now = new DateTimeOffset(clock.UtcNow).ToUniversalTime();
        // Once the skew window extends into year 10000, every date this parser
        // supports is within the limit, including sub-tick values in year 9999.
        if (now > DateTimeOffset.MaxValue - AllowedClockSkew) return null;
        var latest = LatestTaskTime(existingTask, TaskEventTime.FromClock(now + AllowedClockSkew));
        foreach (var attribute in request.DescendantsAndSelf().Attributes())
        {
            if (attribute.Name.LocalName is not ("occurred_at" or "created_at" or "updated_at" or "started_at" or "completed_at")) continue;
            if (TaskEventTime.TryParse(attribute.Value, out var timestamp) && timestamp.CompareTo(latest) > 0)
                return Diagnostic.Error(DiagnosticCodes.InvalidArgument,
                    $"Timestamp @{attribute.Name.LocalName} '{attribute.Value}' exceeds the allowed clock skew of {AllowedClockSkew.TotalMinutes} minutes and existing task timestamps. Latest allowed timestamp is '{latest.Utc}'.", document);
        }
        return null;
    }
}
