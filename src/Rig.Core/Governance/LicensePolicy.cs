using System.Globalization;
using Rig.Core.Config;
using Rig.Core.Policy;

namespace Rig.Core.Governance;

/// <summary>Where a dependency is used, which decides the licence tiers it may carry.</summary>
public static class LicenseContexts
{
    /// <summary>In a production dependency tree: redistributed with a published package or served by a deployed app.</summary>
    public const string Shipped = "shipped";

    /// <summary>A build, test or lint tool: nothing of it is in the published artifact.</summary>
    public const string Tooling = "tooling";

    /// <summary>Both, strictest first.</summary>
    public static readonly IReadOnlyList<string> All = [Shipped, Tooling];
}

/// <summary>How a licence fares in a context.</summary>
public enum LicenseStatus
{
    /// <summary>Allowed with no exception.</summary>
    Allowed,

    /// <summary>Allowed only for a package a named exception covers; unknown licences land here too.</summary>
    NeedsException,

    /// <summary>Not allowed in this context, exception or not.</summary>
    Forbidden,
}

/// <summary>What the policy says about one licence string in one context.</summary>
/// <param name="Status">Whether it is allowed, needs an exception, or is forbidden.</param>
/// <param name="Tier">The tier that decided it: a tier name, <c>font_only</c>, <c>data_only</c> or <c>unknown</c>.</param>
/// <param name="Detail">Why, when it is not simply allowed.</param>
public sealed record LicenseRuling(LicenseStatus Status, string Tier, string? Detail);

/// <summary>A named package excepted from the rules.</summary>
/// <param name="Ecosystem">The package ecosystem, such as <c>npm</c>.</param>
/// <param name="Package">The package name, or an fnmatch glob over names.</param>
/// <param name="License">The licence string the package reports.</param>
/// <param name="Context">The context it is approved in. A <c>tooling</c> exception also says a package that sits in a
/// private app's production tree does not reach what the app serves.</param>
/// <param name="Reason">Why it is excepted.</param>
/// <param name="ReviewBy">When to look at it again, if set.</param>
public sealed record LicenseWaiver(string Ecosystem, string Package, string License, string Context, string Reason, DateOnly? ReviewBy)
{
    /// <summary>A stable key: <c>ecosystem:package@license (context)</c>.</summary>
    public string Key => $"{Ecosystem}:{Package}@{License} ({Context})";

    /// <summary>Whether it names <paramref name="name"/> under <paramref name="license"/> in <paramref name="ecosystem"/>, context aside.</summary>
    public bool Names(string ecosystem, string name, string license) =>
        string.Equals(Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase)
        && Glob.Matches(name, Package, windows: false)
        && LicensePolicy.SameLicense(License, license);
}

/// <summary>
/// The dependency licence policy in <c>config/license_policy.json</c>: SPDX ids by tier, which tiers each context
/// allows outright or only with a named exception, the font- and data-only licences, and the exceptions.
/// </summary>
public sealed class LicensePolicy
{
    /// <summary>The file under a rig checkout's <c>config/</c>.</summary>
    public const string FileName = "license_policy.json";

    private const string Unknown = "unknown";

    private readonly Dictionary<string, (string Id, string Tier)> _ids;
    private readonly Dictionary<string, (HashSet<string> Allowed, HashSet<string> WithException)> _contexts;
    private readonly Dictionary<string, string> _fontIds;
    private readonly IReadOnlyList<string> _fontPackages;
    private readonly Dictionary<string, string> _dataIds;
    private readonly HashSet<string> _dataContexts;

    private LicensePolicy(
        string version,
        Dictionary<string, (string Id, string Tier)> ids,
        Dictionary<string, (HashSet<string> Allowed, HashSet<string> WithException)> contexts,
        Dictionary<string, string> fontIds,
        IReadOnlyList<string> fontPackages,
        Dictionary<string, string> dataIds,
        HashSet<string> dataContexts,
        IReadOnlyList<LicenseWaiver> exceptions)
    {
        Version = version;
        _ids = ids;
        _contexts = contexts;
        _fontIds = fontIds;
        _fontPackages = fontPackages;
        _dataIds = dataIds;
        _dataContexts = dataContexts;
        Exceptions = exceptions;
    }

    /// <summary>The file's declared version.</summary>
    public string Version { get; }

    /// <summary>The named exceptions, in file order.</summary>
    public IReadOnlyList<LicenseWaiver> Exceptions { get; }

    /// <summary>The policy in <paramref name="path"/>. Throws <see cref="ConfigLoadException"/> when it is missing or invalid.</summary>
    public static LicensePolicy Load(string path) => From(ConfigLoader.Load(path, EstateConfigJsonContext.Default.LicensePolicyConfig), path);

    /// <summary>The policy in <paramref name="json"/>; <paramref name="source"/> names it in errors.</summary>
    public static LicensePolicy Parse(string json, string source) => From(ConfigLoader.Parse(json, source, EstateConfigJsonContext.Default.LicensePolicyConfig), source);

    /// <summary>Whether two reported licence strings are the same, ignoring case and spacing.</summary>
    public static bool SameLicense(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return string.Equals(Collapse(a), Collapse(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What the policy says about <paramref name="license"/>, an SPDX expression as a package reports it, for
    /// <paramref name="package"/> in <paramref name="context"/>. <c>OR</c> takes the better side, <c>AND</c> the worse;
    /// <c>WITH</c> clauses are ignored and <c>-only</c>, <c>-or-later</c> and <c>+</c> read as the base id. A string
    /// that does not parse, or names an id in no tier, needs an exception.
    /// </summary>
    public LicenseRuling Judge(string package, string license, string context)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(license);
        if (!_contexts.ContainsKey(context))
        {
            throw new ArgumentException($"Unknown context '{context}'.", nameof(context));
        }

        return SpdxExpression.Parse(license) is { } expression
            ? Evaluate(expression, package, context)
            : new(LicenseStatus.NeedsException, Unknown, $"'{license}' is not an SPDX expression");
    }

    /// <summary>The tier an SPDX id is in, or null.</summary>
    public string? TierOf(string id) => id is null ? throw new ArgumentNullException(nameof(id)) : _ids.TryGetValue(Normalise(id), out var found) ? found.Tier : null;

    private static string Collapse(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // MIT stays MIT; LGPL-3.0-or-later, LGPL-3.0-only and LGPL-3.0+ all read as LGPL-3.0.
    private static string Normalise(string id)
    {
        var bare = id.Trim();
        foreach (var suffix in (string[])["-or-later", "-only", "+"])
        {
            if (bare.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                bare = bare[..^suffix.Length];
                break;
            }
        }

        return bare.ToUpperInvariant();
    }

    private static LicensePolicy From(LicensePolicyConfig config, string source)
    {
        ConfigLoadException Invalid(string message) => new(ConfigLoadError.Schema, $"{source}: {message}", source);

        var ids = new Dictionary<string, (string Id, string Tier)>(StringComparer.Ordinal);
        if (config.Tiers is not { Count: > 0 } tiers)
        {
            throw Invalid("no tiers are declared.");
        }

        foreach (var (name, tier) in tiers)
        {
            if (tier.Tier is null)
            {
                throw Invalid($"tier '{name}' has no tier number.");
            }

            foreach (var id in tier.Licenses ?? [])
            {
                if (ids.TryGetValue(Normalise(id), out var other))
                {
                    throw Invalid($"'{id}' is in both tier '{other.Tier}' and tier '{name}'.");
                }

                ids[Normalise(id)] = (id, name);
            }
        }

        var contexts = new Dictionary<string, (HashSet<string> Allowed, HashSet<string> WithException)>(StringComparer.Ordinal);
        foreach (var (name, context) in config.Contexts ?? new Dictionary<string, LicenseContextConfig>())
        {
            if (!LicenseContexts.All.Contains(name, StringComparer.Ordinal))
            {
                throw Invalid($"unknown context '{name}'; expected one of {string.Join(", ", LicenseContexts.All)}.");
            }

            var allowed = new HashSet<string>(context.Allowed ?? [], StringComparer.Ordinal);
            var withException = new HashSet<string>(context.WithException ?? [], StringComparer.Ordinal);
            if (allowed.Concat(withException).FirstOrDefault(tier => !tiers.ContainsKey(tier)) is { } missing)
            {
                throw Invalid($"context '{name}' names unknown tier '{missing}'.");
            }

            contexts[name] = (allowed, withException);
        }

        if (LicenseContexts.All.FirstOrDefault(name => !contexts.ContainsKey(name)) is { } undeclared)
        {
            throw Invalid($"context '{undeclared}' is not declared.");
        }

        var fontIds = (config.FontOnly?.Licenses ?? []).ToDictionary(Normalise, id => id, StringComparer.Ordinal);
        var dataIds = (config.DataOnly?.Licenses ?? []).ToDictionary(Normalise, id => id, StringComparer.Ordinal);
        var dataContexts = new HashSet<string>(config.DataOnly?.Contexts ?? [], StringComparer.Ordinal);
        if (dataContexts.FirstOrDefault(name => !contexts.ContainsKey(name)) is { } badData)
        {
            throw Invalid($"data_only names unknown context '{badData}'.");
        }

        var exceptions = new List<LicenseWaiver>();
        foreach (var (entry, index) in (config.Exceptions ?? []).Select((entry, index) => (entry, index)))
        {
            var at = $"exceptions[{index}]";
            string Required(string? value, string key) => string.IsNullOrWhiteSpace(value) ? throw Invalid($"{at} has no {key}.") : value.Trim();
            var context = Required(entry.Context, "context");
            if (!contexts.ContainsKey(context))
            {
                throw Invalid($"{at} names unknown context '{context}'.");
            }

            DateOnly? reviewBy = null;
            if (entry.ReviewBy is { Length: > 0 } date)
            {
                reviewBy = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed
                    : throw Invalid($"{at} review_by '{date}' is not yyyy-MM-dd.");
            }

            exceptions.Add(new(
                Required(entry.Ecosystem, "ecosystem"),
                Required(entry.Package, "package"),
                Required(entry.License, "license"),
                context,
                Required(entry.Reason, "reason"),
                reviewBy));
        }

        return new(config.Version ?? "0", ids, contexts, fontIds, config.FontOnly?.Packages ?? [], dataIds, dataContexts, exceptions);
    }

    private LicenseRuling Evaluate(SpdxExpression expression, string package, string context) => expression switch
    {
        SpdxExpression.Id id => Leaf(id.Value, package, context),
        SpdxExpression.Both and => Worse(Evaluate(and.Left, package, context), Evaluate(and.Right, package, context)),
        SpdxExpression.Either or => Better(Evaluate(or.Left, package, context), Evaluate(or.Right, package, context)),
        _ => throw new InvalidOperationException("Unreachable."),
    };

    private static LicenseRuling Worse(LicenseRuling a, LicenseRuling b) => b.Status > a.Status ? b : a;

    private static LicenseRuling Better(LicenseRuling a, LicenseRuling b) => b.Status < a.Status ? b : a;

    private LicenseRuling Leaf(string id, string package, string context)
    {
        var key = Normalise(id);
        if (_fontIds.TryGetValue(key, out var font) && !_fontPackages.Any(pattern => Glob.Matches(package, pattern, windows: false)))
        {
            return new(LicenseStatus.NeedsException, "font_only", $"{font} is for font packages only");
        }

        if (_dataIds.TryGetValue(key, out var data))
        {
            return _dataContexts.Contains(context)
                ? new(LicenseStatus.Allowed, "data_only", null)
                : new(LicenseStatus.NeedsException, "data_only", $"{data} is a data licence, allowed only for {string.Join(", ", _dataContexts.Order(StringComparer.Ordinal))}");
        }

        if (!_ids.TryGetValue(key, out var known))
        {
            return new(LicenseStatus.NeedsException, Unknown, $"'{id}' is in no tier");
        }

        var (allowed, withException) = _contexts[context];
        return allowed.Contains(known.Tier)
            ? new(LicenseStatus.Allowed, known.Tier, null)
            : withException.Contains(known.Tier)
                ? new(LicenseStatus.NeedsException, known.Tier, $"{known.Id} is {known.Tier}: {context} needs a named exception")
                : new(LicenseStatus.Forbidden, known.Tier, $"{known.Id} is {known.Tier}: not allowed in {context}");
    }
}

/// <summary>An SPDX licence expression: ids joined by <c>AND</c> and <c>OR</c>, with parentheses.</summary>
internal abstract record SpdxExpression
{
    private SpdxExpression()
    {
    }

    /// <summary>
    /// <paramref name="text"/> parsed, or null when it is not an expression. <c>AND</c> binds tighter than <c>OR</c>; the
    /// operators are read in any case, as npm metadata writes <c>MIT and ISC</c>; <c>WITH</c> and its exception are dropped.
    /// </summary>
    public static SpdxExpression? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = Tokens(text);
        var at = 0;
        var parsed = ParseOr(tokens, ref at);
        return parsed is not null && at == tokens.Count ? parsed : null;
    }

    private static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        void Flush()
        {
            if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                _ = current.Clear();
            }
        }

        foreach (var c in text)
        {
            if (c is '(' or ')')
            {
                Flush();
                tokens.Add(c.ToString());
            }
            else if (char.IsWhiteSpace(c))
            {
                Flush();
            }
            else
            {
                _ = current.Append(c);
            }
        }

        Flush();
        return tokens;
    }

    private static bool IsKeyword(string token, string keyword) => string.Equals(token, keyword, StringComparison.OrdinalIgnoreCase);

    private static SpdxExpression? ParseOr(List<string> tokens, ref int at)
    {
        var left = ParseAnd(tokens, ref at);
        while (left is not null && at < tokens.Count && IsKeyword(tokens[at], "OR"))
        {
            at++;
            left = ParseAnd(tokens, ref at) is { } right ? new Either(left, right) : null;
        }

        return left;
    }

    private static SpdxExpression? ParseAnd(List<string> tokens, ref int at)
    {
        var left = Atom(tokens, ref at);
        while (left is not null && at < tokens.Count && IsKeyword(tokens[at], "AND"))
        {
            at++;
            left = Atom(tokens, ref at) is { } right ? new Both(left, right) : null;
        }

        return left;
    }

    private static SpdxExpression? Atom(List<string> tokens, ref int at)
    {
        if (at >= tokens.Count)
        {
            return null;
        }

        var token = tokens[at++];
        if (token == "(")
        {
            var inner = ParseOr(tokens, ref at);
            if (inner is null || at >= tokens.Count || tokens[at] != ")")
            {
                return null;
            }

            at++;
            return inner;
        }

        if (token == ")" || IsKeyword(token, "AND") || IsKeyword(token, "OR") || IsKeyword(token, "WITH"))
        {
            return null;
        }

        if (at < tokens.Count && IsKeyword(tokens[at], "WITH"))
        {
            at += 2;
            if (at > tokens.Count)
            {
                return null;
            }
        }

        return new Id(token);
    }

    /// <summary>One licence id.</summary>
    /// <param name="Value">The id as written.</param>
    public sealed record Id(string Value) : SpdxExpression;

    /// <summary>Both sides apply.</summary>
    /// <param name="Left">The left side.</param>
    /// <param name="Right">The right side.</param>
    public sealed record Both(SpdxExpression Left, SpdxExpression Right) : SpdxExpression;

    /// <summary>Either side may be chosen.</summary>
    /// <param name="Left">The left side.</param>
    /// <param name="Right">The right side.</param>
    public sealed record Either(SpdxExpression Left, SpdxExpression Right) : SpdxExpression;
}
