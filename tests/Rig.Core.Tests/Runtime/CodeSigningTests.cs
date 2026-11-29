using Rig.Core.Processes;
using Rig.Core.Runtime;
using Rig.Core.Tests.Fakes;

namespace Rig.Core.Tests.Runtime;

/// <summary><c>CodeSigning</c> over a fake <c>security</c> and <c>codesign</c>: what it asks them and how it reads their answers.</summary>
public sealed class CodeSigningTests : IDisposable
{
    private const string Listed = "  1) 39C27D1B \"rig local code signing\"\n     1 identities found\n";
    private const string Untrusted = "  1) 39C27D1B \"rig local code signing\" (CSSMERR_TP_NOT_TRUSTED)\n";

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private CodeSigning Signing(FakeProc proc) => new(proc, _temp.Path);

    [Fact]
    public void State_is_ready_when_codesign_lists_the_identity_as_valid()
    {
        var proc = new FakeProc().Answer(new(0, Listed, ""), "security", "find-identity", "-v");

        Assert.Equal(SigningState.Ready, Signing(proc).State());
    }

    [Fact]
    public void State_is_untrusted_when_only_the_unfiltered_list_has_it()
    {
        var proc = new FakeProc()
            .Answer(new(0, "     0 valid identities found\n", ""), "security", "find-identity", "-v")
            .Answer(new(0, Untrusted, ""), "security", "find-identity", "-p");

        Assert.Equal(SigningState.Untrusted, Signing(proc).State());
    }

    [Fact]
    public void State_is_missing_when_security_cannot_answer()
    {
        Assert.Equal(SigningState.Missing, Signing(new FakeProc()).State());
    }

    [Fact]
    public void Create_imports_a_key_codesign_may_use_then_deletes_the_exported_bundle()
    {
        string? bundle = null;
        var existed = false;
        var proc = new FakeProc
        {
            BeforeRun = request =>
            {
                bundle = request.Argv[2];
                existed = File.Exists(bundle);
            },
        }.Answer(new(0, "1 identity imported.\n", ""), "security", "import");
        var pem = Path.Join(_temp.Path, "signing", "rig.pem");

        Signing(proc).Create(pem);

        var import = Assert.Single(proc.Requests).Argv;
        Assert.Equal(["-k", Path.Join(_temp.Path, "Library", "Keychains", "login.keychain-db")], import.Skip(3).Take(2));
        Assert.Equal(["-T", "/usr/bin/codesign"], import.TakeLast(2));
        Assert.True(existed);
        Assert.False(File.Exists(bundle));
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", File.ReadAllText(pem), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_says_why_an_import_failed()
    {
        var proc = new FakeProc().Answer(new(1, "", "MAC verification failed"), "security", "import");

        var error = Assert.Throws<RuntimeInstallException>(() => Signing(proc).Create(Path.Join(_temp.Path, "rig.pem")));

        Assert.Contains("MAC verification failed", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(_temp.Path, "*.p12"));
    }

    [Fact]
    public void Export_writes_the_keychain_copy_when_there_is_one()
    {
        var proc = new FakeProc().Answer(new(0, "-----BEGIN CERTIFICATE-----\nAA==\n-----END CERTIFICATE-----\n", ""), "security", "find-certificate");
        var pem = Path.Join(_temp.Path, "out", "rig.pem");

        Assert.True(Signing(proc).Export(pem));
        Assert.Contains("BEGIN CERTIFICATE", File.ReadAllText(pem), StringComparison.Ordinal);
        Assert.False(Signing(new FakeProc()).Export(Path.Join(_temp.Path, "none.pem")));
    }

    [Fact]
    public void Trust_limits_the_certificate_to_code_signing()
    {
        var proc = new FakeProc().Answer(new(0, "", ""), "security", "add-trusted-cert");

        Assert.Equal("", Signing(proc).Trust("rig.pem"));
        Assert.Equal(["security", "add-trusted-cert", "-r", "trustRoot", "-p", "codeSign", "rig.pem"], proc.Requests[0].Argv);
    }

    [Fact]
    public void Trust_reports_a_refusal()
    {
        var proc = new FakeProc().Answer(new(1, "", "authorization was denied"), "security", "add-trusted-cert");

        Assert.Contains("authorization was denied", Signing(proc).Trust("rig.pem"), StringComparison.Ordinal);
    }

    [Fact]
    public void Sign_uses_the_fixed_identifier_and_no_hardened_runtime()
    {
        var proc = new FakeProc().Answer(new(0, "", ""), "codesign");

        Assert.Equal("", Signing(proc).Sign("rig"));
        var argv = proc.Requests[0].Argv;
        Assert.Equal(["--identifier", CodeSigning.Identifier], argv.SkipWhile(arg => arg != "--identifier").Take(2));
        Assert.DoesNotContain("runtime", argv);
        Assert.Contains("codesign exited 1: no identity found", Signing(new FakeProc().Answer(new(1, "", "no identity found"), "codesign")).Sign("rig"), StringComparison.Ordinal);
    }

    [Fact]
    public void Sign_that_times_out_says_the_keychain_is_waiting_for_approval()
    {
        var proc = new FakeProc().Answer(new(Ran.TimedOut, "", "codesign timed out after 60s"), "codesign");

        Assert.Equal(
            "codesign is waiting for keychain approval: click Always Allow, or rerun `rig runtime signing-setup` (no answer in 60s)",
            Signing(proc).Sign("rig"));
    }

    [Theory]
    [InlineData("designated => identifier \"dev.rtkelly.rig\" and certificate root = H\"39c2\"", true)]
    [InlineData("designated => identifier \"dev.rtkelly.rig\" and certificate leaf = H\"39c2\"", true)]
    [InlineData("designated => cdhash H\"7630dccb\"", false)]
    [InlineData("designated => identifier \"apphost\" and certificate leaf = H\"39c2\"", false)]
    public void Stable_only_when_the_requirement_names_the_identifier_and_a_certificate(string requirement, bool stable)
    {
        var proc = new FakeProc().Answer(new(0, "Executable=rig\n" + requirement + "\n", ""), "codesign", "--display");

        Assert.Equal(stable, Signing(proc).Stable("rig"));
    }

    [Fact]
    public void Calls_carry_timeouts_so_a_dialog_cannot_hold_an_install()
    {
        var proc = new FakeProc().Answer(new(0, "", ""), "codesign");

        _ = Signing(proc).Sign("rig");

        Assert.Equal(TimeSpan.FromSeconds(60), proc.Requests[0].Timeout);
    }
}
