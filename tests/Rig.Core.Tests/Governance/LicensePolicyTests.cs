using Rig.Core.Config;
using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary><see cref="LicensePolicy"/>: loading and validating the policy, and judging licence expressions per context.</summary>
public sealed class LicensePolicyTests
{
    /// <summary>A small policy shaped like <c>config/license_policy.json</c>.</summary>
    internal const string Policy = """
        {
          "version": "9.9.9",
          "tiers": {
            "permissive": {"tier": 1, "licenses": ["MIT", "Apache-2.0", "BSD-3-Clause", "ISC", "OFL-1.1"]},
            "weak_copyleft": {"tier": 2, "licenses": ["MPL-2.0", "LGPL-3.0"]},
            "strong_copyleft": {"tier": 3, "licenses": ["GPL-3.0"]},
            "fee_gated": {"tier": 4, "licenses": ["Acme-Commercial"]}
          },
          "contexts": {
            "shipped": {"allowed": ["permissive"], "with_exception": ["weak_copyleft"]},
            "tooling": {"allowed": ["permissive", "weak_copyleft"], "with_exception": ["strong_copyleft"]}
          },
          "font_only": {"licenses": ["OFL-1.1"], "packages": ["@fontsource/*"]},
          "data_only": {"licenses": ["CC-BY-4.0"], "contexts": ["tooling"]},
          "exceptions": [
            {"ecosystem": "npm", "package": "lightningcss-*", "license": "MPL-2.0", "context": "tooling", "reason": "build binary"},
            {"ecosystem": "npm", "package": "native-lib", "license": "LGPL-3.0-or-later", "context": "tooling", "reason": "app-only", "review_by": "2026-01-31"},
            {"ecosystem": "npm", "package": "mystery", "license": "UNLICENSED", "context": "shipped", "reason": "vendor said so"},
            {"ecosystem": "npm", "package": "never-installed", "license": "MIT", "context": "tooling", "reason": "stale on purpose"}
          ]
        }
        """;

    private static readonly LicensePolicy Parsed = LicensePolicy.Parse(Policy, "test");

    [Theory]
    [InlineData("left-pad", "MIT", "shipped", LicenseStatus.Allowed, "permissive")]
    [InlineData("lib", "MPL-2.0", "shipped", LicenseStatus.NeedsException, "weak_copyleft")]
    [InlineData("lib", "MPL-2.0", "tooling", LicenseStatus.Allowed, "weak_copyleft")]
    [InlineData("lib", "LGPL-3.0-or-later", "tooling", LicenseStatus.Allowed, "weak_copyleft")]
    [InlineData("lib", "GPL-3.0-only", "shipped", LicenseStatus.Forbidden, "strong_copyleft")]
    [InlineData("lib", "GPL-3.0+", "tooling", LicenseStatus.NeedsException, "strong_copyleft")]
    [InlineData("lib", "Acme-Commercial", "tooling", LicenseStatus.Forbidden, "fee_gated")]
    [InlineData("lib", "MIT OR GPL-3.0", "shipped", LicenseStatus.Allowed, "permissive")]
    [InlineData("lib", "MIT AND GPL-3.0", "shipped", LicenseStatus.Forbidden, "strong_copyleft")]
    [InlineData("lib", "MIT and ISC", "shipped", LicenseStatus.Allowed, "permissive")]
    [InlineData("lib", "(MIT OR Apache-2.0) AND MPL-2.0", "shipped", LicenseStatus.NeedsException, "weak_copyleft")]
    [InlineData("lib", "Apache-2.0 WITH LLVM-exception", "shipped", LicenseStatus.Allowed, "permissive")]
    [InlineData("@fontsource/inter", "OFL-1.1", "shipped", LicenseStatus.Allowed, "permissive")]
    [InlineData("lib", "OFL-1.1", "shipped", LicenseStatus.NeedsException, "font_only")]
    [InlineData("caniuse-lite", "CC-BY-4.0", "tooling", LicenseStatus.Allowed, "data_only")]
    [InlineData("caniuse-lite", "CC-BY-4.0", "shipped", LicenseStatus.NeedsException, "data_only")]
    [InlineData("lib", "UNLICENSED", "shipped", LicenseStatus.NeedsException, "unknown")]
    [InlineData("lib", "SEE LICENSE IN LICENSE.md", "tooling", LicenseStatus.NeedsException, "unknown")]
    [InlineData("lib", "(MIT", "tooling", LicenseStatus.NeedsException, "unknown")]
    [InlineData("lib", "MIT OR", "tooling", LicenseStatus.NeedsException, "unknown")]
    [InlineData("lib", "", "tooling", LicenseStatus.NeedsException, "unknown")]
    public void Licences_are_judged_by_tier_in_their_context(string package, string license, string context, LicenseStatus status, string tier)
    {
        var ruling = Parsed.Judge(package, license, context);

        Assert.Equal((status, tier), (ruling.Status, ruling.Tier));
        Assert.Equal(status == LicenseStatus.Allowed, ruling.Detail is null);
    }

    [Fact]
    public void An_undeclared_context_is_refused() =>
        Assert.Throws<ArgumentException>(() => Parsed.Judge("lib", "MIT", "vendored"));

    [Fact]
    public void Exceptions_are_read_with_their_review_date_and_match_by_glob_and_licence()
    {
        var lightning = Parsed.Exceptions[0];

        Assert.Equal("9.9.9", Parsed.Version);
        Assert.Equal(new DateOnly(2026, 1, 31), Parsed.Exceptions[1].ReviewBy);
        Assert.True(lightning.Names("npm", "lightningcss-linux-x64-gnu", "mpl-2.0"));
        Assert.False(lightning.Names("npm", "lightningcss", "MPL-2.0"));
        Assert.False(lightning.Names("npm", "lightningcss-darwin-arm64", "MIT"));
        Assert.False(lightning.Names("nuget", "lightningcss-darwin-arm64", "MPL-2.0"));
        Assert.Equal("npm:lightningcss-*@MPL-2.0 (tooling)", lightning.Key);
    }

    [Fact]
    public void The_checked_in_policy_loads_with_its_seeded_exceptions()
    {
        var policy = LicensePolicy.Load(Path.Join(Path.GetDirectoryName(RepoTemp.Root)!, "config", LicensePolicy.FileName));

        Assert.Equal(
            ["lightningcss", "lightningcss-*", "axe-core", "@axe-core/playwright", "@img/sharp-libvips-*", "caniuse-lite"],
            policy.Exceptions.Select(e => e.Package));
        Assert.Equal("weak_copyleft", policy.TierOf("MPL-2.0"));
        Assert.Equal(LicenseStatus.Allowed, policy.Judge("@fontsource-variable/inter", "OFL-1.1", LicenseContexts.Shipped).Status);
    }

    [Theory]
    [InlineData("\"tiers\": {\"permissive\": {\"tier\": 1, \"licenses\": [\"MIT\"]}", "\"tiers\": {\"permissive\": {\"tier\": 1, \"licenses\": [\"MIT\"]}, \"other\": {\"tier\": 5, \"licenses\": [\"mit\"]}", "'mit' is in both")]
    [InlineData("\"tooling\": {\"allowed\": [\"permissive\"]}", "\"tooling\": {\"allowed\": [\"permisive\"]}", "unknown tier 'permisive'")]
    [InlineData("\"tooling\": {\"allowed\": [\"permissive\"]}", "\"vendored\": {\"allowed\": [\"permissive\"]}", "unknown context 'vendored'")]
    [InlineData("\"reason\": \"why\"", "\"reason\": \" \"", "exceptions[0] has no reason")]
    [InlineData("\"context\": \"tooling\", \"reason\"", "\"context\": \"vendored\", \"reason\"", "exceptions[0] names unknown context 'vendored'")]
    [InlineData("\"reason\": \"why\"", "\"reason\": \"why\", \"review_by\": \"31/01/2026\"", "review_by '31/01/2026' is not yyyy-MM-dd")]
    [InlineData("\"data_only\": {\"licenses\": [], \"contexts\": [\"tooling\"]}", "\"data_only\": {\"licenses\": [], \"contexts\": [\"served\"]}", "data_only names unknown context 'served'")]
    [InlineData("\"tier\": 1, ", "", "tier 'permissive' has no tier number")]
    public void An_invalid_policy_fails_to_load_naming_the_problem(string from, string to, string expected)
    {
        const string valid = """
            {
              "tiers": {"permissive": {"tier": 1, "licenses": ["MIT"]}},
              "contexts": {"shipped": {"allowed": ["permissive"]}, "tooling": {"allowed": ["permissive"]}},
              "data_only": {"licenses": [], "contexts": ["tooling"]},
              "exceptions": [{"ecosystem": "npm", "package": "x", "license": "MIT", "context": "tooling", "reason": "why"}]
            }
            """;
        Assert.NotNull(LicensePolicy.Parse(valid, "valid"));
        Assert.Contains(from, valid, StringComparison.Ordinal);

        var error = Assert.Throws<ConfigLoadException>(() => LicensePolicy.Parse(valid.Replace(from, to, StringComparison.Ordinal), "policy.json"));

        Assert.Equal(ConfigLoadError.Schema, error.Kind);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_policy_without_tiers_or_without_a_context_fails_to_load()
    {
        var noTiers = Assert.Throws<ConfigLoadException>(() => LicensePolicy.Parse("{\"contexts\": {}}", "p"));
        var noTooling = Assert.Throws<ConfigLoadException>(() => LicensePolicy.Parse(
            "{\"tiers\": {\"permissive\": {\"tier\": 1}}, \"contexts\": {\"shipped\": {\"allowed\": [\"permissive\"]}}}", "p"));

        Assert.Contains("no tiers", noTiers.Message, StringComparison.Ordinal);
        Assert.Contains("context 'tooling' is not declared", noTooling.Message, StringComparison.Ordinal);
    }
}
