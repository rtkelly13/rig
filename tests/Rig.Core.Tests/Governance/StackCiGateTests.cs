using Rig.Core.Governance;

namespace Rig.Core.Tests.Governance;

/// <summary><see cref="StackCiGate"/> over temp repos.</summary>
public sealed class StackCiGateTests : IDisposable
{
    private readonly TempDir _root = new();

    public void Dispose() => _root.Dispose();

    private string Repo => _root.Folder("app");

    private void Put(string relative, string content) => File.WriteAllText(_root.File($"app/{relative}"), content);

    [Fact]
    public void A_repo_without_pull_request_workflows_has_nothing_to_gate()
    {
        Assert.Equal(new HygieneResult("N/A (No PR Workflows)", true), StackCiGate.Inspect(Repo, "main"));

        Put(".github/workflows/release.yml", "on:\n  push:\n    tags: ['v*']\njobs: {}\n");

        Assert.Equal(new HygieneResult("N/A (No PR Workflows)", true), StackCiGate.Inspect(Repo, "main"));
    }

    [Fact]
    public void Workflows_filtered_to_the_default_branch_are_gated()
    {
        Put(".github/workflows/ci.yml", """
            on:
              push:
                branches: [main]
              pull_request:
                branches: [main]
                types: [opened, synchronize, reopened]
              merge_group:
            jobs: {}
            """);
        Put(".github/workflows/title.yaml", "on:\n  pull_request_target:\n    branches: main\njobs: {}\n");

        Assert.Equal(new HygieneResult("GATED", true), StackCiGate.Inspect(Repo, "main"));
    }

    [Fact]
    public void The_filter_must_name_the_repos_own_default_branch()
    {
        Put(".github/workflows/ci.yml", "on:\n  pull_request:\n    branches: [main]\njobs: {}\n");

        Assert.Equal("UNGATED (ci.yml)", StackCiGate.Inspect(Repo, "master").Status);
        Assert.True(StackCiGate.Inspect(Repo, "main").IsAligned);
    }

    [Fact]
    public void A_workflow_that_does_not_load_but_names_a_pull_request_trigger_is_ungated()
    {
        Put(".github/workflows/broken.yml", "on:\n  pull_request:\n    branches: [main\n");
        Put(".github/workflows/notes.yml", "not: [valid\n");

        Assert.Equal("UNGATED (broken.yml)", StackCiGate.Inspect(Repo, "main").Status);
    }

    [Theory]
    [InlineData("on: pull_request\n")]
    [InlineData("on: [push, pull_request]\n")]
    [InlineData("on:\n  pull_request:\n")]
    [InlineData("on:\n  pull_request:\n    types: [labeled]\n")]
    [InlineData("on:\n  pull_request:\n    branches: [main, 'release/**']\n")]
    [InlineData("on:\n  pull_request:\n    branches: ['**']\n")]
    [InlineData("on:\n  pull_request:\n    branches: [main]\n    branches-ignore: [wip]\n")]
    [InlineData("on:\n  pull_request:\n    branches: [main]\n  pull_request_target:\n")]
    public void Any_pull_request_trigger_that_runs_for_other_bases_is_ungated(string on)
    {
        Put(".github/workflows/ci.yml", on + "jobs: {}\n");
        Put(".github/workflows/ok.yml", "on:\n  pull_request:\n    branches: [main]\njobs: {}\n");

        var result = StackCiGate.Inspect(Repo, "main");

        Assert.Equal("UNGATED (ci.yml)", result.Status);
        Assert.False(result.IsAligned);
        Assert.Contains("branches: [main]", result.Reason, StringComparison.Ordinal);
    }
}
