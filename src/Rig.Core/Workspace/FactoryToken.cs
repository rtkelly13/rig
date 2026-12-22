using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rig.Core.Processes;

namespace Rig.Core.Workspace;

/// <summary>Whether <see cref="FactorySession.EnsureAsync"/> reused a cached token or minted one.</summary>
public enum FactoryTokenState
{
    /// <summary>The cache had a token with more than <see cref="FactoryToken.RefreshWithin"/> left.</summary>
    Fresh,

    /// <summary>A new installation token was minted and written.</summary>
    Minted,
}

/// <summary>
/// One cached installation token. <see cref="ToString"/> names the account and the expiry, never the token.
/// </summary>
/// <param name="Token">The installation token. Callers pass it to <c>gh</c> and do not print it.</param>
/// <param name="InstallationId">The installation it was minted for.</param>
/// <param name="Account">The account login that installation belongs to.</param>
/// <param name="ExpiresAt">When GitHub says the token stops working.</param>
public sealed record FactoryCredential(string Token, long InstallationId, string Account, DateTimeOffset ExpiresAt)
{
    /// <summary>The account and expiry. The token is left out so a log of this value stays safe.</summary>
    public override string ToString() => FactoryToken.Line(FactoryTokenState.Fresh, Account, ExpiresAt);
}

/// <summary>What <see cref="FactorySession.EnsureAsync"/> did. <see cref="ToString"/> is <see cref="Line"/>.</summary>
/// <param name="State">Whether the cache was reused.</param>
/// <param name="Credential">The token to use. Printing the result prints <see cref="Line"/>, not this.</param>
public sealed record FactoryTokenResult(FactoryTokenState State, FactoryCredential Credential)
{
    /// <summary>One line for a person or a script: <c>fresh</c> or <c>minted</c>, the account and the expiry.</summary>
    public string Line => FactoryToken.Line(State, Credential.Account, Credential.ExpiresAt);

    /// <inheritdoc />
    public override string ToString() => Line;
}

/// <summary>Minting or reading a factory token failed. The message never contains the token or the key.</summary>
public sealed class FactoryTokenException : Exception
{
    /// <summary>A failure with no message.</summary>
    public FactoryTokenException()
    {
    }

    /// <summary>A failure described by <paramref name="message"/>.</summary>
    public FactoryTokenException(string message)
        : base(message)
    {
    }

    /// <summary>A failure described by <paramref name="message"/>, caused by <paramref name="innerException"/>.</summary>
    public FactoryTokenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The factory installation token: where it is cached, when it is still fresh, and the JWT that mints the next one.
/// A token is a mode <c>600</c> file beside the private key. Nothing here prints the token.
/// </summary>
public static class FactoryToken
{
    /// <summary>Mint again once the cached token is this close to expiry, so a command is not cut off mid-run.</summary>
    public static readonly TimeSpan RefreshWithin = TimeSpan.FromMinutes(5);

    /// <summary>How long the app JWT stays valid. GitHub allows at most ten minutes; the issued-at is backdated by a minute.</summary>
    public const int JwtLifetimeSeconds = 540;

    private const int JwtSkewSeconds = 60;

    /// <summary>Whether <paramref name="account"/> can be a single cache-file name: letters, digits and hyphens, with a letter or digit in it.</summary>
    public static bool AccountAllowed(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Length is > 0 and <= 39
            && account.Any(char.IsAsciiLetterOrDigit)
            && account.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    /// <summary>Whether <paramref name="appId"/> can be a cache-file name: digits only, so it cannot leave the tokens directory.</summary>
    public static bool AppIdAllowed(string appId)
    {
        ArgumentNullException.ThrowIfNull(appId);
        return appId.Length is > 0 and <= 20 && appId.All(char.IsAsciiDigit);
    }

    /// <summary><c>tokens/&lt;app-id&gt;-&lt;account&gt;.json</c> in the private key's directory. A different app does not reuse this file.</summary>
    public static string CachePath(string keyPath, string account, string appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPath);
        if (!AccountAllowed(account))
        {
            throw new FactoryTokenException("A factory account is letters, digits and hyphens.");
        }

        if (!AppIdAllowed(appId))
        {
            throw new FactoryTokenException("A factory app id is digits.");
        }

        var directory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(keyPath));
        if (string.IsNullOrEmpty(directory))
        {
            throw new FactoryTokenException("The factory key path has no directory.");
        }

        return Path.Join(directory, "tokens", appId + "-" + account + ".json");
    }

    /// <summary>Whether <paramref name="expiresAt"/> is far enough past <paramref name="now"/> to reuse.</summary>
    public static bool IsFresh(DateTimeOffset expiresAt, DateTimeOffset now) => expiresAt - now > RefreshWithin;

    /// <summary><c>fresh</c> or <c>minted</c>, then the account and an UTC expiry. The token is not included.</summary>
    public static string Line(FactoryTokenState state, string account, DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(account);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(state == FactoryTokenState.Fresh ? "fresh" : "minted")} account={account} expires_at={expiresAt.ToUniversalTime():yyyy-MM-dd'T'HH:mm:ss'Z'}");
    }

    /// <summary>An RS256 app JWT. <paramref name="pem"/> is the PKCS#8 private key; a key that is not one throws <see cref="CryptographicException"/>.</summary>
    public static string Jwt(string appId, DateTimeOffset now, ReadOnlySpan<char> pem)
    {
        ArgumentNullException.ThrowIfNull(appId);
        var header = Base64Url("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"u8);
        var issued = now.ToUnixTimeSeconds();
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iat"] = issued - JwtSkewSeconds,
            ["exp"] = issued + JwtLifetimeSeconds,
            ["iss"] = appId,
        }));
        var signing = Encoding.ASCII.GetBytes($"{header}.{payload}");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        var signature = rsa.SignData(signing, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    /// <summary>
    /// The cached credential for <paramref name="account"/> and <paramref name="appId"/>, or null when the JSON is not one.
    /// A file written before the app id was stored is a miss, so a different app cannot reuse it.
    /// </summary>
    public static FactoryCredential? TryRead(string json, string account, string appId)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(appId);
        try
        {
            if (JsonNode.Parse(json) is not JsonObject obj
                || Text(obj, "token") is not { Length: > 0 } token
                || Text(obj, "account") is not { } stored
                || !stored.Equals(account, StringComparison.Ordinal)
                || Text(obj, "app_id") is not { } storedApp
                || !storedApp.Equals(appId, StringComparison.Ordinal)
                || obj["installation_id"] is not JsonValue id
                || !id.TryGetValue<long>(out var installation)
                || Text(obj, "expires_at") is not { } expires
                || !DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            {
                return null;
            }

            return new FactoryCredential(token, installation, account, at);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The <c>rel="next"</c> URL in a GitHub <c>Link</c> header, when it stays on <c>api.github.com</c>.</summary>
    public static string? NextPage(string? link)
    {
        if (string.IsNullOrEmpty(link))
        {
            return null;
        }

        foreach (var part in link.Split(','))
        {
            var pieces = part.Split(';', 2);
            if (pieces.Length < 2 || !pieces[1].Contains("rel=\"next\"", StringComparison.Ordinal))
            {
                continue;
            }

            var url = pieces[0].Trim().TrimStart('<').TrimEnd('>').Trim();
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return uri.AbsoluteUri;
            }
        }

        return null;
    }

    /// <summary>The installation id whose account login is <paramref name="account"/>, from <c>GET /app/installations</c>.</summary>
    public static long? Installation(string json, string account)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(account);
        try
        {
            var node = JsonNode.Parse(json);
            var list = node as JsonArray ?? (node as JsonObject)?["installations"] as JsonArray;
            if (list is null)
            {
                return null;
            }

            foreach (var item in list)
            {
                if (item is JsonObject obj
                    && obj["account"] is JsonObject login
                    && Text(login, "login") is { } name
                    && name.Equals(account, StringComparison.OrdinalIgnoreCase)
                    && obj["id"] is JsonValue id
                    && id.TryGetValue<long>(out var value))
                {
                    return value;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The token and expiry from <c>POST /app/installations/{id}/access_tokens</c>, or null.</summary>
    public static (string Token, DateTimeOffset ExpiresAt)? Issued(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (JsonNode.Parse(json) is not JsonObject obj
                || Text(obj, "token") is not { Length: > 0 } token
                || Text(obj, "expires_at") is not { } expires
                || !DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            {
                return null;
            }

            return (token, at);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The cache file body for <paramref name="credential"/> minted by <paramref name="appId"/>.</summary>
    public static string CacheJson(FactoryCredential credential, string appId)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(appId);
        return new JsonObject
        {
            ["token"] = credential.Token,
            ["installation_id"] = credential.InstallationId,
            ["account"] = credential.Account,
            ["app_id"] = appId,
            ["expires_at"] = credential.ExpiresAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        }.ToJsonString();
    }

    /// <summary>
    /// <c>gh</c> with <paramref name="arguments"/>, <c>GH_TOKEN</c> set for that process only. The token is not an argument.
    /// The child talks to github.com: an inherited enterprise token or host is removed.
    /// </summary>
    public static ProcRequest Gh(IReadOnlyList<string> arguments, string token)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(token);
        return new ProcRequest(["gh", .. arguments])
        {
            Attached = true,
            Environment = new Dictionary<string, string>
            {
                ["GH_TOKEN"] = token,
                ["GH_HOST"] = FactoryGh.GithubHost,
            },
            Unset = ["GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN"],
        };
    }

    private static string? Text(JsonObject obj, string key) =>
        obj[key] is JsonValue value
        && value.GetValueKind() == JsonValueKind.String
        && value.GetValue<string>() is { Length: > 0 } text
            ? text
            : null;

    private static string Base64Url(ReadOnlySpan<byte> raw) =>
        Convert.ToBase64String(raw).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

/// <summary>The mode-<c>600</c> cache file beside the private key.</summary>
public static class FactoryTokenStore
{
    /// <summary>The file's text, or null when it is missing or unreadable.</summary>
    public static string? Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="path"/> exists and, where the platform has a mode, is private to its owner.</summary>
    public static bool Private(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            return false;
        }

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return true;
        }

        return ((int)File.GetUnixFileMode(path) & 0x3f) == 0;
    }

    /// <summary>
    /// Writes <paramref name="json"/> so only the owner can read it, replacing any file already there.
    /// The directory is private before the write, and the temporary file is created owner-only under a unique name.
    /// </summary>
    public static void Write(string path, string json)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(json);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            throw new FactoryTokenException("The token cache has no directory.");
        }

        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var temporary = Path.Join(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(json);
            }

            File.Move(temporary, path, overwrite: true);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }
}

/// <summary>Mints a GitHub App installation token, or reuses the cached one while it is fresh.</summary>
public static class FactorySession
{
    private const string Installations = "https://api.github.com/app/installations";

    /// <summary>
    /// The installation token for <paramref name="account"/>. A cached token more than five minutes from expiry is reused
    /// and the key is not opened. Otherwise the key signs an app JWT, GitHub issues a token, and the cache is replaced.
    /// </summary>
    public static async Task<FactoryTokenResult> EnsureAsync(
        FactoryApp app,
        string account,
        HttpClient http,
        TimeProvider time,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(time);
        var cachePath = FactoryToken.CachePath(app.KeyPath, account, app.AppId);
        var now = time.GetUtcNow();
        if (FactoryTokenStore.Private(cachePath) && FactoryToken.TryRead(FactoryTokenStore.Read(cachePath) ?? string.Empty, account, app.AppId) is { } cached && FactoryToken.IsFresh(cached.ExpiresAt, now))
        {
            return new FactoryTokenResult(FactoryTokenState.Fresh, cached);
        }

        var inspection = FactoryKey.Inspect(app, File.Exists, UnixMode);
        if (inspection.State != FactoryKeyState.Present)
        {
            throw new FactoryTokenException(FactoryKey.Line(inspection));
        }

        var pem = ReadKey(app.KeyPath);
        string jwt;
        try
        {
            jwt = FactoryToken.Jwt(app.AppId, now, pem);
        }
        catch (CryptographicException e)
        {
            throw new FactoryTokenException("The factory key could not be read.", e);
        }

        var installation = await FindInstallationAsync(http, jwt, account, cancellationToken).ConfigureAwait(false)
            ?? throw new FactoryTokenException(string.Create(CultureInfo.InvariantCulture, $"No GitHub App installation for {account}."));
        var issuedPage = await SendAsync(http, jwt, HttpMethod.Post, $"{Installations}/{installation.ToString(CultureInfo.InvariantCulture)}/access_tokens", "{}", cancellationToken).ConfigureAwait(false);
        var issued = FactoryToken.Issued(issuedPage.Body) ?? throw new FactoryTokenException("GitHub returned no installation token.");
        var credential = new FactoryCredential(issued.Token, installation, account, issued.ExpiresAt);
        FactoryTokenStore.Write(cachePath, FactoryToken.CacheJson(credential, app.AppId));
        return new FactoryTokenResult(FactoryTokenState.Minted, credential);
    }

    // One page is not the whole installation list. Follow GitHub's next link until the account appears, and never leave api.github.com.
    private static async Task<long?> FindInstallationAsync(HttpClient http, string jwt, string account, CancellationToken cancellationToken)
    {
        var url = Installations;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(url))
        {
            var page = await SendAsync(http, jwt, HttpMethod.Get, url, null, cancellationToken).ConfigureAwait(false);
            if (FactoryToken.Installation(page.Body, account) is { } found)
            {
                return found;
            }

            if (page.Next is not { } next)
            {
                return null;
            }

            url = next;
        }

        return null;
    }

    // Unix permission bits, or null where the platform has no mode. Doctor uses the same rule.
    private static int? UnixMode(string path) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? (int)File.GetUnixFileMode(path) : null;

    private static string ReadKey(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FactoryTokenException($"The factory key is missing at {path}.", e);
        }
    }

    private static async Task<Page> SendAsync(HttpClient http, string jwt, HttpMethod method, string url, string? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("rig-factory");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new FactoryTokenException(string.Create(CultureInfo.InvariantCulture, $"GitHub answered HTTP {(int)response.StatusCode}."));
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var link = response.Headers.TryGetValues("Link", out var values) ? string.Join(", ", values) : null;
            return new Page(text, FactoryToken.NextPage(link));
        }
        catch (FactoryTokenException)
        {
            throw;
        }
        catch (HttpRequestException e)
        {
            throw new FactoryTokenException("GitHub could not be reached.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FactoryTokenException("GitHub timed out.", e);
        }
    }

    private sealed record Page(string Body, string? Next);
}
