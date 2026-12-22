using Rig.Core.Storage;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Workspace;

/// <summary><see cref="MachineConfig.Factory"/> and <see cref="FactoryKey"/> over temp config. The key file is never read.</summary>
public sealed class FactoryKeyTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void A_home_relative_key_path_resolves_under_home()
    {
        var path = Write("""{"tools": {"factory": {"app_id": " 6327930 ", "key_path": " ~/.config/labs-factory/private-key.pem "}}}""");

        Assert.Equal(new FactoryApp("6327930", Path.Join("/home/ryank", ".config/labs-factory/private-key.pem")), MachineConfig.Factory(path, "/home/ryank"));
    }

    [Fact]
    public void An_absolute_key_path_is_kept()
    {
        var path = Write("""{"tools": {"factory": {"app_id": "6327930", "key_path": "/var/keys/app.pem"}}}""");

        Assert.Equal("/var/keys/app.pem", MachineConfig.Factory(path, "/home/ryank")!.KeyPath);
    }

    [Theory]
    [InlineData("""{"tools": {"factory": {"app_id": "6327930"}}}""")]
    [InlineData("""{"tools": {"factory": {"key_path": "~/.config/labs-factory/private-key.pem"}}}""")]
    [InlineData("""{"tools": {"factory": {"app_id": "app", "key_path": "key.pem"}}}""")]
    [InlineData("""{"tools": {"factory": {"app_id": 6327930, "key_path": "key.pem"}}}""")]
    [InlineData("{not json")]
    public void A_factory_block_without_both_text_fields_is_unset(string json) =>
        Assert.Null(MachineConfig.Factory(Write(json), "/home/ryank"));

    [Theory]
    [InlineData("""{"role": "personal"}""", MachineRole.Personal)]
    [InlineData("""{"role": " Factory "}""", MachineRole.Factory)]
    [InlineData("""{"role": "lab"}""", MachineRole.Unset)]
    [InlineData("""{"role": 1}""", MachineRole.Unset)]
    [InlineData("{not json", MachineRole.Unset)]
    public void Role_is_personal_or_factory_and_anything_else_is_unset(string json, MachineRole role) =>
        Assert.Equal(role, MachineConfig.Role(Write(json)));

    [Fact]
    public void Doctor_reports_each_state_without_a_key()
    {
        var path = Write("""{"tools": {"factory": {"app_id": "6327930", "key_path": "key.pem"}}}""");
        var key = Path.Join("/home/ryank", "key.pem");

        Assert.Equal("unconfigured", FactoryKey.Line(FactoryKey.Inspect(_dir.File("missing.json"), "/home/ryank", _ => true)));
        Assert.Equal($"missing app_id=6327930 key={key}", FactoryKey.Line(FactoryKey.Inspect(path, "/home/ryank", _ => false)));
        Assert.Equal($"loose app_id=6327930 key={key}", FactoryKey.Line(FactoryKey.Inspect(path, "/home/ryank", _ => true, _ => 0x1a4)));
        var present = FactoryKey.Inspect(path, "/home/ryank", _ => true, _ => 0x180);
        Assert.Equal($"present app_id=6327930 key={key}", FactoryKey.Line(present));
        Assert.Equal(0, FactoryKey.ExitCode(present.State));
        Assert.Equal(1, FactoryKey.ExitCode(FactoryKeyState.Loose));
    }

    [Fact]
    public void The_machine_file_wins_and_a_missing_field_falls_back()
    {
        var home = _dir.Path;
        var workspace = Write("""{"role":"personal","tools":{"factory":{"app_id":"6327930","key_path":"~/.config/labs-factory/private-key.pem"}}}""");
        Directory.CreateDirectory(Path.Join(home, ".rig"));
        File.WriteAllText(MachineConfig.MachineFile(home), """{"schema":"rig.machine/1","role":"factory"}""");

        var stated = MachineConfig.Load(home, workspace);

        Assert.Equal(MachineRole.Factory, stated.Role);
        Assert.Equal(Path.Join(home, ".config/labs-factory/private-key.pem"), stated.App!.KeyPath);
    }

    [Fact]
    public void An_unknown_machine_schema_is_skipped_and_a_bad_role_is_not()
    {
        var home = _dir.Path;
        var workspace = Write("""{"role":"personal"}""");
        Directory.CreateDirectory(Path.Join(home, ".rig"));
        var machine = MachineConfig.MachineFile(home);
        File.WriteAllText(machine, """{"schema":"rig.machine/2","role":"factory"}""");

        Assert.Equal(MachineRole.Personal, MachineConfig.Load(home, workspace).Role);

        File.WriteAllText(machine, """{"schema":"rig.machine/1","role":"lab"}""");

        Assert.Equal(MachineRole.Unset, MachineConfig.Load(home, workspace).Role);

        File.WriteAllText(machine, """{"schema":2,"role":"factory"}""");
        Assert.Equal(MachineRole.Personal, MachineConfig.Load(home, workspace).Role);

        File.WriteAllText(machine, """{"schema":" ","role":"factory"}""");
        Assert.Equal(MachineRole.Personal, MachineConfig.Load(home, workspace).Role);

        File.WriteAllText(machine, """{"schema":null,"role":"factory"}""");
        Assert.Equal(MachineRole.Personal, MachineConfig.Load(home, workspace).Role);

        File.WriteAllText(machine, """{"role":"factory"}""");
        Assert.Equal(MachineRole.Factory, MachineConfig.Load(home, workspace).Role);
    }

    [Fact]
    public void The_machine_file_factory_block_is_the_app()
    {
        var home = _dir.Path;
        Directory.CreateDirectory(Path.Join(home, ".rig"));
        File.WriteAllText(
            MachineConfig.MachineFile(home),
            """{"schema":"rig.machine/1","role":"factory","factory":{"app_id":"6327930","key_path":"/var/keys/app.pem"}}""");

        var stated = MachineConfig.Load(home, _dir.File("missing.json"));

        Assert.Equal(new FactoryApp("6327930", "/var/keys/app.pem"), stated.App);
    }

    private string Write(string json)
    {
        var path = _dir.File($"factory-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }
}
