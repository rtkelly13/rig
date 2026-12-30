using Rig.Core.Exploration;

namespace Rig.Core.Tests.Exploration;

public sealed class ExplorationScheduleTests
{
    [Fact]
    public void Cron_daily_and_weekday_expressions_compute_exact_next_times()
    {
        var utc = TimeZoneInfo.Utc;
        var daily = CronSchedule.Parse("0 2 * * *");
        Assert.Equal("0 2 * * *", daily.Expression);
        Assert.Equal(
            new DateTimeOffset(2026, 6, 16, 2, 0, 0, TimeSpan.Zero),
            daily.NextAfter(new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.Zero), utc));

        // 2026-06-19 is Friday; after 09:00 UTC the next weekday run is Monday 2026-06-22 09:00 UTC.
        var weekdays = CronSchedule.Parse("0 9 * * 1-5");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 22, 9, 0, 0, TimeSpan.Zero),
            weekdays.NextAfter(new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero), utc));

        // Same Friday before 09:00 lands on Friday 09:00.
        Assert.Equal(
            new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero),
            weekdays.NextAfter(new DateTimeOffset(2026, 6, 19, 8, 59, 0, TimeSpan.Zero), utc));

        // Stepped wildcard `*/1` preserves wildcard semantics so `0 9 */1 * 1-5` stays weekdays-only.
        var steppedWildcard = CronSchedule.Parse("0 9 */1 * 1-5");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 22, 9, 0, 0, TimeSpan.Zero),
            steppedWildcard.NextAfter(new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero), utc));

        // Non-trivial step `*/2` is restricted, so Vixie OR applies against DOW `1-5` (Saturday June 20 is even DOM? 1,3,5,...,19,21 -> Sunday June 21 matches `*/2`).
        var steppedOdd = CronSchedule.Parse("0 9 */2 * 1-5");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 21, 9, 0, 0, TimeSpan.Zero),
            steppedOdd.NextAfter(new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero), utc));
    }

    [Fact]
    public void Cron_supports_steps_lists_sunday_as_seven_year_rollover_and_vixie_dom_dow_or()
    {
        var utc = TimeZoneInfo.Utc;

        var stepped = CronSchedule.Parse("*/15 8-12/2 * * 1,3,5");
        // Monday 2026-06-15 08:16 -> 08:30.
        Assert.Equal(
            new DateTimeOffset(2026, 6, 15, 8, 30, 0, TimeSpan.Zero),
            stepped.NextAfter(new DateTimeOffset(2026, 6, 15, 8, 16, 0, TimeSpan.Zero), utc));

        // Sunday represented as 7 matches Sunday 2026-06-21.
        var sunday = CronSchedule.Parse("30 7 * * 7");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 21, 7, 30, 0, TimeSpan.Zero),
            sunday.NextAfter(new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero), utc));

        // Month & year rollover: only Jan 1 matches.
        var newYear = CronSchedule.Parse("0 0 1 1 *");
        Assert.Equal(
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            newYear.NextAfter(new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.Zero), utc));

        // Both DOM (15) and DOW (1=Mon) constrained: Vixie cron matches EITHER (Mon June 15 or Tue June 16? Next after June 15 00:00 is Mon June 22).
        var either = CronSchedule.Parse("0 6 15 * 1");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 15, 6, 0, 0, TimeSpan.Zero),
            either.NextAfter(new DateTimeOffset(2026, 6, 14, 12, 0, 0, TimeSpan.Zero), utc));
        Assert.Equal(
            new DateTimeOffset(2026, 6, 22, 6, 0, 0, TimeSpan.Zero),
            either.NextAfter(new DateTimeOffset(2026, 6, 15, 6, 0, 0, TimeSpan.Zero), utc));

        // Range with step starting from single value (e.g., 5/20 -> 5, 25, 45).
        var offsetStep = CronSchedule.Parse("5/20 * * * *");
        Assert.Equal(
            new DateTimeOffset(2026, 6, 15, 1, 25, 0, TimeSpan.Zero),
            offsetStep.NextAfter(new DateTimeOffset(2026, 6, 15, 1, 10, 0, TimeSpan.Zero), utc));

        // Impossible calendar date (Feb 31) returns null cleanly.
        var impossible = CronSchedule.Parse("0 0 31 2 *");
        Assert.Null(impossible.NextAfter(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), utc));
    }

    [Fact]
    public void Cron_and_presets_handle_timezones_and_dst_transitions()
    {
        var london = ExplorationSchedule.ResolveTimeZone("Europe/London");
        // In July, Europe/London is BST (UTC+1), so 09:00 local = 08:00 UTC.
        var summer = ExplorationSchedule.ComputeSourceNextCheck(
            new DateTimeOffset(2026, 7, 1, 7, 0, 0, TimeSpan.Zero),
            cadence: "daily",
            scheduleCron: "0 9 * * *",
            timezone: "Europe/London");
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), summer);

        // In January, Europe/London is GMT (UTC+0), so 09:00 local = 09:00 UTC.
        var winter = ExplorationSchedule.ComputeSourceNextCheck(
            new DateTimeOffset(2026, 1, 15, 8, 0, 0, TimeSpan.Zero),
            cadence: "daily",
            scheduleCron: "0 9 * * *",
            timezone: "Europe/London");
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero), winter);

        // Spring-forward gap in Europe/London on 2026-03-29 (01:00..01:59 local does not exist).
        var springGapCron = CronSchedule.Parse("30 1 29 3 *");
        var afterSpring = springGapCron.NextAfter(new DateTimeOffset(2026, 3, 29, 0, 0, 0, TimeSpan.Zero), london);
        Assert.NotNull(afterSpring);
        Assert.Equal(2027, afterSpring.Value.Year);

        // LocalToUtc handles both invalid (spring-forward) and ambiguous (fall-back) local times deterministically.
        var invalidLocal = new DateTime(2026, 3, 29, 1, 30, 0, DateTimeKind.Unspecified);
        var resolvedInvalid = ExplorationSchedule.LocalToUtc(invalidLocal, london);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero), resolvedInvalid);

        var ambiguousLocal = new DateTime(2026, 10, 25, 1, 30, 0, DateTimeKind.Unspecified);
        var resolvedAmbiguous = ExplorationSchedule.LocalToUtc(ambiguousLocal, london);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), resolvedAmbiguous);

        // Fall-back repeated hour in Europe/London on 2026-10-25 (00:00Z = 01:00 BST; 01:00Z = 01:00 GMT).
        // Both occurrences are evaluated in true UTC order without skipping the second 01:00..01:59 hour.
        var everyMinute = CronSchedule.Parse("* * * * *");
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero),
            everyMinute.NextAfter(new DateTimeOffset(2026, 10, 25, 0, 59, 0, TimeSpan.Zero), london));
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 1, 1, 0, TimeSpan.Zero),
            everyMinute.NextAfter(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero), london));

        var fallBackPair = CronSchedule.Parse("0,45 1 * * *");
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 0, 45, 0, TimeSpan.Zero),
            fallBackPair.NextAfter(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), london));
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero),
            fallBackPair.NextAfter(new DateTimeOffset(2026, 10, 25, 0, 45, 0, TimeSpan.Zero), london));
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 1, 45, 0, TimeSpan.Zero),
            fallBackPair.NextAfter(new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero), london));

        // When no match occurs during the transition window, resumes local jump cleanly (09:00 GMT).
        var morningAfterFallback = CronSchedule.Parse("0 9 * * *");
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 9, 0, 0, TimeSpan.Zero),
            morningAfterFallback.NextAfter(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), london));

        // Future ambiguous hour discovered via local jump resolves to the earlier UTC occurrence (01:30 BST = 00:30Z).
        var futureAmbiguous = CronSchedule.Parse("30 1 25 10 *");
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero),
            futureAmbiguous.NextAfter(new DateTimeOffset(2026, 10, 20, 0, 0, 0, TimeSpan.Zero), london));

        // Invalid timezone falls back cleanly to UTC.
        Assert.Equal("UTC", ExplorationSchedule.NormalizeTimezone("Mars/Olympus_Mons"));
        Assert.Equal(TimeZoneInfo.Utc, ExplorationSchedule.ResolveTimeZone("Mars/Olympus_Mons"));
        Assert.Equal("Europe/London", ExplorationSchedule.NormalizeTimezone(null));
        Assert.NotNull(ExplorationSchedule.ResolveTimeZone(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("* * *")]
    [InlineData("* * * * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("*/0 * * * *")]
    [InlineData("*/abc * * * *")]
    [InlineData("10-5 * * * *")]
    [InlineData("1,,2 * * * *")]
    [InlineData("1-2-3 * * * *")]
    [InlineData("foo * * * *")]
    public void Cron_rejects_malformed_expressions(string expression)
    {
        Assert.Throws<ArgumentException>(() => CronSchedule.Parse(expression));
    }

    [Fact]
    public void Builtin_cadence_presets_compute_expected_next_check_times()
    {
        // Friday 2026-06-19 10:00 UTC.
        var friday = new DateTimeOffset(2026, 6, 19, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(friday.AddHours(1), ExplorationSchedule.ComputeSourceNextCheck(friday, "hourly", null, "UTC"));
        Assert.Equal(friday.AddHours(6), ExplorationSchedule.ComputeSourceNextCheck(friday, "every-6h", null, "UTC"));
        Assert.Equal(friday.AddDays(1), ExplorationSchedule.ComputeSourceNextCheck(friday, "daily", null, "UTC"));
        Assert.Equal(new DateTimeOffset(2026, 6, 22, 10, 0, 0, TimeSpan.Zero), ExplorationSchedule.ComputeSourceNextCheck(friday, "weekdays", null, "UTC"));
        Assert.Equal(friday.AddDays(7), ExplorationSchedule.ComputeSourceNextCheck(friday, "weekly", null, "UTC"));
        Assert.Equal(friday.AddMonths(1), ExplorationSchedule.ComputeSourceNextCheck(friday, "monthly", null, "UTC"));
        Assert.Null(ExplorationSchedule.ComputeSourceNextCheck(friday, "manual", null, "UTC"));

        // Tuesday -> Wednesday for weekdays preset.
        var tuesday = new DateTimeOffset(2026, 6, 16, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero), ExplorationSchedule.ComputeSourceNextCheck(tuesday, "weekdays", null, "UTC"));

        // Cron overrides even when cadence is manual.
        Assert.Equal(
            new DateTimeOffset(2026, 6, 20, 2, 0, 0, TimeSpan.Zero),
            ExplorationSchedule.ComputeSourceNextCheck(friday, "manual", "0 2 * * *", "UTC"));
    }

    [Fact]
    public void Url_recheck_policies_compute_expected_next_check_times()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.Null(ExplorationSchedule.ComputeUrlNextCheck(now, "once"));
        Assert.Equal(now.AddDays(1), ExplorationSchedule.ComputeUrlNextCheck(now, "daily"));
        Assert.Equal(now.AddDays(7), ExplorationSchedule.ComputeUrlNextCheck(now, "weekly"));
        Assert.Equal(now.AddMonths(1), ExplorationSchedule.ComputeUrlNextCheck(now, "monthly"));
        Assert.Equal(now, ExplorationSchedule.ComputeUrlNextCheck(now, "always"));
    }

    [Fact]
    public void IsSourceDue_respects_enabled_manual_cron_and_timestamps()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var baseSource = new ExplorationSource(
            "hn", "HN", "https://news.ycombinator.com", "feed", "daily", null, "UTC", "high", 10, true, "", "", null, null, ExplorationSchedule.FormatUtc(now));

        Assert.True(ExplorationSchedule.IsSourceDue(baseSource, now));
        Assert.False(ExplorationSchedule.IsSourceDue(baseSource with { Enabled = false }, now));
        Assert.False(ExplorationSchedule.IsSourceDue(baseSource with { Cadence = "manual" }, now));
        Assert.True(ExplorationSchedule.IsSourceDue(baseSource with { Cadence = "manual", ScheduleCron = "0 2 * * *" }, now));
        Assert.False(ExplorationSchedule.IsSourceDue(baseSource with { NextCheckAt = ExplorationSchedule.FormatUtc(now.AddHours(2)) }, now));
        Assert.True(ExplorationSchedule.IsSourceDue(baseSource with { NextCheckAt = ExplorationSchedule.FormatUtc(now.AddMinutes(-1)) }, now));
        Assert.True(ExplorationSchedule.IsSourceDue(baseSource with { NextCheckAt = "not-a-timestamp" }, now));
    }

    [Fact]
    public void EvaluateUrlCheck_covers_all_six_reasons()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        const string url = "https://example.com/post";

        var neverSeen = ExplorationSchedule.EvaluateUrlCheck(url, null, ExplorationVaultContext.Empty, now);
        Assert.Equal("due", neverSeen.Status);
        Assert.Equal("never_seen", neverSeen.Reason);

        var inVault = ExplorationSchedule.EvaluateUrlCheck(
            url,
            null,
            new ExplorationVaultContext(new Dictionary<string, string>(StringComparer.Ordinal) { [url] = "Resources/Post.md" }, new HashSet<string>(StringComparer.Ordinal)),
            now);
        Assert.Equal("skip", inVault.Status);
        Assert.Equal("in_vault", inVault.Reason);
        Assert.Equal("Resources/Post.md", inVault.VaultNote);

        var starred = ExplorationSchedule.EvaluateUrlCheck(
            url,
            null,
            new ExplorationVaultContext(new Dictionary<string, string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) { url }),
            now);
        Assert.Equal("skip", starred.Status);
        Assert.Equal("starred", starred.Reason);
        Assert.True(starred.Starred);

        var visitedOnce = new ExploredUrl(url, url, "example.com", null, "once", null, ExplorationSchedule.FormatUtc(now.AddDays(-2)), ExplorationSchedule.FormatUtc(now.AddDays(-2)), 1, null, null, "kept", "Resources/Post.md", "good");
        var onceResult = ExplorationSchedule.EvaluateUrlCheck(url, visitedOnce, ExplorationVaultContext.Empty, now);
        Assert.Equal("skip", onceResult.Status);
        Assert.Equal("already_visited_once", onceResult.Reason);
        Assert.Equal(1, onceResult.VisitCount);

        var notDue = visitedOnce with { RecheckPolicy = "daily", NextCheckAt = ExplorationSchedule.FormatUtc(now.AddHours(6)) };
        var notDueResult = ExplorationSchedule.EvaluateUrlCheck(url, notDue, ExplorationVaultContext.Empty, now);
        Assert.Equal("skip", notDueResult.Status);
        Assert.Equal("not_due_yet", notDueResult.Reason);

        var dueAgain = visitedOnce with { RecheckPolicy = "daily", NextCheckAt = ExplorationSchedule.FormatUtc(now.AddMinutes(-5)) };
        var dueResult = ExplorationSchedule.EvaluateUrlCheck(url, dueAgain, ExplorationVaultContext.Empty, now);
        Assert.Equal("due", dueResult.Status);
        Assert.Equal("recheck_due", dueResult.Reason);

        var always = visitedOnce with { RecheckPolicy = "always", NextCheckAt = ExplorationSchedule.FormatUtc(now.AddDays(5)) };
        var alwaysResult = ExplorationSchedule.EvaluateUrlCheck(url, always, ExplorationVaultContext.Empty, now);
        Assert.Equal("due", alwaysResult.Status);
        Assert.Equal("recheck_due", alwaysResult.Reason);
        Assert.True(ExplorationSchedule.IsUrlDue(always, now));
        Assert.False(ExplorationSchedule.IsUrlDue(visitedOnce, now));
    }

    [Fact]
    public void Vocabulary_validation_accepts_known_values_and_rejects_invalid_ones()
    {
        Assert.Equal("feed", ExplorationVocabulary.NormalizeKind(" FEED "));
        Assert.Equal("every-6h", ExplorationVocabulary.NormalizeCadence("Every-6H"));
        Assert.Equal("normal", ExplorationVocabulary.NormalizePriority(null));
        Assert.Equal("high", ExplorationVocabulary.NormalizePriority("HIGH"));
        Assert.Equal("weekly", ExplorationVocabulary.NormalizeRecheckPolicy("WEEKLY"));
        Assert.Null(ExplorationVocabulary.NormalizeOptionalVerdict(" "));
        Assert.Equal("kept", ExplorationVocabulary.NormalizeOptionalVerdict("KEPT"));
        Assert.Equal(10, ExplorationVocabulary.ValidateMaxItems(null));
        Assert.Equal(25, ExplorationVocabulary.ValidateMaxItems(25));
        Assert.Equal("https://news.ycombinator.com", ExplorationVocabulary.NormalizeHttpUrl("https://www.news.ycombinator.com/?utm_source=test"));
        Assert.Equal("news.ycombinator.com", ExplorationVocabulary.ExtractHost("https://news.ycombinator.com"));
        Assert.Equal("hacker-news", ExplorationVocabulary.NormalizeId(null, "Hacker News!"));
        Assert.Equal("custom_1", ExplorationVocabulary.NormalizeId("Custom_1", "ignored"));

        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeKind("podcast"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeCadence("yearly"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizePriority("urgent"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeRecheckPolicy("never"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeOptionalVerdict("unknown"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.ValidateMaxItems(0));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.ValidateMaxItems(501));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeHttpUrl(""));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeHttpUrl("ftp://example.com"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeId("bad id!", "fallback"));
        Assert.Throws<ArgumentException>(() => ExplorationVocabulary.NormalizeId(null, "!!!"));
    }
}
