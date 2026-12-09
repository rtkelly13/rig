using Rig.Web.TestSupport;

namespace Rig.Web.Tests;

/// <summary>The legacy operations view's template, stylesheet and script keep the structure the page and the design system rely on.</summary>
public sealed class FrontendAssetsTests
{
    private static readonly string[] HostEndpoints = ["/api/estate", "/api/status", "/api/db/backup", "/api/dev/mtime"];
    private static readonly string[] StudioEndpoints = ["/api/projects", "/api/diff", "/api/snapshot", "RIG_ASSET_STUDIO_URL", "workbench"];

    [Fact]
    public void Index_html_has_the_expected_structure_and_design_system_tokens()
    {
        var content = Read("index.html");

        // The midnight theme and the bracketed headers.
        Assert.Contains("data-theme=\"midnight\"", content, StringComparison.Ordinal);
        Assert.Contains("id=\"view-estate\"", content, StringComparison.Ordinal);
        Assert.Contains("id=\"estate-grid\"", content, StringComparison.Ordinal);

        // The asset studio workbench went with image-drift's API.
        Assert.DoesNotContain("id=\"view-workbench\"", content, StringComparison.Ordinal);

        // Linkage to the vendored design system and the custom studio styles.
        Assert.Contains("href=\"/static/app_assets/app.css\"", content, StringComparison.Ordinal);
        Assert.Contains("href=\"/static/studio.css\"", content, StringComparison.Ordinal);
        Assert.Contains("src=\"/static/app_assets/app.js\"", content, StringComparison.Ordinal);
        Assert.Contains("id=\"legacy-workspace\" hidden", content, StringComparison.Ordinal);

        // Operations controls.
        Assert.Contains("id=\"btn-backup-db\"", content, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-refresh-estate\"", content, StringComparison.Ordinal);
        Assert.Contains("id=\"studio-status\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Studio_css_follows_the_brutalist_design_system_rules()
    {
        var content = Read("studio.css");

        // Square corners.
        Assert.Contains("border-radius: 0px", content, StringComparison.Ordinal);
        Assert.DoesNotContain("border-radius: 4px", content, StringComparison.Ordinal);
        Assert.DoesNotContain("border-radius: 8px", content, StringComparison.Ordinal);

        // Role-based CSS variables.
        Assert.Contains("var(--ds-surface-base", content, StringComparison.Ordinal);
        Assert.Contains("var(--ds-accent-primary", content, StringComparison.Ordinal);
        Assert.Contains("var(--ds-font-mono", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Studio_js_calls_only_the_hosts_own_endpoints()
    {
        var content = Read("studio.js");

        Assert.All(HostEndpoints, expected => Assert.Contains(expected, content, StringComparison.Ordinal));
        Assert.All(StudioEndpoints, removed => Assert.DoesNotContain(removed, content, StringComparison.Ordinal));
    }

    private static string Read(string name)
    {
        var path = Path.Join(Repo.Templates, name);
        Assert.True(File.Exists(path), $"{name} must exist in the templates directory");
        return File.ReadAllText(path);
    }
}
