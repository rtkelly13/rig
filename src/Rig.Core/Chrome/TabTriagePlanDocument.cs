using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rig.Core.Text;

namespace Rig.Core.Chrome;

/// <summary>Canonical action verbs accepted in a Chrome tab triage plan.</summary>
public static class TabPlanActions
{
    /// <summary>Close the tab in Chrome and record <c>closed</c>.</summary>
    public const string Close = "close";

    /// <summary>Close the tab in Chrome and ingest it into <c>rig.db</c> as <c>recovered</c> for later lookup.</summary>
    public const string Recover = "recover";

    /// <summary>Close the tab in Chrome and record <c>dropped</c> without cluttering recovery history.</summary>
    public const string Discard = "discard";

    /// <summary>Queue the tab for the Obsidian vault capture ledger and keep it open.</summary>
    public const string VaultQueue = "vault_queue";

    /// <summary>Queue the tab for the Obsidian vault capture ledger and close it in Chrome.</summary>
    public const string VaultQueueAndClose = "vault_queue_and_close";

    /// <summary>Mark the tab kept so future runs do not auto-close it.</summary>
    public const string Keep = "keep";

    /// <summary>Defer the tab from active triage.</summary>
    public const string Snooze = "snooze";

    /// <summary>Drop the tab as not worth saving or vaulting.</summary>
    public const string Drop = "drop";

    /// <summary>Reset a kept/snoozed disposition back to open.</summary>
    public const string Resume = "resume";

    /// <summary>Explicit no-op (undecided / left for review).</summary>
    public const string Review = "review";

    /// <summary>Normalizes aliases (<c>noop</c>, <c>skip</c>) and validates the action verb.</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("Each plan action must specify an `action` value.");
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            Close => Close,
            Recover or "recovered" => Recover,
            Discard or "discarded" => Discard,
            VaultQueue => VaultQueue,
            VaultQueueAndClose => VaultQueueAndClose,
            Keep or "kept" => Keep,
            Snooze or "snoozed" => Snooze,
            Drop or "dropped" => Drop,
            Resume or "resumed" => Resume,
            Review or "noop" or "skip" or "none" => Review,
            var other => throw new ArgumentException($"Unsupported plan action '{other}'. Expected one of: close, recover, discard, vault_queue, vault_queue_and_close, keep, snooze, drop, resume, review."),
        };
    }

    /// <summary>Whether the action mutates Chrome or SQLite state (anything other than <see cref="Review"/>).</summary>
    public static bool IsExecutable(string normalizedAction) => normalizedAction != Review;

    /// <summary>Whether the action closes the tab in Chrome.</summary>
    public static bool ClosesTab(string normalizedAction) => normalizedAction is Close or Recover or Discard or VaultQueueAndClose;

    /// <summary>Whether the action queues the tab for the Obsidian vault capture ledger.</summary>
    public static bool QueuesForVault(string normalizedAction) => normalizedAction is VaultQueue or VaultQueueAndClose;
}

/// <summary>
/// One entry in a structured Chrome tab triage plan (<c>rig triage tabs plan</c> / <c>apply</c>).
/// Hand-authored or agent-edited plans only need <see cref="Action"/> plus either <see cref="TabKey"/> or <see cref="Url"/>.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Plan JSON preserves raw Chrome URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Plan JSON preserves raw Chrome URL text.")]
public sealed record TabPlanEntry(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("tab_key")] string? TabKey = null,
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("profile")] string? Profile = null,
    [property: JsonPropertyName("window_handle")] long? WindowHandle = null,
    [property: JsonPropertyName("runtime_id")] string? RuntimeId = null,
    [property: JsonPropertyName("bucket")] string? Bucket = null,
    [property: JsonPropertyName("category")] string? Category = null,
    [property: JsonPropertyName("idle_minutes")] int? IdleMinutes = null,
    [property: JsonPropertyName("open_minutes")] int? OpenMinutes = null,
    [property: JsonPropertyName("idle_source")] string? IdleSource = null,
    [property: JsonPropertyName("protected")] bool? Protected = null,
    [property: JsonPropertyName("suggested_action")] string? SuggestedAction = null,
    [property: JsonPropertyName("suggested_folder")] string? SuggestedFolder = null,
    [property: JsonPropertyName("vault_note")] string? VaultNote = null,
    [property: JsonPropertyName("bookmark_folder")] string? BookmarkFolder = null,
    [property: JsonPropertyName("starred")] bool? Starred = null,
    [property: JsonPropertyName("reason")] string? Reason = null,
    [property: JsonPropertyName("note")] string? Note = null,
    [property: JsonPropertyName("signals")] IReadOnlyList<string>? Signals = null);

/// <summary>
/// Versioned structured plan document emitted by <c>rig triage tabs plan</c> and consumed by <c>rig triage tabs apply</c>.
/// </summary>
public sealed record TabTriagePlanDocument(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("generated_at")] string? GeneratedAt,
    [property: JsonPropertyName("idle_minutes")] int? IdleMinutes,
    [property: JsonPropertyName("summary")] TabTriageSummary? Summary,
    [property: JsonPropertyName("actions")] IReadOnlyList<TabPlanEntry> Actions)
{
    /// <summary>The current plan schema version.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>Per-entry outcome produced when applying (or dry-running) a <see cref="TabTriagePlanDocument"/>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054", Justification = "Outcome JSON preserves raw Chrome URL text.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Outcome JSON preserves raw Chrome URL text.")]
public sealed record TabPlanApplyOutcome(
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("tab_key")] string? TabKey,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("suggested_folder")] string? SuggestedFolder = null);

/// <summary>Structured result of <c>rig triage tabs apply</c>.</summary>
public sealed record TabPlanApplyResult(
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("total_actions")] int TotalActions,
    [property: JsonPropertyName("closed")] int Closed,
    [property: JsonPropertyName("already_closed")] int AlreadyClosed,
    [property: JsonPropertyName("vault_queued")] int VaultQueued,
    [property: JsonPropertyName("updated")] int Updated,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("refused")] int Refused,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("ledger_path")] string? LedgerPath,
    [property: JsonPropertyName("ledger_rows")] int LedgerRows,
    [property: JsonPropertyName("outcomes")] IReadOnlyList<TabPlanApplyOutcome> Outcomes,
    [property: JsonPropertyName("feed_path")] string? FeedPath = null)
{
    /// <summary>Whether any action failed or was refused.</summary>
    [JsonIgnore]
    public bool HasProblems => Failed > 0 || Refused > 0;
}

/// <summary>Builds, serializes, parses, and validates <see cref="TabTriagePlanDocument"/> instances.</summary>
public static class TabTriagePlanCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Projects a classified <see cref="TabTriagePlan"/> into a versioned plan document.</summary>
    public static TabTriagePlanDocument FromClassified(
        TabTriagePlan plan,
        DateTimeOffset generatedAt,
        int idleMinutes,
        bool proposeVault = false,
        bool actionableOnly = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var entries = new List<TabPlanEntry>(plan.Tabs.Count);
        foreach (var tab in plan.Tabs)
        {
            var suggestedAction = tab.Bucket switch
            {
                TabBuckets.AutoClose when tab.Category is "rule-recover" or "stale-idle" => TabPlanActions.Recover,
                TabBuckets.AutoClose when tab.Category is "rule-discard" => TabPlanActions.Discard,
                TabBuckets.AutoClose => TabPlanActions.Close,
                TabBuckets.VaultCandidate => TabPlanActions.VaultQueue,
                TabBuckets.Protected => TabPlanActions.Keep,
                _ when tab.Category is "rule-keep" => TabPlanActions.Keep,
                _ => TabPlanActions.Review,
            };

            var action = tab.Bucket switch
            {
                TabBuckets.AutoClose when tab.Category is "rule-recover" or "stale-idle" => TabPlanActions.Recover,
                TabBuckets.AutoClose when tab.Category is "rule-discard" => TabPlanActions.Discard,
                TabBuckets.AutoClose => TabPlanActions.Close,
                TabBuckets.VaultCandidate when proposeVault => TabPlanActions.VaultQueue,
                _ => TabPlanActions.Review,
            };

            if (actionableOnly && !TabPlanActions.IsExecutable(action))
            {
                continue;
            }

            entries.Add(new TabPlanEntry(
                Action: action,
                TabKey: tab.TabKey,
                Url: tab.Url,
                Title: tab.Title,
                Profile: tab.Profile,
                WindowHandle: tab.WindowHandle,
                RuntimeId: tab.RuntimeIdText,
                Bucket: tab.Bucket,
                Category: tab.Category,
                IdleMinutes: tab.IdleMinutes,
                OpenMinutes: tab.OpenMinutes,
                IdleSource: tab.IdleSource,
                Protected: tab.Bucket == TabBuckets.Protected,
                SuggestedAction: suggestedAction,
                SuggestedFolder: tab.SuggestedFolder,
                VaultNote: tab.VaultNote,
                BookmarkFolder: tab.BookmarkFolder,
                Starred: tab.Starred,
                Reason: tab.Reason,
                Note: string.Empty,
                Signals: tab.Signals));
        }

        return new TabTriagePlanDocument(
            SchemaVersion: TabTriagePlanDocument.CurrentSchemaVersion,
            GeneratedAt: generatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            IdleMinutes: idleMinutes,
            Summary: plan.Summary,
            Actions: entries);
    }

    /// <summary>Serializes <paramref name="document"/> as formatted UTF-8 JSON.</summary>
    public static string Serialize(TabTriagePlanDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    /// <summary>Serializes <paramref name="result"/> as formatted UTF-8 JSON.</summary>
    public static string SerializeResult(TabPlanApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    /// <summary>
    /// Parses and strictly validates a triage plan in any of four jq/agent-friendly JSON shapes:
    /// (1) a full plan document <c>{"schema_version":1,"actions":[...]}</c>,
    /// (2) a bare JSON array <c>[{...}, ...]</c> (e.g. <c>jq '[.actions[] | ...]'</c>),
    /// (3) a single action object <c>{"url":"...","action":"close"}</c>, or
    /// (4) concatenated JSON / NDJSON action objects (e.g. <c>jq '.actions[] | select(...) | .action = "close"'</c>).
    /// </summary>
    /// <exception cref="ArgumentException">The JSON is malformed, uses an unknown schema version, or contains invalid/conflicting actions.</exception>
    public static TabTriagePlanDocument Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Plan JSON is empty.", nameof(json));
        }

        var trimmed = json.Trim();
        TabTriagePlanDocument parsed;
        if (trimmed[0] == '[')
        {
            List<TabPlanEntry>? list;
            try
            {
                list = JsonSerializer.Deserialize<List<TabPlanEntry>>(trimmed, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Invalid plan JSON array: {ex.Message}", nameof(json), ex);
            }

            parsed = new TabTriagePlanDocument(TabTriagePlanDocument.CurrentSchemaVersion, null, null, null, list ?? []);
        }
        else
        {
            parsed = ParseObjectsOrDocument(trimmed, json);
        }

        // Allow omitting schema_version in minimal agent-authored plans (defaults to 0 -> 1).
        var version = parsed.SchemaVersion == 0 ? TabTriagePlanDocument.CurrentSchemaVersion : parsed.SchemaVersion;
        if (version != TabTriagePlanDocument.CurrentSchemaVersion)
        {
            throw new ArgumentException(
                $"Unsupported plan schema_version {version}; expected {TabTriagePlanDocument.CurrentSchemaVersion}.",
                nameof(json));
        }

        if (parsed.Actions is null)
        {
            throw new ArgumentException("Plan JSON must include an `actions` array.", nameof(json));
        }

        var normalized = new List<TabPlanEntry>(parsed.Actions.Count);
        var seenTabKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var seenUrlTargets = new Dictionary<(string UrlKey, string Profile), string>();
        for (var index = 0; index < parsed.Actions.Count; index++)
        {
            var entry = parsed.Actions[index];
            if (entry is null)
            {
                throw new ArgumentException($"Plan entry at actions[{index}] is null.", nameof(json));
            }

            if (string.IsNullOrWhiteSpace(entry.TabKey) && string.IsNullOrWhiteSpace(entry.Url))
            {
                throw new ArgumentException($"Plan entry at actions[{index}] must provide `tab_key` or `url`.", nameof(json));
            }

            var action = TabPlanActions.Normalize(entry.Action);
            if (!string.IsNullOrWhiteSpace(entry.TabKey))
            {
                var key = entry.TabKey.Trim();
                if (seenTabKeys.TryGetValue(key, out var priorAction) && priorAction != action)
                {
                    throw new ArgumentException(
                        $"Conflicting actions for '{key}': '{priorAction}' and '{action}'.",
                        nameof(json));
                }

                seenTabKeys[key] = action;
            }
            else
            {
                var urlKey = UrlNormalization.TryNormalizeWithPort(entry.Url) is { Length: > 0 } norm
                    ? norm
                    : entry.Url!.Trim();
                var profileKey = string.IsNullOrWhiteSpace(entry.Profile)
                    ? "*"
                    : entry.Profile.Trim().ToLowerInvariant();
                var targetKey = (urlKey, profileKey);
                if (seenUrlTargets.TryGetValue(targetKey, out var priorAction) && priorAction != action)
                {
                    throw new ArgumentException(
                        $"Conflicting actions for '{urlKey}' (profile '{profileKey}'): '{priorAction}' and '{action}'.",
                        nameof(json));
                }

                if (profileKey == "*")
                {
                    foreach (var existing in seenUrlTargets)
                    {
                        if (existing.Key.UrlKey == urlKey && existing.Value != action)
                        {
                            throw new ArgumentException(
                                $"Conflicting actions for '{urlKey}': '{existing.Value}' and '{action}'.",
                                nameof(json));
                        }
                    }
                }
                else if (seenUrlTargets.TryGetValue((urlKey, "*"), out var wildcardAction) && wildcardAction != action)
                {
                    throw new ArgumentException(
                        $"Conflicting actions for '{urlKey}': '{wildcardAction}' and '{action}'.",
                        nameof(json));
                }

                seenUrlTargets[targetKey] = action;
            }

            normalized.Add(entry with { Action = action });
        }

        return parsed with { SchemaVersion = version, Actions = normalized };
    }

    private static TabTriagePlanDocument ParseObjectsOrDocument(string trimmed, string originalParam)
    {
        var objects = ReadTopLevelJsonObjects(trimmed, originalParam);
        if (objects.Count == 1)
        {
            var single = objects[0];
            if (single.TryGetProperty("actions", out _) || single.TryGetProperty("schema_version", out _))
            {
                try
                {
                    var doc = single.Deserialize<TabTriagePlanDocument>(JsonOptions);
                    return doc ?? throw new ArgumentException("Plan JSON decoded to null.", nameof(originalParam));
                }
                catch (JsonException ex)
                {
                    throw new ArgumentException($"Invalid plan JSON: {ex.Message}", nameof(originalParam), ex);
                }
            }
        }

        var entries = new List<TabPlanEntry>(objects.Count);
        foreach (var obj in objects)
        {
            try
            {
                var entry = obj.Deserialize<TabPlanEntry>(JsonOptions);
                if (entry is not null)
                {
                    entries.Add(entry);
                }
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Invalid plan entry JSON: {ex.Message}", nameof(originalParam), ex);
            }
        }

        return new TabTriagePlanDocument(TabTriagePlanDocument.CurrentSchemaVersion, null, null, null, entries);
    }

    private static List<JsonElement> ReadTopLevelJsonObjects(string text, string originalParam)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var items = new List<JsonElement>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            while (offset < bytes.Length && bytes[offset] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                offset++;
            }

            if (offset >= bytes.Length)
            {
                break;
            }

            var reader = new Utf8JsonReader(bytes.AsSpan(offset), isFinalBlock: true, state: default);
            try
            {
                using var doc = JsonDocument.ParseValue(ref reader);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("Expected a JSON plan object, array, or stream of action objects.", nameof(originalParam));
                }

                items.Add(doc.RootElement.Clone());
                offset += (int)reader.BytesConsumed;
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Invalid plan JSON: {ex.Message}", nameof(originalParam), ex);
            }
        }

        if (items.Count == 0)
        {
            throw new ArgumentException("Plan JSON is empty.", nameof(originalParam));
        }

        return items;
    }
}
