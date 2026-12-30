using System.Globalization;

namespace Rig.Core.Exploration;

/// <summary>
/// Pure 5-field cron schedule parser and evaluator (<c>minute hour day-of-month month day-of-week</c>).
/// Supports <c>*</c>, ranges (<c>1-5</c>), steps (<c>*/15</c>, <c>8-18/2</c>), lists (<c>1,3,5</c>),
/// and maps day-of-week <c>7</c> to Sunday (<c>0</c>).
/// </summary>
public sealed class CronSchedule
{
    private readonly bool[] _minutes;
    private readonly bool[] _hours;
    private readonly bool[] _daysOfMonth;
    private readonly bool[] _months;
    private readonly bool[] _daysOfWeek;
    private readonly bool _domWildcard;
    private readonly bool _dowWildcard;

    private CronSchedule(
        string expression,
        bool[] minutes,
        bool[] hours,
        bool[] daysOfMonth,
        bool[] months,
        bool[] daysOfWeek,
        bool domWildcard,
        bool dowWildcard)
    {
        Expression = expression;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
        _domWildcard = domWildcard;
        _dowWildcard = dowWildcard;
    }

    /// <summary>The normalized 5-field cron expression.</summary>
    public string Expression { get; }

    /// <summary>Parses a 5-field cron expression or throws <see cref="ArgumentException"/>.</summary>
    public static CronSchedule Parse(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("Cron expression cannot be empty.", nameof(expression));
        }

        var parts = expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
        {
            throw new ArgumentException($"Cron expression '{expression}' must have exactly 5 whitespace-separated fields (minute hour dom month dow).", nameof(expression));
        }

        var minutes = ParseField(parts[0], 0, 59, "minute", mapSevenToZero: false);
        var hours = ParseField(parts[1], 0, 23, "hour", mapSevenToZero: false);
        var daysOfMonth = ParseField(parts[2], 1, 31, "day-of-month", mapSevenToZero: false);
        var months = ParseField(parts[3], 1, 12, "month", mapSevenToZero: false);
        var daysOfWeek = ParseField(parts[4], 0, 7, "day-of-week", mapSevenToZero: true);

        return new CronSchedule(
            string.Join(' ', parts),
            minutes,
            hours,
            daysOfMonth,
            months,
            daysOfWeek,
            domWildcard: IsUnrestrictedWildcard(parts[2], daysOfMonth, 1, 31),
            dowWildcard: IsUnrestrictedWildcard(parts[4], daysOfWeek, 0, 6));
    }

    /// <summary>
    /// Computes the earliest UTC instant strictly after <paramref name="fromUtc"/> that matches this cron expression
    /// in <paramref name="timezone"/>, or null if no match occurs within 4 years.
    /// </summary>
    public DateTimeOffset? NextAfter(DateTimeOffset fromUtc, TimeZoneInfo timezone)
    {
        ArgumentNullException.ThrowIfNull(timezone);
        var utcStart = fromUtc.ToUniversalTime();
        var nextUtcMinute = new DateTimeOffset(utcStart.Year, utcStart.Month, utcStart.Day, utcStart.Hour, utcStart.Minute, 0, TimeSpan.Zero)
            .AddMinutes(1);
        var startLocal = TimeZoneInfo.ConvertTime(nextUtcMinute, timezone).DateTime;

        // Near or inside a DST transition (especially a fall-back repeated hour), local clock time is non-monotonic
        // with UTC. Scan minute-by-minute in UTC across the transition window so both occurrences are considered
        // in true chronological order.
        if (timezone.IsAmbiguousTime(startLocal)
            || timezone.GetUtcOffset(nextUtcMinute) != timezone.GetUtcOffset(nextUtcMinute.AddHours(2)))
        {
            for (var i = 0; i < 180; i++)
            {
                var probeUtc = nextUtcMinute.AddMinutes(i);
                var probeLocal = TimeZoneInfo.ConvertTime(probeUtc, timezone).DateTime;
                if (Matches(probeLocal))
                {
                    return probeUtc;
                }
            }

            startLocal = TimeZoneInfo.ConvertTime(nextUtcMinute.AddMinutes(180), timezone).DateTime;
        }

        var candidate = new DateTime(startLocal.Year, startLocal.Month, startLocal.Day, startLocal.Hour, startLocal.Minute, 0, DateTimeKind.Unspecified);
        var maxYear = candidate.Year + 4;

        while (candidate.Year <= maxYear)
        {
            if (!_months[candidate.Month])
            {
                candidate = candidate.Month == 12
                    ? new DateTime(candidate.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
                    : new DateTime(candidate.Year, candidate.Month + 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
                continue;
            }

            if (!MatchesDay(candidate))
            {
                candidate = candidate.Date.AddDays(1);
                continue;
            }

            if (!_hours[candidate.Hour])
            {
                candidate = new DateTime(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, 0, 0, DateTimeKind.Unspecified).AddHours(1);
                continue;
            }

            if (!_minutes[candidate.Minute])
            {
                candidate = candidate.AddMinutes(1);
                continue;
            }

            if (timezone.IsInvalidTime(candidate))
            {
                candidate = candidate.AddMinutes(1);
                continue;
            }

            if (TryEarliestUtcAfter(candidate, timezone, utcStart, out var matchedUtc))
            {
                return matchedUtc;
            }

            candidate = candidate.AddMinutes(1);
        }

        return null;
    }

    private bool Matches(DateTime local) =>
        _months[local.Month]
        && MatchesDay(local)
        && _hours[local.Hour]
        && _minutes[local.Minute];

    private static bool TryEarliestUtcAfter(DateTime local, TimeZoneInfo timezone, DateTimeOffset afterUtc, out DateTimeOffset result)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (timezone.IsAmbiguousTime(unspecified))
        {
            // Larger UTC offset corresponds to the earlier UTC instant (first occurrence of the repeated hour).
            foreach (var offset in timezone.GetAmbiguousTimeOffsets(unspecified).OrderByDescending(static o => o))
            {
                var utc = new DateTimeOffset(unspecified, offset).ToUniversalTime();
                if (utc > afterUtc)
                {
                    result = utc;
                    return true;
                }
            }

            result = default;
            return false;
        }

        var single = new DateTimeOffset(unspecified, timezone.GetUtcOffset(unspecified)).ToUniversalTime();
        if (single > afterUtc)
        {
            result = single;
            return true;
        }

        result = default;
        return false;
    }

    private static bool IsUnrestrictedWildcard(string rawField, bool[] mask, int min, int max)
    {
        if (rawField == "*")
        {
            return true;
        }

        if (!rawField.StartsWith("*/", StringComparison.Ordinal))
        {
            return false;
        }

        for (var value = min; value <= max; value++)
        {
            if (!mask[value])
            {
                return false;
            }
        }

        return true;
    }

    private bool MatchesDay(DateTime date)
    {
        var domMatch = _daysOfMonth[date.Day];
        var dowMatch = _daysOfWeek[(int)date.DayOfWeek];
        if (_domWildcard && _dowWildcard)
        {
            return true;
        }

        if (_domWildcard)
        {
            return dowMatch;
        }

        if (_dowWildcard)
        {
            return domMatch;
        }

        // Standard Vixie cron: when both DOM and DOW are constrained, either matching satisfies the day.
        return domMatch || dowMatch;
    }

    private static bool[] ParseField(string field, int min, int max, string name, bool mapSevenToZero)
    {
        var size = mapSevenToZero ? 7 : max + 1;
        var mask = new bool[size];
        var segments = field.Split(',');
        foreach (var rawSegment in segments)
        {
            if (string.IsNullOrEmpty(rawSegment))
            {
                throw new ArgumentException($"Invalid empty list item in cron {name} field '{field}'.", nameof(field));
            }

            var slashIndex = rawSegment.IndexOf('/', StringComparison.Ordinal);
            string rangePart;
            int step;
            if (slashIndex >= 0)
            {
                rangePart = rawSegment[..slashIndex];
                var stepPart = rawSegment[(slashIndex + 1)..];
                if (!int.TryParse(stepPart, NumberStyles.None, CultureInfo.InvariantCulture, out step) || step <= 0)
                {
                    throw new ArgumentException($"Invalid step '{stepPart}' in cron {name} field '{field}'.", nameof(field));
                }
            }
            else
            {
                rangePart = rawSegment;
                step = 1;
            }

            int start;
            int end;
            if (rangePart == "*")
            {
                start = min;
                end = mapSevenToZero ? 6 : max;
            }
            else if (rangePart.Contains('-', StringComparison.Ordinal))
            {
                var dashParts = rangePart.Split('-');
                if (dashParts.Length != 2
                    || !TryParseBounded(dashParts[0], min, max, out start)
                    || !TryParseBounded(dashParts[1], min, max, out end)
                    || start > end)
                {
                    throw new ArgumentException($"Invalid range '{rangePart}' in cron {name} field '{field}'.", nameof(field));
                }
            }
            else
            {
                if (!TryParseBounded(rangePart, min, max, out start))
                {
                    throw new ArgumentException($"Invalid value '{rangePart}' in cron {name} field '{field}'.", nameof(field));
                }

                end = slashIndex >= 0 ? (mapSevenToZero ? 6 : max) : start;
            }

            for (var value = start; value <= end; value += step)
            {
                var index = mapSevenToZero && value == 7 ? 0 : value;
                mask[index] = true;
            }
        }

        return mask.Any(static bit => bit)
            ? mask
            : throw new ArgumentException($"Cron {name} field '{field}' matched no values.", nameof(field));
    }

    private static bool TryParseBounded(string text, int min, int max, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
}

/// <summary>Pure scheduling and URL-visit decision logic for online exploration.</summary>
public static class ExplorationSchedule
{
    /// <summary>Resolves <paramref name="timezone"/> to a <see cref="TimeZoneInfo"/>, falling back to UTC if invalid.</summary>
    public static TimeZoneInfo ResolveTimeZone(string? timezone)
    {
        if (string.IsNullOrWhiteSpace(timezone))
        {
            return TimeZoneInfo.TryFindSystemTimeZoneById(ExplorationVocabulary.DefaultTimezone, out var london)
                ? london
                : TimeZoneInfo.Utc;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(timezone.Trim(), out var found)
            ? found
            : TimeZoneInfo.Utc;
    }

    /// <summary>
    /// Normalizes a configured timezone string: defaults to <see cref="ExplorationVocabulary.DefaultTimezone"/> when
    /// blank, keeps a valid system timezone ID, or falls back to <see cref="ExplorationVocabulary.FallbackTimezone"/>.
    /// </summary>
    public static string NormalizeTimezone(string? timezone)
    {
        var candidate = string.IsNullOrWhiteSpace(timezone)
            ? ExplorationVocabulary.DefaultTimezone
            : timezone.Trim();
        return TimeZoneInfo.TryFindSystemTimeZoneById(candidate, out _)
            ? candidate
            : ExplorationVocabulary.FallbackTimezone;
    }

    /// <summary>
    /// Computes the next UTC check time for an exploration source after <paramref name="fromUtc"/>.
    /// When <paramref name="scheduleCron"/> is non-empty, it overrides <paramref name="cadence"/>.
    /// </summary>
    public static DateTimeOffset? ComputeSourceNextCheck(
        DateTimeOffset fromUtc,
        string cadence,
        string? scheduleCron,
        string? timezone)
    {
        var utc = fromUtc.ToUniversalTime();
        var tz = ResolveTimeZone(timezone);
        if (!string.IsNullOrWhiteSpace(scheduleCron))
        {
            var cron = CronSchedule.Parse(scheduleCron);
            return cron.NextAfter(utc, tz);
        }

        return ExplorationVocabulary.NormalizeCadence(cadence) switch
        {
            "hourly" => utc.AddHours(1),
            "every-6h" => utc.AddHours(6),
            "daily" => utc.AddDays(1),
            "weekdays" => NextWeekday(utc, tz),
            "weekly" => utc.AddDays(7),
            "monthly" => utc.AddMonths(1),
            "manual" => null,
            _ => null,
        };
    }

    /// <summary>Computes the next UTC recheck time for a visited URL given its <paramref name="recheckPolicy"/>.</summary>
    public static DateTimeOffset? ComputeUrlNextCheck(DateTimeOffset fromUtc, string recheckPolicy)
    {
        var utc = fromUtc.ToUniversalTime();
        return ExplorationVocabulary.NormalizeRecheckPolicy(recheckPolicy) switch
        {
            "once" => null,
            "daily" => utc.AddDays(1),
            "weekly" => utc.AddDays(7),
            "monthly" => utc.AddMonths(1),
            "always" => utc,
            _ => null,
        };
    }

    /// <summary>Whether <paramref name="source"/> is currently due to be checked at <paramref name="nowUtc"/>.</summary>
    public static bool IsSourceDue(ExplorationSource source, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Enabled)
        {
            return false;
        }

        if (source.Cadence == "manual" && string.IsNullOrWhiteSpace(source.ScheduleCron))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(source.NextCheckAt))
        {
            return true;
        }

        return !TryParseTimestamp(source.NextCheckAt, out var next) || next <= nowUtc.ToUniversalTime();
    }

    /// <summary>Whether a visited URL is currently due for recheck at <paramref name="nowUtc"/>.</summary>
    public static bool IsUrlDue(ExploredUrl url, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.RecheckPolicy switch
        {
            "always" => true,
            "once" => false,
            _ => string.IsNullOrWhiteSpace(url.NextCheckAt)
                || !TryParseTimestamp(url.NextCheckAt, out var next)
                || next <= nowUtc.ToUniversalTime(),
        };
    }

    /// <summary>Pure decision function for checking a normalized URL against visited history and vault context.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Normalized URL text.")]
    public static UrlCheckResult EvaluateUrlCheck(
        string normalizedUrl,
        ExploredUrl? visited,
        ExplorationVaultContext vault,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(normalizedUrl);
        ArgumentNullException.ThrowIfNull(vault);
        var vaultNote = vault.SavedUrls.GetValueOrDefault(normalizedUrl);
        var starred = vault.StarredUrls.Contains(normalizedUrl);

        if (visited is not null)
        {
            var (status, reason) = visited.RecheckPolicy switch
            {
                "always" => ("due", "recheck_due"),
                "daily" or "weekly" or "monthly" => IsUrlDue(visited, nowUtc)
                    ? ("due", "recheck_due")
                    : ("skip", "not_due_yet"),
                _ => ("skip", "already_visited_once"),
            };

            return new UrlCheckResult(
                Status: status,
                Reason: reason,
                NormalizedUrl: normalizedUrl,
                VisitCount: visited.VisitCount,
                RecheckPolicy: visited.RecheckPolicy,
                LastSeenAt: visited.LastSeenAt,
                NextCheckAt: visited.NextCheckAt,
                Verdict: visited.Verdict,
                NotePath: visited.NotePath,
                VaultNote: vaultNote,
                Starred: starred);
        }

        if (vaultNote is not null)
        {
            return new UrlCheckResult(
                Status: "skip",
                Reason: "in_vault",
                NormalizedUrl: normalizedUrl,
                VisitCount: 0,
                RecheckPolicy: null,
                LastSeenAt: null,
                NextCheckAt: null,
                Verdict: null,
                NotePath: null,
                VaultNote: vaultNote,
                Starred: starred);
        }

        if (starred)
        {
            return new UrlCheckResult(
                Status: "skip",
                Reason: "starred",
                NormalizedUrl: normalizedUrl,
                VisitCount: 0,
                RecheckPolicy: null,
                LastSeenAt: null,
                NextCheckAt: null,
                Verdict: null,
                NotePath: null,
                VaultNote: null,
                Starred: true);
        }

        return new UrlCheckResult(
            Status: "due",
            Reason: "never_seen",
            NormalizedUrl: normalizedUrl,
            VisitCount: 0,
            RecheckPolicy: null,
            LastSeenAt: null,
            NextCheckAt: null,
            Verdict: null,
            NotePath: null,
            VaultNote: null,
            Starred: false);
    }

    /// <summary>Formats a UTC timestamp in canonical ISO-8601 round-trip format.</summary>
    public static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Parses an ISO-8601 timestamp into UTC.</summary>
    public static bool TryParseTimestamp(string? text, out DateTimeOffset utc)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            utc = parsed.ToUniversalTime();
            return true;
        }

        utc = default;
        return false;
    }

    internal static DateTimeOffset LocalToUtc(DateTime local, TimeZoneInfo timezone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (timezone.IsInvalidTime(unspecified))
        {
            // Advance past a spring-forward gap cleanly.
            var shifted = unspecified.AddHours(1);
            var shiftedOffset = timezone.GetUtcOffset(shifted);
            return new DateTimeOffset(shifted, shiftedOffset).ToUniversalTime();
        }

        var offset = timezone.IsAmbiguousTime(unspecified)
            ? timezone.GetAmbiguousTimeOffsets(unspecified).OrderBy(static o => o).Last()
            : timezone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static DateTimeOffset NextWeekday(DateTimeOffset fromUtc, TimeZoneInfo timezone)
    {
        var local = TimeZoneInfo.ConvertTime(fromUtc, timezone).DateTime;
        var next = local.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            next = next.AddDays(1);
        }

        return LocalToUtc(next, timezone);
    }
}
