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

    private string Write(string json)
    {
        var path = _dir.File($"factory-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }
}
