using System.Net;
using System.Security.Cryptography;
using System.Text;
using Rig.Core.Workspace;

namespace Rig.Core.Tests.Workspace;

/// <summary><see cref="FactoryToken"/> and <see cref="FactorySession"/> over a generated key and a fake GitHub. The token is never printed.</summary>
public sealed class FactoryTokenTests : IDisposable
{
    private const string Account = "rtkelly13";
    private const string Token = "ghs_exampletoken";

    private readonly TempDir _dir = new();
    private readonly string _pem;
    private readonly RSA _rsa;

    public FactoryTokenTests()
    {
        _rsa = RSA.Create(2048);
        _pem = _rsa.ExportPkcs8PrivateKeyPem();
    }

    public void Dispose()
    {
        _rsa.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void The_cache_sits_beside_the_key_and_a_path_account_is_refused()
    {
        var key = _dir.File("private-key.pem");

        Assert.Equal(Path.Join(_dir.Path, "tokens", "6327930-rtkelly13.json"), FactoryToken.CachePath(key, Account, "6327930"));
        Assert.False(FactoryToken.AccountAllowed("../rtkelly13"));
        Assert.False(FactoryToken.AccountAllowed(""));
        Assert.False(FactoryToken.AppIdAllowed("../6327930"));
        Assert.False(FactoryToken.AppIdAllowed(""));
        var refused = Assert.Throws<FactoryTokenException>(() => FactoryToken.CachePath(key, "../rtkelly13", "6327930"));
        Assert.DoesNotContain("BEGIN ", refused.Message, StringComparison.Ordinal);
        var badApp = Assert.Throws<FactoryTokenException>(() => FactoryToken.CachePath(key, Account, "../6327930"));
        Assert.Contains("digits", badApp.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_inside_five_minutes_is_minted_again()
    {
        var now = new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

        Assert.True(FactoryToken.IsFresh(now.AddMinutes(5).AddSeconds(1), now));
        Assert.False(FactoryToken.IsFresh(now.AddMinutes(5), now));
        Assert.Equal("minted account=rtkelly13 expires_at=2026-12-21T16:11:07Z", FactoryToken.Line(FactoryTokenState.Minted, Account, now.AddHours(1).AddMinutes(11).AddSeconds(7)));
    }

    [Fact]
    public void The_app_jwt_is_signed_by_the_key_and_names_the_app()
    {
        var now = new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);
        var jwt = FactoryToken.Jwt("6327930", now, _pem);
        var parts = jwt.Split('.');
        var signing = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");

        Assert.Equal(3, parts.Length);
        Assert.True(_rsa.VerifyData(signing, Base64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var payload = Encoding.UTF8.GetString(Base64Url(parts[1]));
        Assert.Contains("\"iss\":\"6327930\"", payload, StringComparison.Ordinal);
        Assert.Contains("\"iat\":" + now.AddMinutes(-1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), payload, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", jwt, StringComparison.Ordinal);
    }

    [Fact]
    public void Installations_and_issued_tokens_parse_and_a_printed_credential_hides_the_token()
    {
        var id = FactoryToken.Installation("""[{"id": 42, "account": {"login": "Rtkelly13"}}, {"id": 7, "account": {"login": "other"}}]""", Account);
        var issued = FactoryToken.Issued("{\"token\": \"" + Token + "\", \"expires_at\": \"2026-12-21T16:11:07Z\"}");

        Assert.Equal(42, id);
        Assert.Equal(Token, issued!.Value.Token);
        var credential = new FactoryCredential(Token, 42, Account, issued.Value.ExpiresAt);
        Assert.DoesNotContain(Token, credential.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, new FactoryTokenResult(FactoryTokenState.Minted, credential).Line, StringComparison.Ordinal);
        Assert.Null(FactoryToken.TryRead("{not", Account, "6327930"));
        Assert.Null(FactoryToken.TryRead("{\"token\":\"" + Token + "\",\"account\":\"" + Account + "\",\"installation_id\":42,\"expires_at\":\"2099-01-01T00:00:00Z\"}", Account, "6327930"));
    }

    [Fact]
    public async Task A_bad_payload_and_a_bad_key_fail_without_printing_a_token()
    {
        Assert.IsType<FactoryTokenException>(new FactoryTokenException());
        var wrapped = new FactoryTokenException("wrapped", new InvalidOperationException("cause"));
        Assert.Equal("wrapped", wrapped.Message);
        Assert.IsType<InvalidOperationException>(wrapped.InnerException);
        Assert.Equal("The factory key path has no directory.", Assert.Throws<FactoryTokenException>(() => FactoryToken.CachePath("key.pem", Account, "6327930")).Message);
        Assert.Null(FactoryToken.TryRead("{}", Account, "6327930"));
        Assert.Null(FactoryToken.Installation("{}", Account));
        Assert.Null(FactoryToken.Installation("[]", Account));
        Assert.Null(FactoryToken.Installation("{", Account));
        Assert.Null(FactoryToken.Issued("{}"));
        Assert.Null(FactoryToken.Issued("{"));
        Assert.Null(FactoryTokenStore.Read(Path.Join(_dir.Path, "missing-cache.json")));

        using var http = new RecordingHttp();
        using var client = http.Client();
        var missing = await Assert.ThrowsAsync<FactoryTokenException>(() => FactorySession.EnsureAsync(new FactoryApp("6327930", Path.Join(_dir.Path, "absent.pem")), Account, client, TimeProvider.System, TestContext.Current.CancellationToken));

        Assert.Contains("missing", missing.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, missing.Message, StringComparison.Ordinal);
        Assert.Empty(http.Requested);
    }

    [Fact]
    public async Task A_fresh_cache_is_reused_and_a_stale_one_is_minted_without_the_token_in_the_line()
    {
        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var http = new RecordingHttp();
        using var client = http.Client();
        http.Routes["https://api.github.com/app/installations"] = """[{"id":42,"account":{"login":"rtkelly13"}}]""";
        http.Routes["https://api.github.com/app/installations/42/access_tokens"] = "{\"token\":\"" + Token + "\",\"expires_at\":\"2026-12-21T16:00:00Z\"}";
        var app = new FactoryApp("6327930", key);
        var clock = new FixedTime(new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero));

        var minted = await FactorySession.EnsureAsync(app, Account, client, clock, token);
        var again = await FactorySession.EnsureAsync(app, Account, client, clock, token);

        Assert.Equal(FactoryTokenState.Minted, minted.State);
        Assert.Equal(FactoryTokenState.Fresh, again.State);
        Assert.Equal(2, http.Requested.Count);
        Assert.DoesNotContain(Token, minted.Line, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, again.ToString(), StringComparison.Ordinal);
        Assert.Contains(Token, FactoryTokenStore.Read(FactoryToken.CachePath(key, Account, "6327930"))!, StringComparison.Ordinal);
        Assert.Contains("\"app_id\":\"6327930\"", FactoryTokenStore.Read(FactoryToken.CachePath(key, Account, "6327930"))!, StringComparison.Ordinal);
        Assert.Equal("Bearer", http.Authorizations[0].Split(' ')[0]);
        Assert.DoesNotContain(Token, http.Authorizations[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cache_inside_the_refresh_window_is_minted_again()
    {
        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var clock = new FixedTime(new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero));
        var path = FactoryToken.CachePath(key, Account, "6327930");
        FactoryTokenStore.Write(path, FactoryToken.CacheJson(new FactoryCredential(Token, 42, Account, new DateTimeOffset(2026, 12, 21, 15, 3, 0, TimeSpan.Zero)), "6327930"));
        using var http = new RecordingHttp();
        using var client = http.Client();
        http.Routes["https://api.github.com/app/installations"] = """[{"id":42,"account":{"login":"rtkelly13"}}]""";
        http.Routes["https://api.github.com/app/installations/42/access_tokens"] = "{\"token\":\"" + Token + "\",\"expires_at\":\"2026-12-21T16:00:00Z\"}";

        var minted = await FactorySession.EnsureAsync(new FactoryApp("6327930", key), Account, client, clock, token);

        Assert.Equal(FactoryTokenState.Minted, minted.State);
        Assert.Equal(
            ["https://api.github.com/app/installations", "https://api.github.com/app/installations/42/access_tokens"],
            http.Requested);
    }

    [Fact]
    public async Task A_refused_mint_reports_the_status_and_not_the_body()
    {
        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var http = new RecordingHttp { Status = HttpStatusCode.Forbidden, Body = Token };
        using var client = http.Client();
        var failure = await Assert.ThrowsAsync<FactoryTokenException>(() => FactorySession.EnsureAsync(new FactoryApp("6327930", key), Account, client, TimeProvider.System, token));

        Assert.Equal("GitHub answered HTTP 403.", failure.Message);
        Assert.DoesNotContain(Token, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cache_file_is_private_to_its_owner()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        var path = _dir.File(Path.Join("tokens", "rtkelly13.json"));
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        var decoy = path + ".tmp";
        File.WriteAllText(decoy, "ghs_decoy");
        File.SetUnixFileMode(decoy, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        FactoryTokenStore.Write(path, FactoryToken.CacheJson(new FactoryCredential(Token, 42, Account, DateTimeOffset.UnixEpoch), "6327930"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal("ghs_decoy", File.ReadAllText(decoy));
        Assert.True(FactoryTokenStore.Private(path));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        Assert.False(FactoryTokenStore.Private(path));
    }

    [Fact]
    public void Gh_receives_the_token_in_its_environment_and_not_its_arguments()
    {
        var request = FactoryToken.Gh(["pr", "view", "523", "--repo", "rtkelly13/rig"], Token);

        Assert.Equal(["gh", "pr", "view", "523", "--repo", "rtkelly13/rig"], request.Argv);
        Assert.Equal(Token, request.Environment["GH_TOKEN"]);
        Assert.Equal(FactoryGh.GithubHost, request.Environment["GH_HOST"]);
        Assert.Contains("GITHUB_TOKEN", request.Unset);
        Assert.Contains("GH_ENTERPRISE_TOKEN", request.Unset);
        Assert.Contains("GITHUB_ENTERPRISE_TOKEN", request.Unset);
        Assert.DoesNotContain(Token, string.Join(' ', request.Argv), StringComparison.Ordinal);
        Assert.True(request.Attached);
    }

    [Fact]
    public void Gh_auth_and_another_host_are_refused_without_running()
    {
        Assert.Equal("gh auth is not run with the installation token.", FactoryGh.Reject(["auth", "token"], null));
        Assert.Equal("gh auth is not run with the installation token.", FactoryGh.Reject(["--", "auth", "token"], null));
        Assert.Equal("The installation token is only sent to github.com.", FactoryGh.Reject(["--hostname", "ghe.example.com", "pr", "view"], null));
        Assert.Equal("The installation token is only sent to github.com.", FactoryGh.Reject(["pr", "view", "--repo=ghe.example.com/owner/repo"], null));
        Assert.Equal("The installation token is only sent to github.com.", FactoryGh.Reject(["pr", "view"], "ghe.example.com/owner/repo"));
        Assert.Null(FactoryGh.Reject(["pr", "view", "--repo", "rtkelly13/rig", "--", "--json", "number"], "rtkelly13/rig"));
        Assert.Equal("ghe.example.com", FactoryGh.RemoteHost("origin\tgit@ghe.example.com:owner/repo.git (fetch)"));
        Assert.Equal("github.com", FactoryGh.RemoteHost("origin\thttps://github.com/owner/repo.git (push)"));
        Assert.Equal("ghe.example.com", FactoryGh.ForeignRemote("origin\thttps://github.com/owner/repo.git (fetch)\nupstream\tgit@ghe.example.com:owner/repo.git (push)\n"));
        Assert.Null(FactoryGh.ForeignRemote("origin\tgit@github.com:owner/repo.git (fetch)\n"));
        Assert.Null(FactoryToken.NextPage("<https://evil.example/next>; rel=\"next\""));
        Assert.Equal("https://api.github.com/app/installations?page=2", FactoryToken.NextPage("<https://api.github.com/app/installations?page=2>; rel=\"next\""));
    }

    [Fact]
    public async Task A_cache_without_an_app_id_is_minted_again()
    {
        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var path = FactoryToken.CachePath(key, Account, "6327930");
        FactoryTokenStore.Write(path, "{\"token\":\"" + Token + "\",\"account\":\"" + Account + "\",\"installation_id\":42,\"expires_at\":\"2099-01-01T00:00:00Z\"}");
        using var http = new RecordingHttp();
        using var client = http.Client();
        http.Routes["https://api.github.com/app/installations"] = """[{"id":42,"account":{"login":"rtkelly13"}}]""";
        http.Routes["https://api.github.com/app/installations/42/access_tokens"] = "{\"token\":\"" + Token + "\",\"expires_at\":\"2099-01-01T00:00:00Z\"}";

        var minted = await FactorySession.EnsureAsync(new FactoryApp("6327930", key), Account, client, TimeProvider.System, token);

        Assert.Equal(FactoryTokenState.Minted, minted.State);
        Assert.Equal(2, http.Requested.Count);
        Assert.Contains("\"app_id\":\"6327930\"", FactoryTokenStore.Read(path)!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_on_the_second_page_is_found_and_a_foreign_link_is_not_followed()
    {
        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var http = new RecordingHttp();
        using var client = http.Client();
        http.Routes["https://api.github.com/app/installations"] = """[{"id":7,"account":{"login":"other"}}]""";
        http.Links["https://api.github.com/app/installations"] = "<https://api.github.com/app/installations?page=2>; rel=\"next\"";
        http.Routes["https://api.github.com/app/installations?page=2"] = """[{"id":42,"account":{"login":"rtkelly13"}}]""";
        http.Routes["https://api.github.com/app/installations/42/access_tokens"] = "{\"token\":\"" + Token + "\",\"expires_at\":\"2099-01-01T00:00:00Z\"}";

        var minted = await FactorySession.EnsureAsync(new FactoryApp("6327930", key), Account, client, TimeProvider.System, token);

        Assert.Equal(FactoryTokenState.Minted, minted.State);
        Assert.Equal(
            ["https://api.github.com/app/installations", "https://api.github.com/app/installations?page=2", "https://api.github.com/app/installations/42/access_tokens"],
            http.Requested);
    }

    [Fact]
    public async Task A_loose_key_is_refused_before_github_is_called()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        var key = _dir.File("private-key.pem");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(key, _pem, token);
        File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        using var http = new RecordingHttp();
        using var client = http.Client();

        var failure = await Assert.ThrowsAsync<FactoryTokenException>(() => FactorySession.EnsureAsync(new FactoryApp("6327930", key), Account, client, TimeProvider.System, token));

        Assert.Contains("loose", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", failure.Message, StringComparison.Ordinal);
        Assert.Empty(http.Requested);
    }

    private static byte[] Base64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
        return Convert.FromBase64String(padded);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingHttp : HttpMessageHandler
    {
        public Dictionary<string, string> Routes { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);

        public List<string> Requested { get; } = [];

        public List<string> Authorizations { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string Body { get; init; } = string.Empty;

        public HttpClient Client() => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            Requested.Add(request.RequestUri!.OriginalString);
            Authorizations.Add(request.Headers.Authorization?.ToString() ?? string.Empty);
            var json = Status == HttpStatusCode.OK && Routes.TryGetValue(request.RequestUri.OriginalString, out var routed) ? routed : Body;
            var message = new HttpResponseMessage(Status) { Content = new StringContent(json) };
            if (Links.TryGetValue(request.RequestUri.OriginalString, out var link))
            {
                message.Headers.TryAddWithoutValidation("Link", link);
            }

            return Task.FromResult(message);
        }
    }
}
