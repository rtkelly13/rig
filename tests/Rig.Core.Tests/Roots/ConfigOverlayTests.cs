using Rig.Core.Layout;
using Rig.Core.Roots;

namespace Rig.Core.Tests.Roots;

/// <summary>Finding this machine's own config folder, and refusing one that was asked for but cannot be used.</summary>
public sealed class ConfigOverlayTests : IDisposable
{
    private const string AnyFile = "repo_policies.json";

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string CodeRoot => Path.Join(_dir.Path, "code");

    private ConfigOverlay Resolve(string? configured) => ConfigOverlay.Resolve(configured, _dir.Path, CodeRoot);

    private void MachineFile(string json) => File.WriteAllText(_dir.File(".rig/machine.json"), json);

    [Fact]
    public void Without_a_setting_there_is_no_overlay()
    {
        Assert.Null(Resolve(null).FileFor(AnyFile));
        Assert.Null(Resolve("   ").FileFor(AnyFile));

        MachineFile("""{"schema": "rig.machine/1"}""");
        Assert.Null(Resolve(null).FileFor(AnyFile));
    }

    [Fact]
    public void The_environment_variable_wins_and_paths_expand()
    {
        MachineFile("""{"schema": "rig.machine/1", "config_dir": "~/from-file"}""");

        Assert.Equal(Path.GetFullPath(Path.Join(_dir.Path, "from-env")), Resolve("~/from-env").Dir);
        Assert.Equal(Path.GetFullPath(_dir.Path), Resolve("~").Dir);
        Assert.Equal(Path.GetFullPath(Path.Join(CodeRoot, "acme", "config")), Resolve("acme/config").Dir);
        Assert.Equal(Path.GetFullPath(Path.Join(_dir.Path, "from-file")), Resolve(null).Dir);
    }

    [Fact]
    public void A_file_missing_from_the_folder_is_still_named()
    {
        var folder = _dir.Folder("own");

        Assert.Equal(Path.Join(Path.GetFullPath(folder), AnyFile), Resolve(folder).FileFor(AnyFile));
    }

    [Fact]
    public void A_folder_that_does_not_exist_is_an_error_not_an_absent_overlay()
    {
        var error = Assert.Throws<InvalidDataException>(() => Resolve("~/gone").FileFor(AnyFile));

        Assert.StartsWith(Path.GetFullPath(Path.Join(_dir.Path, "gone")), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"schema": "rig.machine/2", "config_dir": "~/own"}""", "$.schema")]
    [InlineData("""{"schema": 1, "config_dir": "~/own"}""", "$.schema")]
    [InlineData("""{"schema": "rig.machine/1", "config_dir": 42}""", "$.config_dir")]
    [InlineData("""{"schema": "rig.machine/1", "config_dir": "  "}""", "$.config_dir")]
    [InlineData("""{"schema": "rig.machine/1", "config_dir": null}""", "$.config_dir")]
    [InlineData("[]", "$: expected an object")]
    [InlineData("{ not json", "machine.json")]
    public void A_malformed_machine_file_waits_until_a_command_needs_the_overlay(string json, string expected)
    {
        _ = _dir.Folder("own");
        MachineFile(json);

        var overlay = Resolve(null);

        var error = Assert.Throws<InvalidDataException>(() => overlay.FileFor(AnyFile));
        Assert.Contains("machine.json", error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_estate_layout_takes_the_overlay_from_the_machine_file()
    {
        var rig = _dir.Folder("code/personal/rig");
        var own = _dir.Folder("code/acme/config");
        MachineFile("""{"schema": "rig.machine/1", "config_dir": "acme/config"}""");

        var layout = EstateLayout.Resolve(new EstateInputs(
            name => name == RigCheckout.HomeVariable ? rig : null,
            _dir.Path,
            _dir.Path,
            Path.Join(_dir.Path, "no-appdata")));

        Assert.Equal(Path.Join(Path.GetFullPath(own), AnyFile), layout.Overlay(AnyFile));
    }

    [Fact]
    public void A_setting_that_is_not_a_path_waits_until_a_command_needs_the_overlay()
    {
        var fromVariable = Resolve("own\0config");
        MachineFile("""{"schema": "rig.machine/1", "config_dir": "own\u0000config"}""");
        var fromFile = Resolve(null);

        Assert.StartsWith($"{ConfigOverlay.EnvironmentVariable}: expected a folder path", Assert.Throws<InvalidDataException>(() => fromVariable.FileFor(AnyFile)).Message, StringComparison.Ordinal);
        Assert.Contains("$.config_dir: expected a folder path", Assert.Throws<InvalidDataException>(() => fromFile.FileFor(AnyFile)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_file_that_cannot_be_read_is_an_error_not_an_absent_overlay()
    {
        _ = _dir.Folder(".rig/machine.json");

        var error = Assert.Throws<InvalidDataException>(() => Resolve(null).FileFor(AnyFile));

        Assert.Contains("machine.json: the file cannot be read", error.Message, StringComparison.Ordinal);
    }
}
