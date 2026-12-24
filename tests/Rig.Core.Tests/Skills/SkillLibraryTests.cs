using System.Text;
using Rig.Core.Skills;

namespace Rig.Core.Tests.Skills;

/// <summary>Native .NET skill discovery, search, frontmatter parsing, and safe reference reading.</summary>
public sealed class SkillLibraryTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Roots_resolve_with_explicit_then_env_then_vault_default_and_expand_tilde()
    {
        var home = _dir.Folder("home");
        var personal = _dir.Folder("code/personal");
        var envA = Path.Join(home, "custom-a");
        var envB = Path.Join(home, "custom-b");

        Assert.Equal(
            [Path.Join(personal, "obsidian-vault", ".agents", "skills")],
            SkillLibraryRoots.Resolve(null, _ => null, home, personal));

        Assert.Equal(
            [Path.Join(personal, "obsidian-vault", ".agents", "skills")],
            SkillLibraryRoots.Resolve([" ", ""], _ => $"{Path.PathSeparator} {Path.PathSeparator}", home, personal));

        var envValue = $"~/custom-a{Path.PathSeparator}{envB}{Path.PathSeparator}{envA}{Path.PathSeparator} ";
        Assert.Equal(
            [envA, envB],
            SkillLibraryRoots.Resolve(null, name => name == SkillLibraryRoots.EnvironmentVariable ? envValue : null, home, personal));

        var cliDir = Path.Join(home, "cli-skills");
        Assert.Equal(
            [home, cliDir],
            SkillLibraryRoots.Resolve(["~", "~/cli-skills", cliDir], _ => envValue, home, personal));
    }

    [Fact]
    public void Labels_name_agent_skills_by_repo_and_disambiguate_duplicates()
    {
        var vaultSkills = Path.Join(_dir.Path, "obsidian-vault", ".agents", "skills");
        var a = Path.Join(_dir.Path, "a", "skills");
        var b = Path.Join(_dir.Path, "b", "skills");

        var sources = SkillLibraryRoots.Label([vaultSkills, a, b, Path.GetPathRoot(_dir.Path)!]);

        Assert.Equal(["obsidian-vault", "skills", "skills-2", "skills-3"], sources.Select(s => s.Name));
        Assert.Equal([vaultSkills, a, b, Path.GetPathRoot(_dir.Path)!], sources.Select(s => s.Path));
        Assert.Equal(sources, new SkillLibrary(sources).Sources);
    }

    [Fact]
    public void Discovers_skills_across_arbitrary_and_repo_agent_folders_with_first_root_priority()
    {
        var first = _dir.Folder("primary");
        var repo = _dir.Folder("obsidian-vault");
        var missing = Path.Join(_dir.Path, "does-not-exist");

        WriteFile(first, "efcore-patterns/SKILL.md", """
            ---
            name: efcore-patterns
            description: Primary EF Core guidance.
            tags:
              - dotnet
              - efcore
              - DOTNET
            ---
            # EF Core Patterns

            Use AsNoTracking for read-only queries.
            """);
        WriteFile(first, "efcore-patterns/references/queries.md", "# Queries\nPrefer projections.");
        WriteFile(first, "efcore-patterns/phases/phase-1.md", "# Phase 1");
        WriteFile(first, "efcore-patterns/.hidden.md", "ignored");
        WriteFile(first, "efcore-patterns/node_modules/pkg/index.md", "ignored");
        WriteFile(first, "efcore-patterns/nested-skill/SKILL.md", "---\nname: nested-skill\ndescription: Nested child.\n---\nBody");
        WriteFile(first, "efcore-patterns/nested-skill/references/child.md", "Child ref");
        WriteFile(first, "bad-name/SKILL.md", "---\nname: ../../escape\n---\nBad");
        WriteFile(first, ".hidden/secret/SKILL.md", "---\nname: secret\n---\nHidden");
        WriteFile(first, "node_modules/pkg/SKILL.md", "---\nname: pkg\n---\nIgnored");

        // Second root passed as repo root: discovers .agents/skills/ automatically.
        WriteFile(repo, ".agents/skills/efcore-patterns/SKILL.md", "---\nname: efcore-patterns\ndescription: Shadowed copy.\n---\nShadowed");
        WriteFile(repo, ".agents/skills/redis-core/SKILL.md", """
            ---
            name: redis-core
            description: Redis data structures and key design.
            tags: redis, caching
            ---
            # Redis Core

            Use pipelining to reduce round trips.
            """);

        var library = SkillLibrary.FromFolders([first, repo, missing]);
        var all = library.List();

        Assert.Equal(3, all.Roots.Count);
        Assert.True(all.Roots[0].Exists);
        Assert.True(all.Roots[1].Exists);
        Assert.False(all.Roots[2].Exists);
        Assert.Equal(["efcore-patterns", "nested-skill", "redis-core"], all.Skills.Select(s => s.Name));

        var ef = all.Skills[0];
        Assert.Equal("Primary EF Core guidance.", ef.Description);
        Assert.Equal("primary", ef.Source);
        Assert.Equal(["dotnet", "efcore"], ef.Tags);
        Assert.Equal(2, ef.ReferenceCount);

        var redis = all.Skills[2];
        Assert.Equal("obsidian-vault", redis.Source);
        Assert.Equal(["redis", "caching"], redis.Tags);

        var filtered = library.List("obsidian-vault");
        Assert.Equal(["redis-core"], filtered.Skills.Select(s => s.Name));
    }

    [Fact]
    public void Deduplicates_identical_files_when_a_repo_and_its_agents_folder_are_both_configured()
    {
        var repo = _dir.Folder("vault");
        var skillsDir = Path.Join(repo, ".agents", "skills");
        WriteFile(skillsDir, "postgres/SKILL.md", "---\nname: postgres\ndescription: Postgres tuning.\n---\nBody");

        var library = SkillLibrary.FromFolders([repo, skillsDir]);

        var skill = Assert.Single(library.List().Skills);
        Assert.Equal("postgres", skill.Name);
    }

    [Fact]
    public void Handles_frontmatter_edge_cases_gracefully()
    {
        var root = _dir.Folder("edges");
        WriteFile(root, "plain-no-fm/SKILL.md", "# Plain Skill\nNo frontmatter here.");
        WriteFile(root, "unclosed-fm/SKILL.md", "---\nname: broken\nNo closing rule");
        WriteFile(root, "bad-yaml/SKILL.md", "---\nname: [unclosed\n---\nBody text");
        WriteFile(root, "list-yaml/SKILL.md", "---\n- not-a-map\n---\nBody text");
        WriteFile(root, "scalar-and-bom/SKILL.md", "\uFEFF---\r\nname: 42\r\ndescription: \"Line one\\n  line two\"\r\ntags:\r\n  - 100\r\n  - alpha\r\n  - \r\n---\r\nBody\r\n");

        var library = SkillLibrary.FromFolders([root]);
        var skills = library.List().Skills.ToDictionary(s => s.Name, StringComparer.Ordinal);

        Assert.Equal(["42", "bad-yaml", "list-yaml", "plain-no-fm", "unclosed-fm"], skills.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Line one line two", skills["42"].Description);
        Assert.Equal(["100", "alpha"], skills["42"].Tags);
        Assert.Equal(string.Empty, skills["plain-no-fm"].Description);
        Assert.Equal(string.Empty, skills["bad-yaml"].Description);
    }

    [Fact]
    public void Search_ranks_exact_name_above_metadata_and_body_and_builds_snippets()
    {
        var root = _dir.Folder("search");
        WriteFile(root, "redis/SKILL.md", "---\nname: redis\ndescription: Core Redis guide.\n---\nRedis basics.");
        WriteFile(root, "redis-connections/SKILL.md", "---\nname: redis-connections\ndescription: Pooling and timeouts.\ntags: [redis, networking]\n---\nConfigure ConnectionMultiplexer.");
        WriteFile(root, "caching/SKILL.md", "---\nname: caching\ndescription: App caching patterns.\ntags: [performance, redis]\n---\nUse a short TTL.");
        WriteFile(root, "observability/SKILL.md", $"---\nname: observability\ndescription: Distributed tracing.\n---\n# Tracing\n\n{new string('a', 90)} redis latency spikes {new string('b', 90)}");

        var library = SkillLibrary.FromFolders([root]);

        var result = library.Search("redis");
        Assert.Equal("redis", result.Query);
        Assert.Equal(4, result.TotalMatches);
        Assert.Equal(["redis", "redis-connections", "caching", "observability"], result.Matches.Select(m => m.Name));
        Assert.Contains("name", result.Matches[0].MatchedIn);
        Assert.Contains("tags", result.Matches[2].MatchedIn);
        Assert.Equal(["body"], result.Matches[3].MatchedIn);
        Assert.NotNull(result.Matches[3].Snippet);
        Assert.EndsWith("…", result.Matches[3].Snippet, StringComparison.Ordinal);
        Assert.True(result.Matches[3].Snippet!.Length <= 160);

        var limited = library.Search("redis", limit: 2);
        Assert.Equal(4, limited.TotalMatches);
        Assert.Equal(2, limited.Matches.Count);

        var multi = library.Search("redis pooling");
        Assert.Equal("redis-connections", multi.Matches[0].Name);

        var none = library.Search("nonexistent-xyz-token");
        Assert.Equal(0, none.TotalMatches);
        Assert.Empty(none.Matches);

        Assert.Throws<ArgumentException>(() => library.Search("   "));
    }

    [Fact]
    public void Read_loads_skill_and_references_and_refuses_traversal_symlinks_and_binary_files()
    {
        var root = _dir.Folder("read");
        WriteFile(root, "disk-cleanup/SKILL.md", "---\nname: disk-cleanup\ndescription: Reclaim disk.\ntags: [ops]\n---\n# Disk Cleanup\nRun phases.");
        WriteFile(root, "disk-cleanup/references/macos.md", "# macOS\nCheck APFS snapshots.");
        var outside = _dir.File("secret.txt");
        File.WriteAllText(outside, "top secret");
        var binPath = Path.Join(root, "disk-cleanup", "references", "data.bin");
        File.WriteAllBytes(binPath, [0x01, 0x00, 0x02]);
        var hugePath = Path.Join(root, "disk-cleanup", "references", "huge.txt");
        File.WriteAllBytes(hugePath, new byte[SkillLibrary.MaxFileBytes + 1]);

        var library = SkillLibrary.FromFolders([root]);

        var doc = library.Read("DISK-CLEANUP");
        Assert.Equal("disk-cleanup", doc.Name);
        Assert.Equal("Reclaim disk.", doc.Description);
        Assert.Equal("read", doc.Source);
        Assert.Equal(["ops"], doc.Tags);
        Assert.Contains("# Disk Cleanup", doc.Content, StringComparison.Ordinal);
        Assert.Equal(["references/data.bin", "references/huge.txt", "references/macos.md"], doc.References);

        var reference = library.ReadReference("disk-cleanup", "references\\macos.md");
        Assert.Equal("disk-cleanup", reference.Name);
        Assert.Equal("references/macos.md", reference.Reference);
        Assert.Contains("APFS snapshots", reference.Content, StringComparison.Ordinal);

        Assert.Throws<KeyNotFoundException>(() => library.Read("missing"));
        Assert.Throws<ArgumentException>(() => library.Read("../escape"));
        Assert.Throws<KeyNotFoundException>(() => library.ReadReference("disk-cleanup", "references/missing.md"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", ""));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "../secret.txt"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "/etc/passwd"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "C:file.md"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", ".hidden/secret.md"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "node_modules/pkg.md"));
        Assert.Throws<InvalidOperationException>(() => library.ReadReference("disk-cleanup", "references/data.bin"));
        Assert.Throws<InvalidOperationException>(() => library.ReadReference("disk-cleanup", "references/huge.txt"));

        if (!OperatingSystem.IsWindows())
        {
            var linkPath = Path.Join(root, "disk-cleanup", "references", "escape.md");
            _ = File.CreateSymbolicLink(linkPath, outside);
            Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "references/escape.md"));
            Assert.DoesNotContain("references/escape.md", library.Read("disk-cleanup").References);

            var linkedDir = Path.Join(root, "disk-cleanup", "linked-dir");
            _ = Directory.CreateSymbolicLink(linkedDir, _dir.Path);
            Assert.Throws<ArgumentException>(() => library.ReadReference("disk-cleanup", "linked-dir/secret.txt"));
        }
    }

    [Fact]
    public void Discovers_top_level_symlinked_skill_dirs_while_still_blocking_nested_and_reference_symlinks()
    {
        var linker = new SymlinkLinker();
        var backing = _dir.Folder("backing-catalog");
        var linkedRoot = _dir.Folder("agents-skills");
        var outside = _dir.File("outside-secret.txt");
        File.WriteAllText(outside, "top secret");

        WriteFile(backing, "linked-skill/SKILL.md", """
            ---
            name: linked-skill
            description: Skill reached through a top-level symlink.
            tags: [symlink]
            ---
            # Linked Skill
            """);
        WriteFile(backing, "linked-skill/references/guide.md", "# Guide\nSafe companion doc.");
        WriteFile(backing, "nested-only/SKILL.md", "---\nname: nested-only\ndescription: Must not be followed through nested symlink.\n---\nBody");
        WriteFile(backing, "hidden-target/SKILL.md", "---\nname: hidden-target\ndescription: Hidden link.\n---\nBody");
        WriteFile(backing, "ignored-target/SKILL.md", "---\nname: ignored-target\ndescription: Ignored link.\n---\nBody");

        // Top-level real skill alongside top-level symlinked skill (like ~/.agents/skills/*).
        WriteFile(linkedRoot, "real-skill/SKILL.md", "---\nname: real-skill\ndescription: Real folder.\n---\nBody");
        linker.Link(Path.Join(linkedRoot, "linked-skill"), Path.Join(backing, "linked-skill"));
        linker.Link(Path.Join(linkedRoot, ".hidden-link"), Path.Join(backing, "hidden-target"));
        linker.Link(Path.Join(linkedRoot, "node_modules"), Path.Join(backing, "ignored-target"));
        linker.Link(Path.Join(linkedRoot, "self-loop"), linkedRoot);

        // Nested symlink inside a real directory and inside the symlinked skill target must NOT be followed.
        var hostDir = _dir.Folder("agents-skills/host");
        linker.Link(Path.Join(hostDir, "nested-link"), Path.Join(backing, "nested-only"));
        linker.Link(Path.Join(backing, "linked-skill", "linked-dir"), _dir.Path);

        if (!OperatingSystem.IsWindows())
        {
            _ = Directory.CreateSymbolicLink(Path.Join(linkedRoot, "dangling"), Path.Join(_dir.Path, "does-not-exist"));
            _ = File.CreateSymbolicLink(Path.Join(backing, "linked-skill", "references", "escape.md"), outside);
        }

        // Also verify repo-root /.agents/skills discovery follows top-level symlinked skill dirs.
        var repoRoot = _dir.Folder("repo-with-links");
        var repoAgentSkills = _dir.Folder("repo-with-links/.agents/skills");
        WriteFile(backing, "repo-linked/SKILL.md", "---\nname: repo-linked\ndescription: Linked under .agents/skills.\n---\nBody");
        linker.Link(Path.Join(repoAgentSkills, "repo-linked"), Path.Join(backing, "repo-linked"));

        var library = SkillLibrary.FromFolders([linkedRoot, repoRoot]);
        var listed = library.List();

        Assert.Equal(["linked-skill", "real-skill", "repo-linked"], listed.Skills.Select(s => s.Name));

        var doc = library.Read("linked-skill");
        Assert.Equal("Skill reached through a top-level symlink.", doc.Description);
        Assert.Equal(["symlink"], doc.Tags);
        Assert.Equal(["references/guide.md"], doc.References);

        var safeRef = library.ReadReference("linked-skill", "references/guide.md");
        Assert.Contains("Safe companion doc.", safeRef.Content, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => library.ReadReference("linked-skill", "../outside-secret.txt"));
        Assert.Throws<ArgumentException>(() => library.ReadReference("linked-skill", "linked-dir/outside-secret.txt"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<ArgumentException>(() => library.ReadReference("linked-skill", "references/escape.md"));
        }

        // Deduplicates when both the symlinked folder and the backing folder are configured.
        var combined = SkillLibrary.FromFolders([linkedRoot, backing]);
        Assert.Equal("agents-skills", combined.List().Skills.Single(s => s.Name == "linked-skill").Source);
    }

    [Fact]
    public void Oversized_skill_file_is_listed_without_crashing_and_refused_on_read()
    {
        var root = _dir.Folder("oversized");
        var skillPath = Path.Join(root, "giant", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(skillPath)!);
        File.WriteAllBytes(skillPath, new byte[SkillLibrary.MaxFileBytes + 1]);

        var library = SkillLibrary.FromFolders([root]);
        var listed = Assert.Single(library.List().Skills);
        Assert.Equal("giant", listed.Name);
        Assert.Throws<InvalidOperationException>(() => library.Read("giant"));
    }

    private static void WriteFile(string root, string relative, string content)
    {
        var full = Path.Join(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
    }
}
