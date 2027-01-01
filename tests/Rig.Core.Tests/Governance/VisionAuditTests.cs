using System.Text.Json.Nodes;
using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary>The VISION.md and shared opening-hook audit: Proofmark pattern, drift detection, preamble handling, and docs overview alignment.</summary>
public sealed class VisionAuditTests : IDisposable
{
    private const string SharedHook =
        "Proofmark is an executable specification engine for .NET: one-line claims about your code's behaviour, written beside it, run as tests when you build.";

    private const string ProofmarkVision = """
        # Vision

        > Proofmark is an executable specification engine for .NET: one-line claims about your code's behaviour, written beside
        > it, run as tests when you build.

        ## Principles

        - Every claim runs.

        """;

    private const string ProofmarkReadme = """
        [![AI Assisted](https://img.shields.io/badge/development-AI%20assisted-792ee5.svg)](AI_POLICY.md)

        ![Proofmark](assets/proofmark.svg)

        # Proofmark

        Proofmark is an executable specification engine for .NET: one-line claims about your code's behaviour, written beside
        it, run as tests when you build. [VISION.md](VISION.md) says what it is for.

        ## Build

        Run `dotnet test`.

        """;

    private const string ProofmarkOverview = """
        # Overview

        Proofmark is an executable specification engine for .NET: one-line claims about your code's behaviour, written beside
        it, run as tests when you build. [Vision](../VISION.md) says what it is for.

        ## Layers

        Details here.

        """;

    private readonly TempDir _dir = new();

    private string Repo => _dir.Path;

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Proofmark_pattern_with_blockquote_badges_and_docs_overview_is_clean()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", ProofmarkReadme);
        Write("docs/01-overview.md", ProofmarkOverview);

        var result = VisionAudit.Audit(Repo);

        Assert.False(result.Failed);
        Assert.False(result.HasWarnings);
        Assert.Empty(result.Findings);
        Assert.Equal(SharedHook, result.Hook);
        Assert.Equal("docs/01-overview.md", result.DocsOverview);
        Assert.Equal(Path.GetFileName(Repo), result.Repo);
    }

    [Fact]
    public void Plain_paragraph_hook_in_vision_and_different_line_wrapping_pass()
    {
        Write("VISION.md", "# Vision\n\nMyTool keeps local repositories tidy and safe to reclaim.\n\n## Goals\n");
        Write("README.md", "# MyTool\n\nMyTool keeps local repositories\ntidy and safe to reclaim. See [VISION.md](./VISION.md).\n");

        var result = VisionAudit.Audit(Repo);

        Assert.Empty(result.Findings);
        Assert.Equal("MyTool keeps local repositories tidy and safe to reclaim.", result.Hook);
        Assert.Null(result.DocsOverview);
    }

    [Fact]
    public void Missing_vision_and_missing_readme_are_both_reported_as_errors()
    {
        var result = VisionAudit.Audit(Repo);

        Assert.True(result.Failed);
        Assert.Null(result.Hook);
        Assert.Equal(["vision-missing", "readme-missing"], result.Findings.Select(f => f.Check));
        Assert.All(result.Findings, f => Assert.Equal(VisionSeverity.Error, f.Severity));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# Vision\n\n## Principles\n\n- Fast\n")]
    [InlineData("# Vision\n\n```text\ncode first\n```\n")]
    [InlineData("# Vision\n\n- bullet first\n")]
    [InlineData("# Vision\n\n> [!NOTE]\n> Only an alert, not a hook.\n\n## Goals\n")]
    public void Vision_without_opening_hook_reports_vision_hook_missing(string visionContent)
    {
        Write("VISION.md", visionContent);
        Write("README.md", ProofmarkReadme);

        var result = VisionAudit.Audit(Repo);

        Assert.True(result.Failed);
        Assert.Null(result.Hook);
        Assert.Contains(result.Findings, f => f.Check == "vision-hook-missing" && f.Path == "VISION.md" && f.Severity == VisionSeverity.Error);
    }

    [Fact]
    public void Readme_without_opening_hook_reports_readme_hook_missing()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", "# Proofmark\n\n## Build\n\nSee [VISION.md](VISION.md).\n");

        var result = VisionAudit.Audit(Repo);

        Assert.True(result.Failed);
        var finding = Assert.Single(result.Findings);
        Assert.Equal(("readme-hook-missing", VisionSeverity.Error, "README.md"), (finding.Check, finding.Severity, finding.Path));
    }

    [Fact]
    public void Readme_hook_drift_reports_error_with_starting_line()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", "# Proofmark\n\nA completely different opening paragraph. [VISION.md](VISION.md)\n");

        var result = VisionAudit.Audit(Repo);

        Assert.True(result.Failed);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("readme-hook-drift", finding.Check);
        Assert.Equal(VisionSeverity.Error, finding.Severity);
        Assert.Equal("README.md", finding.Path);
        Assert.Equal(3, finding.Line);
    }

    [Fact]
    public void Missing_vision_link_in_readme_and_docs_overview_are_warnings()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", $"# Proofmark\n\n{SharedHook}\n");
        Write("docs/01-overview.md", $"# Overview\n\n{SharedHook}\n");

        var result = VisionAudit.Audit(Repo);

        Assert.False(result.Failed);
        Assert.True(result.HasWarnings);
        Assert.Equal(["readme-vision-link", "docs-overview-vision-link"], result.Findings.Select(f => f.Check));
        Assert.All(result.Findings, f => Assert.Equal(VisionSeverity.Warn, f.Severity));
    }

    [Fact]
    public void Docs_overview_hook_drift_and_missing_hook_are_errors()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", ProofmarkReadme);
        Write("docs/README.md", "# Docs\n\nDrifted overview text. [Vision](../VISION.md)\n");

        var drifted = VisionAudit.Audit(Repo);
        Assert.True(drifted.Failed);
        Assert.Equal("docs/README.md", drifted.DocsOverview);
        var driftFinding = Assert.Single(drifted.Findings);
        Assert.Equal(("docs-overview-hook-drift", VisionSeverity.Error, "docs/README.md", 3), (driftFinding.Check, driftFinding.Severity, driftFinding.Path, driftFinding.Line));

        Write("docs/README.md", "# Docs\n\n| Page | Purpose |\n|---|---|\n| [Vision](../VISION.md) | why |\n");
        var missing = VisionAudit.Audit(Repo);
        Assert.True(missing.Failed);
        var missingFinding = Assert.Single(missing.Findings);
        Assert.Equal(("docs-overview-hook-missing", VisionSeverity.Error, "docs/README.md"), (missingFinding.Check, missingFinding.Severity, missingFinding.Path));
    }

    [Fact]
    public void Docs_overview_candidates_follow_priority_order()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", ProofmarkReadme);
        Write("docs/index.md", "# Index\n\nDrifted.\n");
        Write("docs/README.md", "# Docs\n\nDrifted.\n");
        Write("docs/overview.md", "# Overview\n\nDrifted.\n");
        Write("docs/01-overview.md", ProofmarkOverview);

        var result = VisionAudit.Audit(Repo);

        Assert.Equal("docs/01-overview.md", result.DocsOverview);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Extract_opening_hook_skips_frontmatter_html_comments_html_preamble_and_alerts()
    {
        const string markdown = """
            ---
            title: Demo
            ---
            <!-- generated header comment
                 spanning two lines -->
            <p align="center">
              <img src="logo.svg" alt="Demo" />
            </p>

            # Demo

            [![CI](https://example.com/ci.svg)](https://example.com)

            > [!NOTE]
            > Pre-release notice.

            Demo is a focused tool for checking narrative alignment.
            It keeps every entry point honest.

            ## Usage
            """;

        var hook = VisionAudit.ExtractOpeningHook(markdown);

        Assert.NotNull(hook);
        Assert.Equal("Demo is a focused tool for checking narrative alignment. It keeps every entry point honest.", hook.Text);
        Assert.Equal(17, hook.Line);
    }

    [Fact]
    public void Matches_hook_requires_exact_match_or_whitespace_boundary()
    {
        Assert.True(VisionAudit.MatchesHook("Alpha beta.", "Alpha beta."));
        Assert.True(VisionAudit.MatchesHook("Alpha beta. [VISION.md](VISION.md) explains why.", "Alpha beta."));
        Assert.False(VisionAudit.MatchesHook("Alpha beta.Extra", "Alpha beta."));
        Assert.False(VisionAudit.MatchesHook("Alpha gamma.", "Alpha beta."));
        Assert.False(VisionAudit.MatchesHook("Alpha beta.", string.Empty));
    }

    [Fact]
    public void Links_to_vision_ignores_code_blocks_and_resolves_relative_paths()
    {
        Assert.True(VisionAudit.LinksToVision("See [Vision](VISION.md#principles).", "README.md"));
        Assert.True(VisionAudit.LinksToVision("See [Vision](./VISION.md).", "README.md"));
        Assert.True(VisionAudit.LinksToVision("See [Vision](../VISION.md).", "docs/01-overview.md"));
        Assert.False(VisionAudit.LinksToVision("See `[Vision](VISION.md)` in code.", "README.md"));
        Assert.False(VisionAudit.LinksToVision("See [External](https://example.com/VISION.md).", "README.md"));
        Assert.False(VisionAudit.LinksToVision("See [Wrong](VISION.md).", "docs/01-overview.md"));
    }

    [Fact]
    public void Result_to_json_emits_expected_structure()
    {
        Write("VISION.md", ProofmarkVision);
        Write("README.md", $"# Proofmark\n\n{SharedHook}\n");

        var json = VisionAudit.Audit(Repo).ToJson();

        Assert.Equal(["repo", "hook", "docs_overview", "findings"], json.Select(p => p.Key));
        Assert.Equal(SharedHook, (string)json["hook"]!);
        Assert.Null(json["docs_overview"]);
        var finding = Assert.IsType<JsonObject>(json["findings"]![0]);
        Assert.Equal(["check", "severity", "path", "message", "line"], finding.Select(p => p.Key));
        Assert.Equal("readme-vision-link", (string)finding["check"]!);
        Assert.Equal("warn", (string)finding["severity"]!);
    }

    private void Write(string relative, string content) => File.WriteAllText(_dir.File(relative), content);
}
