using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Rig.Core.Skills;

namespace Rig.Web.Mcp;

/// <summary>
/// Read-only MCP tools for discovering, searching, and reading <c>SKILL.md</c> documents and their companion
/// reference files from configured skill library folders. Replaces the external Node <c>@inkeep/open-knowledge</c>
/// server with an in-process native .NET surface.
/// </summary>
/// <param name="library">The skill library backing these tools.</param>
[McpServerToolType]
public sealed class SkillLibraryTools(SkillLibrary library)
{
    /// <summary>Lists discovered skills across all configured library roots.</summary>
    [McpServerTool(Name = "list_skills", ReadOnly = true)]
    [Description("List skills discovered across configured skill library folders (default: the vault skill library). Returns name, description, source, tags, and reference count.")]
    public string ListSkills(
        [Description("Optional source label to filter by (as reported in roots).")] string? source = null) =>
        OpsJson.Serialize(library.List(source));

    /// <summary>Searches skills by keywords across name, tags, description, and body text.</summary>
    [McpServerTool(Name = "search_skills", ReadOnly = true)]
    [Description("Search skills by space-separated keywords across name, description, tags, and SKILL.md content. Ranked by relevance with body snippets.")]
    public string SearchSkills(
        [Description("Keywords to search for (case-insensitive).")] string query,
        [Description("Maximum matches to return, 1 to 100.")] int limit = SkillLibrary.DefaultSearchLimit)
    {
        try
        {
            return OpsJson.Serialize(library.Search(query, limit));
        }
        catch (ArgumentException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    /// <summary>Reads a skill's <c>SKILL.md</c> and reference listing, or reads one companion reference file.</summary>
    [McpServerTool(Name = "read_skill", ReadOnly = true)]
    [Description("Read a skill's SKILL.md and list its companion reference files, or read a specific reference file by relative path inside the skill folder.")]
    public string ReadSkill(
        [Description("Skill name, as returned by list_skills or search_skills.")] string name,
        [Description("Optional relative path of a reference file inside the skill folder (e.g. references/macos.md).")] string? reference = null)
    {
        try
        {
            return string.IsNullOrWhiteSpace(reference)
                ? OpsJson.Serialize(library.Read(name))
                : OpsJson.Serialize(library.ReadReference(name, reference));
        }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            throw new McpException(e.Message, e);
        }
    }
}
