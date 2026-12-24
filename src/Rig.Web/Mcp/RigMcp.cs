using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Rig.Core.Layout;
using Rig.Core.Skills;

namespace Rig.Web.Mcp;

/// <summary>
/// Registers the rig MCP server over <see cref="RigOps"/> and <see cref="SkillLibrary"/>: the HTTP transport in
/// <see cref="RigWebHost"/> and the stdio transport <c>rig web mcp</c> serves. Both expose the same tools, so an
/// agent sees one server however it connects.
/// </summary>
public static class RigMcp
{
    /// <summary>The instructions an MCP client receives on initialize.</summary>
    public const string Instructions =
        "The rig ops data (jobs coordinator, estate decision feed, generous-worktree trim candidates, disk headroom "
        + "and recent traces) and the local skill library (list_skills, search_skills, read_skill over configured "
        + "SKILL.md folders, defaulting to the vault's domain skill library). Ops tools answer the JSON their /api/ops "
        + "routes answer. trim_candidates scans in the background: call it again while scanning is true, then apply_trim "
        + "only the paths it offered.";

    /// <summary>Registers <paramref name="ops"/>, <paramref name="skills"/>, and the tools found in this assembly, without a transport.</summary>
    public static IMcpServerBuilder AddRigMcp(this IServiceCollection services, RigOps ops, SkillLibrary? skills = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(ops);
        var library = skills ?? DefaultSkillLibrary();
        _ = services.AddSingleton(ops);
        _ = services.AddSingleton(library);
        return services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = RigOps.ServerName, Version = RigOps.ServerVersion };
                options.ServerInstructions = Instructions;
            })
            .WithToolsFromAssembly(typeof(RigOpsTools).Assembly);
    }

    /// <summary>
    /// Serves the tools over stdio until the client closes the stream or <paramref name="cancellationToken"/> fires.
    /// Nothing but MCP messages goes to stdout: logging is left off, and diagnostics go to <paramref name="error"/>.
    /// </summary>
    public static async Task<int> RunStdioAsync(
        RigOps ops,
        TextWriter error,
        SkillLibrary? skills = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ops);
        ArgumentNullException.ThrowIfNull(error);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        _ = builder.Logging.ClearProviders();
        _ = builder.Services.AddRigMcp(ops, skills).WithStdioServerTransport();
        using var host = builder.Build();
        try
        {
            await host.RunAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (IOException e)
        {
            await error.WriteLineAsync($"rig web mcp: {e.Message}", cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private static SkillLibrary DefaultSkillLibrary()
    {
        var layout = EstateLayout.Current();
        var folders = SkillLibraryRoots.Resolve(null, Environment.GetEnvironmentVariable, layout.Home, layout.Personal);
        return SkillLibrary.FromFolders(folders, OperatingSystem.IsWindows());
    }
}
