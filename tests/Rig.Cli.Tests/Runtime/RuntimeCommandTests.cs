using System.CommandLine;
using System.Formats.Tar;
using Rig.Cli.Runtime;
using Rig.Core.Jobs;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Runtime;
using Rig.Core.Skills;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Runtime;

/// <summary><c>rig runtime status|install|rollback|doctor</c> over a scratch runtime folder and a fake process runner.</summary>
public sealed class RuntimeCommandTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly StringWriter _out = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };

    public void Dispose()
    {
        _temp.Dispose();
        _out.Dispose();
        _error.Dispose();
    }

    private string Root => Path.Join(_temp.Path, "runtime");

    [Fact]
    public async Task Status_without_an_install_names_the_command_that_installs_one()
    {
        var exit = await Run(new FakeProc(), "status");

        Assert.Equal(1, exit);
        Assert.Equal($"Nothing installed in {Root}: run `rig runtime install`.\n", _out.ToString());
    }

    [Fact]
    public async Task Status_shows_both_copies_the_link_and_the_distance_to_the_ref()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "aaaaaaaaaaaa"));
        _ = Directory.CreateDirectory(Path.Join(Root, "bbbbbbbbbbbb"));
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "aaaaaaaaaaaa", "previous": "bbbbbbbbbbbb", "repo": {{System.Text.Json.JsonSerializer.Serialize(_temp.Path)}}}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "aaaaaaaaaaaa", RuntimeManager.InstalledName),
            """{"sha": "aaaaaaaaaaaa", "ref": "origin/main", "repo": "r", "installed_at": "2026-11-14T10:00:00+00:00"}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "bbbbbbbbbbbb", RuntimeManager.InstalledName),
            """{"sha": "bbbbbbbbbbbb", "ref": "origin/main", "repo": "r", "installed_at": "2026-11-13T10:00:00+00:00"}""",
            TestContext.Current.CancellationToken);
        var proc = new FakeProc().Answer(new(0, "2", ""), "git");

        var exit = await Run(proc, "status");

        Assert.Equal(0, exit);
        Assert.Equal(
            "Current:  aaaaaaaaaaaa  origin/main  2026-11-14T10:00:00+00:00\n"
            + "Previous: bbbbbbbbbbbb  origin/main  2026-11-13T10:00:00+00:00\n"
            + $"Path:     {Path.Join(Root, RuntimeManager.LinkName)}\n"
            + "Behind origin/main: 2 commit(s)\n",
            _out.ToString());
        Assert.Equal(["git", "-C", _temp.Path, "rev-list", "--count", "aaaaaaaaaaaa..origin/main"], Assert.Single(proc.Requests).Argv);
    }

    [Fact]
    public async Task Rollback_without_a_previous_copy_reports_why()
    {
        var exit = await Run(new FakeProc(), "rollback");

        Assert.Equal(1, exit);
        Assert.Equal("Rollback failed: no previous copy to roll back to\n", _out.ToString());
    }

    [Fact]
    public async Task Install_without_a_checkout_names_the_option_to_pass()
    {
        var exit = await Run(new FakeProc(), "install");

        Assert.Equal(2, exit);
        Assert.Equal("No repo to install from: pass --repo <rig checkout>.\n", _out.ToString());
    }

    [Fact]
    public async Task Install_reports_the_step_that_failed()
    {
        var repo = _temp.Folder("repo");

        var exit = await Run(new FakeProc(), "install", "--repo", repo, "--ref", "HEAD", "--no-fetch");

        Assert.Equal(1, exit);
        Assert.StartsWith("Install failed: git -C ", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("rev-parse", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_fails_when_state_is_damaged()
    {
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(Path.Join(Root, RuntimeManager.StateName), "not valid json {", TestContext.Current.CancellationToken);

        var exit = await Run(new FakeProc(), "status");

        Assert.Equal(1, exit);
        Assert.Contains("Status failed:", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_succeeds_and_reports_swapped_copies()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symlinks needs developer mode on Windows.");
        _ = Directory.CreateDirectory(Path.Join(Root, "curr"));
        _ = Directory.CreateDirectory(Path.Join(Root, "prev"));
        await File.WriteAllTextAsync(Path.Join(Root, "curr", RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Join(Root, "prev", RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "curr", "previous": "prev", "repo": "/repo"}""",
            TestContext.Current.CancellationToken);
        Directory.CreateSymbolicLink(RuntimeManager.CurrentLink(Root), Path.Join(Root, "curr"));

        var exit = await Run(new FakeProc(), "rollback");

        Assert.Equal(0, exit);
        Assert.Equal("Current: prev (previous: curr)\n── rig devenv claude\n── rig devenv codex\n── rig devenv agy\n── rig devenv opencode\n", _out.ToString());
    }

    [Fact]
    public async Task Install_already_current_reports_already_current()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symlinks needs developer mode on Windows.");
        var sha = "1111222233334444555566667777888899990000";
        var shortSha = sha[..RuntimeManager.ShortShaLength];
        var copy = Path.Join(Root, shortSha);
        _ = Directory.CreateDirectory(copy);
        await File.WriteAllTextAsync(Path.Join(copy, RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "{{shortSha}}", "previous": null, "repo": "/repo"}""",
            TestContext.Current.CancellationToken);
        Directory.CreateSymbolicLink(RuntimeManager.CurrentLink(Root), copy);

        var repo = _temp.Folder("repo");
        var proc = new FakeProc().Answer(new(0, sha + "\n", ""), "git");

        var exit = await Run(proc, "install", "--repo", repo, "--ref", "HEAD", "--no-fetch");

        Assert.Equal(0, exit);
        Assert.Contains($"Already current: {shortSha}", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_locates_repo_root_or_returns_null()
    {
        var repo = _temp.Folder("sample-rig-repo");
        var nested = Path.Join(repo, "src", "sub", "deep");
        _ = Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n");

        var found = RuntimeCommand.FindCheckout(nested);
        Assert.Equal(repo, found);

        var empty = _temp.Folder("not-a-repo");
        Assert.Null(RuntimeCommand.FindCheckout(empty));
    }

    [Fact]
    public async Task Install_discovers_checkout_and_reports_previous_and_removed_copies()
    {
        var repo = PathResolution.Resolve(_temp.Folder("auto-repo"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        var sha = "abcdef1234567890abcdef1234567890abcdef12";
        var shortSha = sha[..RuntimeManager.ShortShaLength];

        _ = Directory.CreateDirectory(Path.Join(Root, "prev-copy"));
        _ = Directory.CreateDirectory(Path.Join(Root, "old-copy"));
        await File.WriteAllTextAsync(Path.Join(Root, "prev-copy", RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Join(Root, "old-copy", RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "prev-copy", "previous": "old-copy", "repo": "/repo"}""",
            TestContext.Current.CancellationToken);

        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-source");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }
            .Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, _temp.Folder("home"), false, proc, TimeProvider.System);
        var root = new RootCommand
        {
            new RuntimeCommand(host, _out).Build(),
        };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.True(exit == 0, $"Exit was {exit}. Output:\n{_out}\nError:\n{_error}");
        var output = _out.ToString();
        Assert.Contains($"Current: {shortSha}", output, StringComparison.Ordinal);
        Assert.Contains("Previous kept for rollback: prev-copy", output, StringComparison.Ordinal);
        Assert.Contains("Removed old copy: old-copy", output, StringComparison.Ordinal);
        Assert.Contains("rig on PATH:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_matches_shared_utilities_name()
    {
        var repo = _temp.Folder("shared-utils-repo");
        File.WriteAllText(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"shared-utilities\"\n");
        var found = RuntimeCommand.FindCheckout(repo);
        Assert.Equal(repo, found);
    }

    [Fact]
    public async Task Status_shows_current_without_previous_or_behind()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "c111c111c111"));
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "c111c111c111", "previous": null, "repo": null}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "c111c111c111", RuntimeManager.InstalledName),
            """{"sha": "c111c111c111", "ref": null, "repo": null, "installed_at": null}""",
            TestContext.Current.CancellationToken);

        var exit = await Run(new FakeProc(), "status");

        Assert.Equal(0, exit);
        Assert.Contains("Current:  c111c111c111  ?  ?", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Previous:", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Behind", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_running_copy_falls_back_to_recorded_repo()
    {
        var repo = PathResolution.Resolve(_temp.Folder("recorded-repo"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": null, "previous": null, "repo": {{System.Text.Json.JsonSerializer.Serialize(repo)}}}""",
            TestContext.Current.CancellationToken);

        var sha = "9999999999999999999999999999999999999999";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-source-2");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }
            .Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var runningCopyFolder = Path.Join(Root, "running-copy");
        _ = Directory.CreateDirectory(runningCopyFolder);
        var host = new RuntimeHost(Root, runningCopyFolder, _temp.Folder("home"), false, proc, TimeProvider.System);
        var root = new RootCommand
        {
            new RuntimeCommand(host, _out).Build(),
        };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("Current: 999999999999", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_leaves_foreign_shim_alone()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-for-shim-test"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        var home = _temp.Folder("home-foreign");
        var shimDir = Path.Join(home, ".local", "bin");
        _ = Directory.CreateDirectory(shimDir);
        await File.WriteAllTextAsync(Path.Join(shimDir, "rig"), "#!/bin/sh\necho foreign\n", TestContext.Current.CancellationToken);

        var sha = "8888888888888888888888888888888888888888";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-source-3");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }
            .Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, home, false, proc, TimeProvider.System);
        var root = new RootCommand
        {
            new RuntimeCommand(host, _out).Build(),
        };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("Left ", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("alone: rig did not write it", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_unchanged_shim_when_already_written()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-unchanged-shim"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        var home = _temp.Folder("home-unchanged");
        var shimPath = RigShim.PathFor(home, false);
        RigShim.Install(shimPath, Root, false);

        var sha = "9999999999999999999999999999999999999999";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-source-unchanged");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }
            .Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, home, false, proc, TimeProvider.System);
        var root = new RootCommand
        {
            new RuntimeCommand(host, _out).Build(),
        };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("rig on PATH: ", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_and_Rollback_handle_runtime_exceptions()
    {
        var repo = _temp.Folder("invalid-repo");
        // Nonexistent repo directory to trigger RuntimeInstallException
        var host = new RuntimeHost(Root, repo, _temp.Path, false, new FakeProc(), TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--repo", Path.Join(repo, "does-not-exist")]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains("Install failed: ", _out.ToString(), StringComparison.Ordinal);

        _out.GetStringBuilder().Clear();
        exit = await root.Parse(["runtime", "rollback"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains("Rollback failed: ", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_returns_null_when_no_rig_pyproject_exists()
    {
        var empty = _temp.Folder("empty-root");
        Assert.Null(RuntimeCommand.FindCheckout(empty));
    }

    [Fact]
    public async Task Status_handles_null_behind_and_missing_installed_metadata()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "aaaaaaaaaaaa"));
        _ = Directory.CreateDirectory(Path.Join(Root, "bbbbbbbbbbbb"));
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "aaaaaaaaaaaa", "previous": "bbbbbbbbbbbb", "repo": {{System.Text.Json.JsonSerializer.Serialize(_temp.Path)}}}""",
            TestContext.Current.CancellationToken);
        // Do not write installed.json for a or b
        var proc = new FakeProc().Answer(new(1, "", "git error"), "git");

        var exit = await Run(proc, "status");

        Assert.Equal(0, exit);
        Assert.Contains("Current:  aaaaaaaaaaaa  ?  ?", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Previous: bbbbbbbbbbbb  ?  ?", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Behind", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_resolves_repo_from_state_when_unspecified()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-from-state"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "", "repo": {{System.Text.Json.JsonSerializer.Serialize(repo)}}}""",
            TestContext.Current.CancellationToken);

        // Outside checkout folder
        var outside = _temp.Folder("outside-workspace");
        var host = new RuntimeHost(Root, outside, _temp.Path, false, new FakeProc().Answer(new(1, "", "fail"), "git"), TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains("Install failed: ", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_shim_write_failure_when_unauthorized()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-shim-fail"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        // Point home to a path that cannot be written or has a directory where file should be
        var home = _temp.Folder("home-fail");
        var shimPath = RigShim.PathFor(home, false);
        Directory.CreateDirectory(shimPath); // Directory exists at the shim file path, File.WriteAllText fails

        var sha = "7777777777777777777777777777777777777777";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-source-fail");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }
            .Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, home, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("rig on PATH: could not write ", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_matches_shared_utilities()
    {
        var dir = _temp.Folder("shared-util-repo");
        File.WriteAllText(Path.Join(dir, "pyproject.toml"), "[project]\nname = \"shared-utilities\"\n");
        var subDir = Path.Join(dir, "sub", "child");
        Directory.CreateDirectory(subDir);

        Assert.Equal(dir, RuntimeCommand.FindCheckout(subDir));
    }

    [Fact]
    public async Task Rollback_succeeds_and_swaps_current_and_previous()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "current123456"));
        _ = Directory.CreateDirectory(Path.Join(Root, "previous12345"));
        await File.WriteAllTextAsync(
            Path.Join(Root, "current123456", RuntimeManager.InstalledName),
            "{\"sha\":\"current123456\"}",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "previous12345", RuntimeManager.InstalledName),
            "{\"sha\":\"previous12345\"}",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            "{\"current\":\"current123456\",\"previous\":\"previous12345\",\"repo\":\"/repo\"}",
            TestContext.Current.CancellationToken);

        var exit = await Run(new FakeProc(), "rollback");

        Assert.Equal(0, exit);
        Assert.StartsWith("Current: previous12345 (previous: current123456)\n── rig devenv claude\n", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_twice_reports_already_current()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-twice"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        var sha = "1111111111111111111111111111111111111111";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                RunMklink(req);
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-twice");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }.Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit1 = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit1);

        _out.GetStringBuilder().Clear();
        var exit2 = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit2);
        Assert.StartsWith("Already current: 111111111111 (HEAD)", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_previous_kept_and_removed_copies()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-prev-removed"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Root);
        // Pre-create an old untracked folder to be pruned
        var oldFolder = Path.Join(Root, "stale12345678");
        Directory.CreateDirectory(oldFolder);
        await File.WriteAllTextAsync(Path.Join(oldFolder, RuntimeManager.InstalledName), "{}", TestContext.Current.CancellationToken);

        var sha1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var sha2 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var currentSha = sha1;
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-prev");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        };
        proc.Answer(new Ran(0, sha1 + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, repo, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        // Install commit 1
        var exit1 = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit1);
        Assert.Contains("Removed old copy: stale12345678", _out.ToString(), StringComparison.Ordinal);

        // Install commit 2
        proc.Answer(new Ran(0, sha2 + "\n", ""), "git", "-C", repo, "rev-parse");
        _out.GetStringBuilder().Clear();
        var exit2 = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit2);
        Assert.Contains("Previous kept for rollback: aaaaaaaaaaaa", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportShim_handles_foreign_outcome()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-shim-foreign"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Root);

        var sha = "9999999999999999999999999999999999999999";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-foreign");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }.Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var home = _temp.Folder("home-foreign");
        var shimPath = RigShim.PathFor(home, false);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(shimPath)!);
        await File.WriteAllTextAsync(shimPath, "#!/bin/sh\necho foreign\n", TestContext.Current.CancellationToken);

        var host = new RuntimeHost(Root, repo, home, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Contains("Left", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("alone: rig did not write it", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_handles_failure_reporting()
    {
        var proc = new FakeProc();
        var host = new RuntimeHost(Root, _temp.Path, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "rollback"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains("Rollback failed:", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_reports_current_and_previous_on_success()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "aaaaaaaaaaaa"));
        _ = Directory.CreateDirectory(Path.Join(Root, "bbbbbbbbbbbb"));
        Directory.CreateSymbolicLink(RuntimeManager.CurrentLink(Root), Path.Join(Root, "aaaaaaaaaaaa"));
        await File.WriteAllTextAsync(
            Path.Join(Root, "bbbbbbbbbbbb", RuntimeManager.InstalledName),
            "{}",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "aaaaaaaaaaaa", "previous": "bbbbbbbbbbbb", "repo": "r"}""",
            TestContext.Current.CancellationToken);

        var proc = new FakeProc { Unanswered = new(0, "", ""), BeforeRun = RunMklink };
        var host = new RuntimeHost(Root, _temp.Path, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "rollback"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("Current: bbbbbbbbbbbb (previous: aaaaaaaaaaaa)", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_detects_rig_and_shared_utilities_projects()
    {
        var outside = _temp.Folder("outside");
        Assert.Null(RuntimeCommand.FindCheckout(outside));

        var otherProject = _temp.Folder("other-project");
        File.WriteAllText(Path.Join(otherProject, "pyproject.toml"), "[project]\nname = \"other\"\n");
        Assert.Null(RuntimeCommand.FindCheckout(otherProject));

        var sharedUtil = _temp.Folder("shared-util");
        File.WriteAllText(Path.Join(sharedUtil, "pyproject.toml"), "[project]\nname = \"shared-utilities\"\n");
        var subDir = Directory.CreateDirectory(Path.Join(sharedUtil, "sub", "dir")).FullName;
        Assert.Equal(sharedUtil, RuntimeCommand.FindCheckout(subDir));
    }

    [Fact]
    public async Task Install_running_from_runtime_copy_uses_state_repo()
    {
        var copy = PathResolution.Resolve(_temp.Folder("runtime/abc123456789"));
        var repo = PathResolution.Resolve(_temp.Folder("real-repo"));
        await File.WriteAllTextAsync(Path.Join(repo, "pyproject.toml"), "[project]\nname = \"rig\"\n", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "abc123456789", "repo": {{System.Text.Json.JsonSerializer.Serialize(repo)}}}""",
            TestContext.Current.CancellationToken);

        var sha = "1111222233334444555566667777888899990000";
        var proc = new FakeProc
        {
            Unanswered = new(0, "", ""),
            BeforeRun = req =>
            {
                if (req.Argv.Contains("archive"))
                {
                    var outputArg = req.Argv.FirstOrDefault(a => a.StartsWith("--output=", StringComparison.Ordinal));
                    if (outputArg is not null)
                    {
                        var tarPath = outputArg["--output=".Length..];
                        var emptyDir = _temp.Folder("empty-tar-running");
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(tarPath)!);
                        TarFile.CreateFromDirectory(emptyDir, tarPath, false);
                    }
                }
            },
        }.Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse");

        var host = new RuntimeHost(Root, copy, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("Current: 111122223333", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_already_current_when_sha_matches()
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-current"));
        var sha = "aaaaaaaaaaaabbbbbbbbbbbbccccccccccccdddd";
        var shortSha = sha[..RuntimeManager.ShortShaLength];
        _ = Directory.CreateDirectory(Path.Join(Root, shortSha));
        Directory.CreateSymbolicLink(RuntimeManager.CurrentLink(Root), Path.Join(Root, shortSha));
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            $$"""{"current": "{{shortSha}}", "repo": {{System.Text.Json.JsonSerializer.Serialize(repo)}}}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, shortSha, RuntimeManager.InstalledName),
            $$"""{"sha": "{{sha}}", "ref": "origin/main"}""",
            TestContext.Current.CancellationToken);

        var proc = Refreshing(new FakeProc().Answer(new(0, sha + "\n", ""), "git", "-C", repo, "rev-parse"));
        var host = new RuntimeHost(Root, repo, _temp.Path, false, proc, TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD", "--no-fetch"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains("Already current:", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_refreshes_each_harness_from_the_new_copy_and_restarts_a_web_host_on_an_older_one()
    {
        var (proc, exit) = await InstallCurrentAsync(new RunningWeb("http://127.0.0.1:8090", true, "0123456789ab"));

        Assert.Equal(0, exit);
        Assert.Equal(
            [["devenv", "claude"], ["devenv", "codex"], ["devenv", "agy"], ["devenv", "opencode"], ["tools", "install", "web"]],
            proc.Requests.Where(request => request.Argv[0] == CurrentRig).Select(request => request.Argv.Skip(1).ToArray()));
        Assert.Contains("── rig tools install web\n", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_leaves_a_web_host_alone_when_it_runs_the_current_copy_nothing_answers_or_no_service_runs_it()
    {
        var (current, _) = await InstallCurrentAsync(new RunningWeb("http://127.0.0.1:8090", true, Sha));
        var (absent, _) = await InstallCurrentAsync(null);
        var (byHand, byHandExit) = await InstallCurrentAsync(new RunningWeb("http://127.0.0.1:8090", true, "0123456789ab"), serviceInstalled: false);

        Assert.DoesNotContain(current.Requests, request => request.Argv.Contains("web"));
        Assert.DoesNotContain(absent.Requests, request => request.Argv.Contains("web"));
        Assert.DoesNotContain(byHand.Requests, request => request.Argv.Contains("web"));
        Assert.Equal(0, byHandExit);
    }

    [Fact]
    public async Task A_harness_that_fails_to_refresh_fails_the_install_but_keeps_the_copy()
    {
        var (_, exit) = await InstallCurrentAsync(null, proc => proc.Answer(new(1, "", "hooks.json is not JSON"), CurrentRig, "devenv", "codex"));

        Assert.Equal(1, exit);
        Assert.Contains("! rig devenv codex failed (exit 1): hooks.json is not JSON\n", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("── rig devenv opencode\n", _out.ToString(), StringComparison.Ordinal); // the others still run
        Assert.Equal(Short, new RuntimeManager(new FakeProc(), Root, TimeProvider.System).ReadState().Current);
    }

    [Fact]
    public async Task Doctor_reports_a_web_host_older_than_its_version_report_as_one_install_fixes()
    {
        Installed();
        var host = new RuntimeHost(Root, _temp.Path, _temp.Path, false, new FakeProc(), TimeProvider.System, ReadWeb: _ => Task.FromResult<RunningWeb?>(new RunningWeb("http://127.0.0.1:8090", false, null)));

        Assert.Equal(1, await RunOn(host, "doctor", "--json"));
        Assert.Equal([RuntimeDoctor.WebStale], Ids(_out.ToString()));
    }

    // Runs install against a copy that is already current, so it goes straight to converging, with the web host
    // answering web and its service registered or not; answer adds to the fake. The fake, and the exit code.
    private async Task<(FakeProc Proc, int Exit)> InstallCurrentAsync(RunningWeb? web, Func<FakeProc, FakeProc>? answer = null, bool serviceInstalled = true)
    {
        var repo = PathResolution.Resolve(_temp.Folder("repo-current"));
        var copy = Path.Join(Root, Short);
        if (!Directory.Exists(copy))
        {
            _ = Directory.CreateDirectory(copy);
            Directory.CreateSymbolicLink(RuntimeManager.CurrentLink(Root), copy);
            await File.WriteAllTextAsync(Path.Join(Root, RuntimeManager.StateName), $$"""{"current": "{{Short}}", "repo": {{System.Text.Json.JsonSerializer.Serialize(repo)}}}""", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Join(copy, RuntimeManager.InstalledName), $$"""{"sha": "{{Sha}}", "ref": "origin/main"}""", TestContext.Current.CancellationToken);
        }

        var proc = (answer ?? (fake => fake))(Refreshing(new FakeProc().Answer(new(0, Sha + "\n", ""), "git", "-C", repo, "rev-parse")));
        var host = new RuntimeHost(Root, repo, _temp.Path, false, proc, TimeProvider.System, ReadWeb: _ => Task.FromResult(web), WebInstalled: _ => Task.FromResult(serviceInstalled));
        return (proc, await RunOn(host, "install", "--ref", "HEAD", "--no-fetch"));
    }

    [Fact]
    public async Task Status_renders_question_marks_when_installed_info_fields_are_missing()
    {
        _ = Directory.CreateDirectory(Path.Join(Root, "c1"));
        _ = Directory.CreateDirectory(Path.Join(Root, "p1"));
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "c1", "previous": "p1"}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "c1", RuntimeManager.InstalledName),
            "{}",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Join(Root, "p1", RuntimeManager.InstalledName),
            "{}",
            TestContext.Current.CancellationToken);

        var proc = new FakeProc();
        var exit = await Run(proc, "status");

        Assert.Equal(0, exit);
        Assert.Contains("Current:  c1  ?  ?", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Previous: p1  ?  ?", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_running_from_copy_with_no_state_repo_fails_with_exit_code_2()
    {
        var copy = _temp.Folder("runtime/dummy");
        await File.WriteAllTextAsync(
            Path.Join(Root, RuntimeManager.StateName),
            """{"current": "dummy"}""",
            TestContext.Current.CancellationToken);

        var host = new RuntimeHost(Root, copy, _temp.Path, false, new FakeProc(), TimeProvider.System);
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };

        var exit = await root.Parse(["runtime", "install", "--ref", "HEAD"]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, exit);
        Assert.Contains("No repo to install from", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindCheckout_returns_null_when_no_pyproject_matches()
    {
        var isolated = _temp.Folder("empty-sub/deep");
        Assert.Null(RuntimeCommand.FindCheckout(isolated));
    }

    [Fact]
    public async Task Rollback_handles_exception_and_returns_exit_code_1()
    {
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(Path.Join(Root, RuntimeManager.StateName), "corrupt-json", TestContext.Current.CancellationToken);

        var exit = await Run(new FakeProc(), "rollback");
        Assert.Equal(1, exit);
        Assert.Contains("Rollback failed:", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportShim_branches_exercise_all_outcomes()
    {
        var bin = Path.Join(_temp.Path, ".local", "bin");
        _ = Directory.CreateDirectory(bin);
        var shimPath = Path.Join(bin, "rig");

        // 1. Unchanged: install first time, then second time
        _ = RigShim.Install(shimPath, Root, false);
        var host = new RuntimeHost(Root, _temp.Path, _temp.Path, false, new FakeProc(), TimeProvider.System);
        var cmd = new RuntimeCommand(host, _out);
        cmd.ReportShim();
        Assert.Contains("rig on PATH: ", _out.ToString(), StringComparison.Ordinal);

        // 2. LeftAlone: foreign content
        File.WriteAllText(shimPath, "custom alien script");
        _out.GetStringBuilder().Clear();
        cmd.ReportShim();
        Assert.Contains("Left ", _out.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs the <c>cmd /c mklink /J</c> the runtime uses for its <c>current</c> junction. The fake answers every
    /// command, so without this one's real filesystem effect a later install or rollback would see no link.
    /// </summary>
    private static void RunMklink(ProcRequest request)
    {
        if (OperatingSystem.IsWindows() && request.Argv is ["cmd", "/c", "mklink", "/J", _, _])
        {
            var ran = new SystemProc().Run(request);
            Assert.True(ran.Ok, ran.Err);
        }
    }

    private async Task<int> Run(FakeProc proc, params string[] args)
    {
        var root = new RootCommand
        {
            new RuntimeCommand(new RuntimeHost(Root, _temp.Path, _temp.Path, false, Refreshing(proc), TimeProvider.System), _out).Build(),
        };
        return await root.Parse(["runtime", .. args]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
    }

    private const string Identity = "  1) 39C27D1B \"rig local code signing\"\n";

    private const string UntrustedIdentity = "  1) 39C27D1B \"rig local code signing\" (CSSMERR_TP_NOT_TRUSTED)\n";

    private const string Certificate = "-----BEGIN CERTIFICATE-----\nAA==\n-----END CERTIFICATE-----\n";

    private const string StableRequirement = "designated => identifier \"dev.rtkelly.rig\" and certificate root = H\"39c2\"\n";

    private const string Sha = "1111222233334444555566667777888899990000";

    private static readonly string Short = Sha[..RuntimeManager.ShortShaLength];

    private string LaunchRig => RuntimeManager.Published(RuntimeManager.LaunchFolder(Root), "rig", windows: false);

    // The current copy's rig, which install and rollback run to refresh the harness files.
    private string CurrentRig => RuntimeManager.Published(RuntimeManager.CurrentLink(Root), "rig", windows: false);

    // proc, answering the current copy's rig as a copy that refreshes cleanly.
    private FakeProc Refreshing(FakeProc proc) => proc.Answer(new(0, "", ""), CurrentRig);

    private string CopyRig => RuntimeManager.Published(Path.Join(Root, Short), "rig", windows: false);

    /// <summary>A macOS host, its fake process runner, every plist launchd was asked to bootstrap, and the LaunchAgents folder.</summary>
    private sealed record MacRig(RuntimeHost Host, FakeProc Proc, List<string> Bootstrapped, string Agents);

    /// <summary>
    /// A macOS host whose identity is ready and whose launch copy is signed. launchctl succeeds; bootstrapping an
    /// Accessibility job writes what <paramref name="verdict"/> returns for that job's plist as the job's output.
    /// While install waits for the switch it reads <paramref name="input"/> (none by default) and checks every
    /// <paramref name="recheck"/> (a millisecond by default), for up to <paramref name="promptWait"/> (50ms by default).
    /// <paramref name="wrap"/> stands between rig and the fake processes, to delay or fail particular calls.
    /// </summary>
    private MacRig Mac(
        FakeTrust? trust = null,
        Func<string, string?>? verdict = null,
        bool interactive = false,
        TimeProvider? clock = null,
        Action<ProcRequest>? also = null,
        TextReader? input = null,
        TimeSpan? recheck = null,
        TimeSpan? promptWait = null,
        Func<FakeProc, IProc>? wrap = null)
    {
        verdict ??= _ => AccessibilityHandoff.ResultLine(true) + "\n";
        var jobs = _temp.Folder("jobs");
        var agents = _temp.Folder("agents");
        var bootstrapped = new List<string>();
        var proc = new FakeProc
        {
            BeforeRun = request =>
            {
                also?.Invoke(request);
                if (request.Argv is ["launchctl", "bootstrap", _, var plist])
                {
                    var text = File.ReadAllText(plist);
                    bootstrapped.Add(text);
                    if (Path.GetDirectoryName(plist) == jobs && verdict(text) is { } log)
                    {
                        File.WriteAllText(Path.ChangeExtension(plist, ".log"), log);
                    }
                }
            },
        }
            .Answer(new(0, "", ""), "launchctl")
            .Answer(new(0, Sha + "\n", ""), "git")
            .Answer(new(0, Identity, ""), "security", "find-identity", "-v")
            .Answer(new(0, StableRequirement, ""), "codesign", "--display")
            .Answer(new(0, "", ""), RuntimeManager.Published(RuntimeManager.CurrentLink(Root), "rig", windows: false));
        var used = wrap?.Invoke(proc) ?? proc;
        var mac = new RuntimeMac(
            _ => Task.FromResult(new Rig.Core.Services.Launchd(used, agents, "gui/501")),
            () => new JobsAgentSpec(LaunchRig, _temp.Path, jobs, new Dictionary<string, string>()),
            trust ?? new FakeTrust(),
            TimeSpan.FromMilliseconds(1),
            promptWait ?? TimeSpan.FromMilliseconds(50),
            agents,
            () => interactive,
            input ?? TextReader.Null,
            recheck ?? TimeSpan.FromMilliseconds(1));
        var host = new RuntimeHost(Root, _temp.Path, _temp.Folder("home"), false, used, clock ?? TimeProvider.System, MacOS: true, mac);
        return new MacRig(host, proc, bootstrapped, agents);
    }

    /// <summary>An installed copy of <see cref="Sha"/>, current, and a launch copy cloned from <paramref name="launchSha"/>.</summary>
    private void Installed(string launchSha = Sha)
    {
        var copy = Path.Join(Root, Short);
        _ = Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Join(copy, RuntimeManager.InstalledName), "{}");
        File.WriteAllText(Path.Join(Root, RuntimeManager.StateName), $$"""{"current": "{{Short}}", "previous": null, "repo": "/repo"}""");

        // A junction on Windows, which needs no Developer Mode.
        new SystemDirectoryLinker().Link(RuntimeManager.CurrentLink(Root), copy);
        var launch = RuntimeManager.LaunchFolder(Root);
        _ = Directory.CreateDirectory(RuntimeManager.PublishedFolder(launch));
        File.WriteAllText(LaunchRig, "");
        File.WriteAllText(Path.Join(launch, RuntimeManager.InstalledName), $$"""{"sha": "{{launchSha}}"}""");
    }

    /// <summary>A rig LaunchAgent plist, as <c>tools install</c> writes one, starting <paramref name="program"/>.</summary>
    private static string Agent(MacRig mac, string label, string program, string workingDirectory = "/code")
    {
        var plist = Path.Join(mac.Agents, label + ".plist");
        File.WriteAllText(plist, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{label}</string>
              <key>ProgramArguments</key>
              <array>
                <string>{program}</string>
                <string>web</string>
              </array>
              <key>WorkingDirectory</key>
              <string>{workingDirectory}</string>
            </dict>
            </plist>
            """);
        return plist;
    }

    private Task<int> Install(MacRig mac) => RunOn(mac.Host, "install", "--repo", _temp.Folder("repo"), "--ref", "HEAD", "--no-fetch");

    private async Task<int> RunOn(RuntimeHost host, params string[] args)
    {
        var root = new RootCommand { new RuntimeCommand(host, _out).Build() };
        return await root.Parse(["runtime", .. args]).InvokeAsync(
            new InvocationConfiguration { Output = _out, Error = _error },
            TestContext.Current.CancellationToken);
    }

    private static List<string> Ids(string json) =>
        [.. System.Text.Json.Nodes.JsonNode.Parse(json)!["findings"]!.AsArray().Select(finding => (string)finding!["id"]!)];

    // An identity that is listed but not trusted; with trustTakes, trusting it makes codesign accept it.
    private MacRig UntrustedMac(bool trustTakes, bool interactive = true)
    {
        FakeProc? proc = null;
        var mac = Mac(interactive: interactive, also: request =>
        {
            if (trustTakes && request.Argv is ["security", "add-trusted-cert", ..])
            {
                _ = proc!.Answer(new(0, Identity, ""), "security", "find-identity", "-v");
            }
        });
        proc = mac.Proc
            .Answer(new(0, "", ""), "security", "find-identity", "-v")
            .Answer(new(0, UntrustedIdentity, ""), "security", "find-identity", "-p")
            .Answer(new(0, Certificate, ""), "security", "find-certificate")
            .Answer(new(0, "", ""), "security", "add-trusted-cert")
            .Answer(new(0, "", ""), "codesign", "--force");
        return mac;
    }

    [Fact]
    public async Task Install_from_a_terminal_creates_trusts_and_trial_signs_a_missing_identity()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The trial signs a copy of /usr/bin/true.");
        Installed();
        FakeProc? proc = null;
        var mac = Mac(interactive: true, also: request =>
        {
            if (request.Argv is ["security", "import", ..])
            {
                _ = proc!.Answer(new(0, UntrustedIdentity, ""), "security", "find-identity", "-p");
            }
            else if (request.Argv is ["security", "add-trusted-cert", ..])
            {
                _ = proc!.Answer(new(0, Identity, ""), "security", "find-identity", "-v");
            }
        });
        proc = mac.Proc
            .Answer(new(0, "", ""), "security", "find-identity")
            .Answer(new(0, "", ""), "security", "import")
            .Answer(new(0, "", ""), "security", "add-trusted-cert")
            .Answer(new(0, "", ""), "codesign", "--force");

        var exit = await Install(mac);

        var output = _out.ToString();
        Assert.True(exit == 0, output);
        Assert.Contains("Signing: creating", output, StringComparison.Ordinal);
        Assert.Contains("Signing: trusting it for code signing only", output, StringComparison.Ordinal);
        Assert.Contains("the trial signature holds", output, StringComparison.Ordinal);
        Assert.Contains($"Fixed: signing-missing ({CodeSigning.Identity})", output, StringComparison.Ordinal);
        Assert.EndsWith("Runtime: no open findings.\n", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(_temp.Path, "signing", "rig-code-signing.pem")));
    }

    [Fact]
    public async Task Install_without_a_terminal_never_touches_the_keychain_and_lists_the_identity_as_remaining()
    {
        Installed();
        var mac = Mac(interactive: false);
        _ = mac.Proc.Answer(new(0, "", ""), "security", "find-identity");

        var exit = await Install(mac);

        var output = _out.ToString();
        Assert.True(exit == 0, output);
        Assert.DoesNotContain(mac.Proc.Requests, request => request.Argv is ["security", "import" or "add-trusted-cert", ..]);
        Assert.Contains("Remaining (1):", output, StringComparison.Ordinal);
        Assert.Contains("signing-missing", output, StringComparison.Ordinal);
        Assert.Contains(RuntimeDoctor.InstallFromTerminal, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_a_failed_import_and_exits_1()
    {
        Installed();
        var mac = Mac(interactive: true);
        _ = mac.Proc
            .Answer(new(0, "", ""), "security", "find-identity")
            .Answer(new(1, "", "MAC verification failed"), "security", "import");

        Assert.Equal(1, await Install(mac));
        Assert.Contains("Signing setup failed: security import failed (1): MAC verification failed", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_reports_a_refused_trust_and_exits_1()
    {
        Installed();
        var mac = UntrustedMac(trustTakes: false);
        _ = mac.Proc.Answer(new(1, "", "authorization was denied"), "security", "add-trusted-cert");

        Assert.Equal(1, await Install(mac));
        Assert.Contains("Signing setup failed: security add-trusted-cert exited 1: authorization was denied", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_fails_when_an_untrusted_certificate_cannot_be_exported()
    {
        Installed();
        var mac = UntrustedMac(trustTakes: false);
        _ = mac.Proc.Answer(new(1, "", ""), "security", "find-certificate");

        Assert.Equal(1, await Install(mac));
        Assert.Contains("could not be exported", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_fails_when_trust_does_not_take()
    {
        Installed();

        Assert.Equal(1, await Install(UntrustedMac(trustTakes: false)));
        Assert.Contains("codesign still does not accept", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_signs_twice_and_asks_for_Always_Allow()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The trial signs a copy of /usr/bin/true.");
        Installed();
        var mac = UntrustedMac(trustTakes: true);

        Assert.Equal(0, await Install(mac));
        Assert.Equal(2, mac.Proc.Requests.Count(request => request.Argv is ["codesign", "--force", ..]));
        Assert.Contains("click Always Allow", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("Fixed: signing-untrusted", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_fails_when_the_trial_signature_is_hash_based()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The trial signs a copy of /usr/bin/true.");
        Installed();
        var mac = UntrustedMac(trustTakes: true);
        _ = mac.Proc.Answer(new(0, "designated => cdhash H\"7630\"\n", ""), "codesign", "--display");

        Assert.Equal(1, await Install(mac));
        Assert.Contains("a trial signature did not hold: codesign reports a hash-based requirement", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_fails_when_the_second_trial_signature_waits_again()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The trial signs a copy of /usr/bin/true.");
        Installed();
        var signed = 0;
        FakeProc? proc = null;
        var mac = Mac(interactive: true, also: request =>
        {
            if (request.Argv is ["codesign", "--force", ..] && ++signed == 2)
            {
                _ = proc!.Answer(new(Ran.TimedOut, "", "codesign timed out after 60s"), "codesign", "--force");
            }
            else if (request.Argv is ["security", "add-trusted-cert", ..])
            {
                _ = proc!.Answer(new(0, Identity, ""), "security", "find-identity", "-v");
            }
        });
        proc = mac.Proc
            .Answer(new(0, "", ""), "security", "find-identity", "-v")
            .Answer(new(0, UntrustedIdentity, ""), "security", "find-identity", "-p")
            .Answer(new(0, Certificate, ""), "security", "find-certificate")
            .Answer(new(0, "", ""), "security", "add-trusted-cert")
            .Answer(new(0, "", ""), "codesign", "--force");

        Assert.Equal(1, await Install(mac));
        Assert.Contains(
            "Signing setup failed: the second trial signature did not hold: codesign is waiting for keychain approval",
            _out.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_whose_signing_fails_keeps_the_signed_launch_folder_and_exits_1()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symlinks needs developer mode on Windows.");
        Installed(launchSha: "aaaaaaaaaaaabbbb");
        var proc = new FakeProc()
            .Answer(new(0, Sha + "\n", ""), "git")
            .Answer(new(0, Identity, ""), "security", "find-identity", "-v")
            .Answer(new(Ran.TimedOut, "", "codesign timed out after 60s"), "codesign", "--force")
            .Answer(new(0, StableRequirement, ""), "codesign", "--display");

        var exit = await RunOn(new RuntimeHost(Root, _temp.Path, _temp.Folder("home"), false, proc, TimeProvider.System, MacOS: true), "install", "--repo", _temp.Folder("repo"), "--ref", "HEAD", "--no-fetch");

        var output = _out.ToString();
        Assert.Equal(1, exit);
        Assert.Contains("Already current", output, StringComparison.Ordinal);
        Assert.Contains($"Installed {Short}, but signing failed, so the launch folder still runs aaaaaaaaaaaa: codesign is waiting for keychain approval", output, StringComparison.Ordinal);
        Assert.Contains("Always Allow", output, StringComparison.Ordinal);
        Assert.Contains("aaaaaaaaaaaabbbb", await File.ReadAllTextAsync(Path.Join(RuntimeManager.LaunchFolder(Root), RuntimeManager.InstalledName), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_points_a_loaded_agent_at_the_launch_copy_and_reloads_it()
    {
        Installed();
        var mac = Mac();
        var plist = Agent(mac, "com.rtkelly.rig.web", CopyRig);
        var before = await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken);

        var exit = await Install(mac);

        var output = _out.ToString();
        var after = await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken);
        Assert.True(exit == 0, output);
        Assert.Equal(before.Replace(CopyRig, LaunchRig, StringComparison.Ordinal), after);
        Assert.Contains(mac.Proc.Requests, request => request.Argv is ["launchctl", "bootout", _, var path] && path == plist);
        Assert.Contains(mac.Proc.Requests, request => request.Argv is ["launchctl", "bootstrap", _, var path] && path == plist);
        Assert.Contains($"Pointed com.rtkelly.rig.web at {LaunchRig} and reloaded it.", output, StringComparison.Ordinal);
        Assert.Contains("Fixed: agent-not-launch (com.rtkelly.rig.web)", output, StringComparison.Ordinal);
        Assert.EndsWith("Runtime: no open findings.\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_moves_an_agent_out_of_a_copy_it_would_prune_in_the_same_write()
    {
        Installed();
        var mac = Mac();
        var old = Path.Join(Root, "aaaaaaaaaaaa");
        var launch = RuntimeManager.LaunchFolder(Root);
        var plist = Agent(mac, LaunchdJobsAgent.Label, LaunchRig, old);
        var before = await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken);

        var exit = await Install(mac);

        var output = _out.ToString();
        Assert.True(exit == 0, output);
        Assert.Equal(before.Replace($"<string>{old}</string>", $"<string>{launch}</string>", StringComparison.Ordinal), await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken));
        Assert.Contains($"Pointed {LaunchdJobsAgent.Label} at the working folder {launch} and reloaded it.", output, StringComparison.Ordinal);
        Assert.Contains($"Fixed: agent-workdir-copy ({LaunchdJobsAgent.Label})", output, StringComparison.Ordinal);
        Assert.EndsWith("Runtime: no open findings.\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_points_an_unloaded_agent_at_the_launch_copy_without_starting_it()
    {
        Installed();
        var mac = Mac();
        _ = mac.Proc.Answer(new(113, "", "Could not find service"), "launchctl", "print");
        var plist = Agent(mac, LaunchdJobsAgent.Label, CopyRig);

        Assert.Equal(0, await Install(mac));

        Assert.Contains(LaunchRig, await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.DoesNotContain(mac.Proc.Requests, request => request.Argv.Contains(plist));
        Assert.Contains("it is not loaded, so it starts there when it next loads", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_leaves_an_agent_that_runs_a_checkout_alone()
    {
        Installed();
        var mac = Mac();
        var plist = Agent(mac, "com.rtkelly.rig.dev", "/usr/local/share/dotnet/dotnet");
        var before = await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken);

        Assert.Equal(0, await Install(mac));

        Assert.Equal(before, await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("Pointed", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_without_a_terminal_says_in_one_line_how_to_get_Accessibility()
    {
        Installed();
        var trust = new FakeTrust();
        var mac = Mac(trust, _ => AccessibilityHandoff.ResultLine(false) + "\n", interactive: false);

        Assert.Equal(0, await Install(mac));

        var output = _out.ToString();
        Assert.Contains("Accessibility: the launch copy is not trusted; rerun `rig runtime install` from a terminal and macOS will ask.", output, StringComparison.Ordinal);
        Assert.All(mac.Bootstrapped, plist => Assert.DoesNotContain(AccessibilityHandoff.PromptMode, plist, StringComparison.Ordinal));
        Assert.Contains("Remaining (1):", output, StringComparison.Ordinal);
        Assert.Contains("accessibility-untrusted", output, StringComparison.Ordinal);
    }

    // macOS caches a process's trust for its life, so the prompting job never sees the switch: it answers at once, and
    // install sees the grant only through a fresh --check job.
    [Fact]
    public async Task Install_from_a_terminal_has_the_launch_copy_ask_then_sees_the_grant_from_a_fresh_check()
    {
        Installed();
        var mac = Mac(verdict: SwitchedOnAfterChecks(2), interactive: true, promptWait: TimeSpan.FromMinutes(1));

        Assert.Equal(0, await Install(mac));

        var output = _out.ToString();
        Assert.Contains("switch rig on, then press Enter (or wait; checking every 0s", output, StringComparison.Ordinal);
        Assert.Contains("Accessibility: granted.", output, StringComparison.Ordinal);
        Assert.Contains("Fixed: accessibility-untrusted", output, StringComparison.Ordinal);
        Assert.EndsWith("Runtime: no open findings.\n", output, StringComparison.Ordinal);
        var modes = Modes(mac);
        Assert.Equal(1, modes.Count(mode => mode == AccessibilityHandoff.PromptMode));
        Assert.True(modes.SkipWhile(mode => mode != AccessibilityHandoff.PromptMode).Count(mode => mode == AccessibilityHandoff.CheckMode) >= 2);
    }

    [Fact]
    public async Task Install_waiting_for_the_switch_checks_again_at_once_when_Enter_is_pressed()
    {
        Installed();

        // A recheck far beyond any test's life: only Enter can bring the second look forward.
        var mac = Mac(verdict: SwitchedOnAfterChecks(1), interactive: true, input: new StringReader("\n"), recheck: TimeSpan.FromHours(1), promptWait: TimeSpan.FromMinutes(10));

        Assert.Equal(0, await Install(mac));

        Assert.Contains("Accessibility: granted.", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Install_from_a_terminal_that_is_not_switched_on_says_where_to_switch_it()
    {
        Installed();
        var mac = Mac(verdict: _ => AccessibilityHandoff.ResultLine(false) + "\n", interactive: true);

        Assert.Equal(0, await Install(mac));

        var output = _out.ToString();
        Assert.Contains("Accessibility: not granted yet.", output, StringComparison.Ordinal);
        Assert.Contains(RuntimeCommand.AccessibilitySettings, output, StringComparison.Ordinal);
        Assert.Contains("accessibility-untrusted", output, StringComparison.Ordinal);
        Assert.Equal(1, Modes(mac).Count(mode => mode == AccessibilityHandoff.PromptMode));
    }

    // A terminal that fails to read ends input; install still waits on the clock and sees the grant.
    [Fact]
    public async Task Install_whose_terminal_cannot_be_read_waits_on_the_clock()
    {
        Installed();
        var input = new StringReader("\n");
        input.Dispose();
        var mac = Mac(verdict: SwitchedOnAfterChecks(1), interactive: true, input: input, promptWait: TimeSpan.FromMinutes(1));

        Assert.Equal(0, await Install(mac));

        Assert.Contains("Accessibility: granted.", _out.ToString(), StringComparison.Ordinal);
    }

    // Each look at the clock moves it a minute: the wait starts with 30s left, so after one delay the time is up and
    // install launches no further check.
    [Fact]
    public async Task Install_launches_no_check_once_the_switch_wait_has_run_out()
    {
        Installed();
        var mac = Mac(verdict: _ => AccessibilityHandoff.ResultLine(false) + "\n", interactive: true, promptWait: TimeSpan.FromSeconds(90), clock: new JumpingClock());

        Assert.Equal(0, await Install(mac));

        Assert.Contains("Accessibility: not granted yet.", _out.ToString(), StringComparison.Ordinal);
        Assert.Equal(AccessibilityHandoff.PromptMode, Modes(mac)[^1]);
    }

    // The first check after the prompt leaves its job behind; the second is clean and trusted. The lingering job is
    // still reported.
    [Fact]
    public async Task Install_keeps_a_lingering_check_job_a_later_check_does_not_report()
    {
        Installed();
        var clock = new UnloadOnDemandClock();
        var mac = Mac(
            verdict: SwitchedOnAfterChecks(2),
            interactive: true,
            promptWait: TimeSpan.FromMinutes(1),
            clock: clock,
            wrap: proc => new FirstCheckAfterPromptHangs(proc, clock));

        Assert.Equal(0, await Install(mac));

        var output = _out.ToString();
        Assert.Contains("Accessibility: granted.", output, StringComparison.Ordinal);
        Assert.Contains("accessibility-job-lingering", output, StringComparison.Ordinal);
    }

    // A prompting job that gave no verdict showed no dialog, so install does not wait for a switch nobody was offered.
    [Fact]
    public async Task Install_whose_prompting_job_gives_no_verdict_does_not_wait_for_the_switch()
    {
        Installed();
        var mac = Mac(
            verdict: plist => plist.Contains(AccessibilityHandoff.PromptMode, StringComparison.Ordinal) ? "" : AccessibilityHandoff.ResultLine(false) + "\n",
            interactive: true,
            promptWait: TimeSpan.FromMinutes(1),
            clock: new JumpingClock());

        Assert.Equal(0, await Install(mac));

        var output = _out.ToString();
        Assert.DoesNotContain("press Enter", output, StringComparison.Ordinal);
        Assert.Contains("Accessibility: not granted yet.", output, StringComparison.Ordinal);
        Assert.Equal(AccessibilityHandoff.PromptMode, Modes(mac)[^1]);
    }

    /// <summary>
    /// A verdict that is never trusted for the prompting job, and trusted for a --check job only once
    /// <paramref name="checks"/> of them have run since the prompt, as if rig were switched on meanwhile.
    /// </summary>
    private static Func<string, string?> SwitchedOnAfterChecks(int checks)
    {
        var asked = false;
        var since = 0;
        return plist =>
        {
            var prompting = plist.Contains(AccessibilityHandoff.PromptMode, StringComparison.Ordinal);
            asked |= prompting;
            since += asked && !prompting ? 1 : 0;
            return AccessibilityHandoff.ResultLine(!prompting && since >= checks) + "\n";
        };
    }

    /// <summary>The mode of each Accessibility job launchd was asked to bootstrap, in order.</summary>
    private static List<string> Modes(MacRig mac) =>
    [
        .. mac.Bootstrapped
            .Where(plist => plist.Contains(AccessibilityHandoff.Label, StringComparison.Ordinal))
            .Select(plist => plist.Contains(AccessibilityHandoff.PromptMode, StringComparison.Ordinal) ? AccessibilityHandoff.PromptMode : AccessibilityHandoff.CheckMode),
    ];

    [Fact]
    public async Task Doctor_off_macOS_with_an_install_has_no_findings()
    {
        _ = Directory.CreateDirectory(Root);
        await File.WriteAllTextAsync(Path.Join(Root, RuntimeManager.StateName), $$"""{"current": "{{Short}}"}""", TestContext.Current.CancellationToken);
        var proc = new FakeProc();

        Assert.Equal(0, await RunOn(new RuntimeHost(Root, _temp.Path, _temp.Path, false, proc, TimeProvider.System), "doctor"));
        Assert.Equal($"Runtime doctor (linux)  {Root}\n✓ No findings.\n", _out.ToString());
        Assert.Empty(proc.Requests);
    }

    [Fact]
    public async Task Doctor_without_an_install_reports_it_as_JSON_and_exits_1()
    {
        Assert.Equal(1, await RunOn(new RuntimeHost(Root, _temp.Path, _temp.Path, true, new FakeProc(), TimeProvider.System), "doctor", "--json"));

        var json = System.Text.Json.Nodes.JsonNode.Parse(_out.ToString())!;
        Assert.Equal("windows", (string)json["platform"]!);
        Assert.Equal(1, (int)json["issues"]!);
        var finding = json["findings"]![0]!;
        Assert.Equal("runtime-missing", (string)finding["id"]!);
        Assert.Equal("error", (string)finding["severity"]!);
        Assert.Equal(RuntimeDoctor.Install, (string)finding["fix"]!);
        Assert.True((bool)finding["install_fixes"]!);
    }

    [Fact]
    public async Task Doctor_on_a_healthy_mac_has_no_findings()
    {
        Installed();

        Assert.Equal(0, await RunOn(Mac().Host, "doctor"));
        Assert.EndsWith("✓ No findings.\n", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_lists_each_finding_with_its_fix_and_does_not_ask_an_old_launch_copy()
    {
        Installed(launchSha: "aaaaaaaaaaaabbbb");
        var mac = Mac();
        _ = Agent(mac, "com.rtkelly.rig.web", CopyRig);

        Assert.Equal(1, await RunOn(mac.Host, "doctor"));

        var output = _out.ToString();
        Assert.Contains("launch-stale", output, StringComparison.Ordinal);
        Assert.Contains("agent-not-launch", output, StringComparison.Ordinal);
        Assert.Contains("accessibility-unchecked", output, StringComparison.Ordinal);
        Assert.Contains($"fix: {RuntimeDoctor.Install}", output, StringComparison.Ordinal);
        Assert.Contains("`rig runtime install` fixes the findings whose fix names it.", output, StringComparison.Ordinal);
        Assert.Empty(mac.Bootstrapped);
    }

    // `rig runtime doctor` is allowed for agents without asking, so it must stay read-only: in particular it asks for
    // Accessibility only through the non-prompting --check job, even from a terminal and with everything else wrong.
    [Fact]
    public async Task Doctor_never_takes_the_prompting_path_or_changes_anything()
    {
        Installed();
        var trust = new FakeTrust();
        var mac = Mac(trust, _ => AccessibilityHandoff.ResultLine(false) + "\n", interactive: true);
        _ = mac.Proc.Answer(new(0, "", ""), "security", "find-identity");
        var plist = Agent(mac, "com.rtkelly.rig.web", CopyRig);
        var before = await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken);

        Assert.Equal(1, await RunOn(mac.Host, "doctor", "--json"));

        Assert.Equal(["signing-missing", "agent-not-launch", "accessibility-untrusted"], Ids(_out.ToString()));
        var job = Assert.Single(mac.Bootstrapped);
        Assert.Contains($"<string>{AccessibilityHandoff.CheckMode}</string>", job, StringComparison.Ordinal);
        Assert.DoesNotContain(AccessibilityHandoff.PromptMode, job, StringComparison.Ordinal);
        Assert.Equal(0, trust.Prompts);
        Assert.Equal(before, await File.ReadAllTextAsync(plist, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(mac.Proc.Requests, request => request.Argv.Contains(plist));
        Assert.DoesNotContain(mac.Proc.Requests, request => request.Argv is ["codesign", "--force", ..] or ["security", "import" or "add-trusted-cert", ..]);

        // The one-shot job is booted out, and its plist and log are gone from the jobs folder.
        var jobs = _temp.Folder("jobs");
        var handoff = Assert.Single(mac.Proc.Requests, request => request.Argv is ["launchctl", "bootstrap", ..]).Argv[^1];
        Assert.Equal(jobs, Path.GetDirectoryName(handoff));
        Assert.Contains(mac.Proc.Requests, request => request.Argv.SequenceEqual(["launchctl", "bootout", "gui/501", handoff]));
        Assert.Empty(Directory.GetFiles(jobs, AccessibilityHandoff.Label + "*"));
        Assert.Empty(Directory.GetFiles(mac.Agents, AccessibilityHandoff.Label + "*"));
    }

    [Fact]
    public async Task Doctor_reports_an_old_launch_copy_at_once_once_its_job_exits()
    {
        Installed();
        // The clock passes the 30s deadline by its next reading, so only the exit check, which comes first, can end the wait
        // with "exited"; a wait that ran out says "nothing within" instead.
        var mac = Mac(verdict: _ => "rig: Unrecognized command or argument 'accessibility'.\n", clock: new JumpingClock());
        _ = mac.Proc.Answer(new(0, "gui/501/x = {\n\tstate = not running\n\truns = 1\n\tlast exit code = 1\n}\n", ""), "launchctl", "print");

        Assert.Equal(1, await RunOn(mac.Host, "doctor", "--json"));

        Assert.Equal(["accessibility-unknown"], Ids(_out.ToString()));
        Assert.Contains("exited without one. rig: Unrecognized command", _out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("nothing within", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_reports_an_Accessibility_check_that_gives_no_verdict()
    {
        Installed();
        var mac = Mac(verdict: _ => "rig: Unrecognized command or argument 'accessibility'.\n", clock: new JumpingClock());

        Assert.Equal(1, await RunOn(mac.Host, "doctor", "--json"));

        Assert.Equal(["accessibility-unknown"], Ids(_out.ToString()));
        Assert.Contains("Unrecognized command", _out.ToString(), StringComparison.Ordinal);
        Assert.Contains("nothing within 30s", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_reports_a_refused_bootstrap_as_no_verdict()
    {
        Installed();
        var mac = Mac();
        _ = mac.Proc.Answer(new(5, "", "Bootstrap failed: 5: Input/output error"), "launchctl", "bootstrap");

        Assert.Equal(1, await RunOn(mac.Host, "doctor", "--json"));

        Assert.Equal(["accessibility-unknown"], Ids(_out.ToString()));
        Assert.Contains("Input/output error", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accessibility_off_macOS_does_nothing()
    {
        Assert.Equal(0, await RunOn(new RuntimeHost(Root, _temp.Path, _temp.Path, false, new FakeProc(), TimeProvider.System), "accessibility"));
        Assert.Contains("nothing to do here", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accessibility_without_a_mode_points_at_doctor_and_install()
    {
        Assert.Equal(1, await RunOn(Mac().Host, "accessibility"));
        Assert.Contains("run those instead", _out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accessibility_check_reports_this_process_without_asking()
    {
        var trust = new FakeTrust { IsTrusted = true };
        var mac = Mac(trust);

        Assert.Equal(0, await RunOn(mac.Host, "accessibility", "--check"));
        Assert.Equal("accessibility: trusted\n", _out.ToString());
        Assert.Equal(0, trust.Prompts);
        Assert.Empty(mac.Proc.Requests);
    }

    [Fact]
    public async Task Accessibility_prompt_when_already_trusted_answers_at_once()
    {
        var trust = new FakeTrust { IsTrusted = true };

        Assert.Equal(0, await RunOn(Mac(trust).Host, "accessibility", "--prompt"));
        Assert.Equal("accessibility: trusted\n", _out.ToString());
        Assert.Equal(1, trust.Prompts);
    }

    // This process would never see the switch, since macOS caches its trust, so it asks once and answers without waiting.
    [Fact]
    public async Task Accessibility_prompt_asks_once_and_answers_without_waiting()
    {
        var trust = new FakeTrust();

        Assert.Equal(0, await RunOn(Mac(trust).Host, "accessibility", "--prompt"));
        Assert.Equal("accessibility: not trusted\n", _out.ToString());
        Assert.Equal(1, trust.Prompts);
    }

    /// <summary>System time, except that the bootout time limit passes only when <see cref="GiveUpOnBootout"/> says.</summary>
    private sealed class UnloadOnDemandClock : TimeProvider
    {
        private (TimerCallback Callback, object? State)? _unload;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != AccessibilityHandoff.UnloadWait)
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }

            _unload = (callback, state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }

        public void GiveUpOnBootout()
        {
            if (_unload is var (callback, state))
            {
                callback(state);
            }
        }
    }

    /// <summary>Hangs the bootout of the first --check job started after the prompting one, until its time limit passes.</summary>
    private sealed class FirstCheckAfterPromptHangs(FakeProc inner, UnloadOnDemandClock clock) : IProc
    {
        private bool _prompted;
        private bool _armed;
        private bool _hung;

        public Ran Run(ProcRequest request) => inner.Run(request);

        public async Task<Ran> RunAsync(ProcRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Argv is ["launchctl", "bootstrap", _, var plist])
            {
                var text = await File.ReadAllTextAsync(plist, cancellationToken).ConfigureAwait(false);
                _armed = _prompted && !_hung && text.Contains(AccessibilityHandoff.CheckMode, StringComparison.Ordinal);
                _prompted |= text.Contains(AccessibilityHandoff.PromptMode, StringComparison.Ordinal);
            }

            if (_armed && request.Argv is ["launchctl", "bootout", ..])
            {
                _armed = false;
                _hung = true;
                clock.GiveUpOnBootout();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return await inner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A clock that moves a minute every time it is read, so any wait ends at its first look.</summary>
    private sealed class JumpingClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now = _now.AddMinutes(1);
    }

    /// <summary>An Accessibility trust fixed at <see cref="IsTrusted"/>, counting its prompts.</summary>
    private sealed class FakeTrust : IAccessibilityTrust
    {
        public bool IsTrusted { get; init; }

        public int Prompts { get; private set; }

        public bool Trusted() => IsTrusted;

        public bool Prompt()
        {
            Prompts++;
            return IsTrusted;
        }
    }
}
