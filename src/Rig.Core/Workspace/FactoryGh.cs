namespace Rig.Core.Workspace;

/// <summary>
/// What <c>rig factory gh</c> may hand to <c>gh</c>. The installation token is for github.com only,
/// and <c>gh auth</c> is refused because it can print that token or change the human login.
/// </summary>
public static class FactoryGh
{
    /// <summary>The only host an installation token is sent to.</summary>
    public const string GithubHost = "github.com";

    private const string OffGithub = "The installation token is only sent to github.com.";

    private const string AuthRefused = "gh auth is not run with the installation token.";

    /// <summary>
    /// Why <paramref name="args"/> must not run, or null when they may. <paramref name="gitHubRepo"/> is the
    /// <c>GH_REPO</c> variable. The check does not mint a token.
    /// </summary>
    public static string? Reject(IReadOnlyList<string> args, string? gitHubRepo)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!string.IsNullOrEmpty(gitHubRepo) && !RepoOnGithub(gitHubRepo))
        {
            return OffGithub;
        }

        string? command = null;
        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (token == "--")
            {
                command ??= Positional(args, i + 1);
                break;
            }

            if (Named(token, "--hostname", out var host) || Named(token, "--host", out host))
            {
                if (!IsGithub(host ?? Take(args, ref i)))
                {
                    return OffGithub;
                }

                continue;
            }

            if (Named(token, "--repo", out var repo) || Named(token, "-R", out repo))
            {
                if (!RepoOnGithub(repo ?? Take(args, ref i)))
                {
                    return OffGithub;
                }

                continue;
            }

            if (token.StartsWith('-', StringComparison.Ordinal))
            {
                continue;
            }

            command ??= token;
        }

        return command is not null && command.Equals("auth", StringComparison.OrdinalIgnoreCase) ? AuthRefused : null;
    }

    /// <summary>Whether <paramref name="host"/> is <see cref="GithubHost"/>.</summary>
    public static bool IsGithub(string? host) =>
        host is not null && host.Equals(GithubHost, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>OWNER/REPO</c>, or <c>github.com/OWNER/REPO</c>. Any other host is refused.</summary>
    public static bool RepoOnGithub(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo) || repo.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = repo.Split('/');
        if (parts.Any(part => part.Length == 0))
        {
            return false;
        }

        return parts.Length == 2 || (parts.Length == 3 && IsGithub(parts[0]));
    }

    /// <summary>The host of one <c>git remote -v</c> line, or null when the line is not a remote.</summary>
    public static string? RemoteHost(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? HostOf(parts[1]) : null;
    }

    /// <summary>The first remote host in <paramref name="output"/> that is not github.com, or null when every remote is.</summary>
    public static string? ForeignRemote(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var line in output.Split('\n'))
        {
            var host = RemoteHost(line.TrimEnd('\r'));
            if (host is not null && !IsGithub(host))
            {
                return host;
            }
        }

        return null;
    }

    // git@host:path and https://host/path. A lookalike such as notgithub.com stays itself.
    private static string? HostOf(string url)
    {
        if (url.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : null;
        }

        var at = url.IndexOf('@', StringComparison.Ordinal);
        var colon = url.IndexOf(':', StringComparison.Ordinal);
        return at >= 0 && colon > at + 1 && !url[..colon].Contains('/', StringComparison.Ordinal) ? url[(at + 1)..colon] : null;
    }

    private static string? Positional(IReadOnlyList<string> args, int start)
    {
        for (var i = start; i < args.Count; i++)
        {
            if (!args[i].StartsWith('-', StringComparison.Ordinal))
            {
                return args[i];
            }
        }

        return null;
    }

    private static bool Named(string token, string name, out string? inline)
    {
        if (token.Equals(name, StringComparison.Ordinal))
        {
            inline = null;
            return true;
        }

        var prefix = name + "=";
        if (token.StartsWith(prefix, StringComparison.Ordinal))
        {
            inline = token[prefix.Length..];
            return true;
        }

        inline = null;
        return false;
    }

    private static string Take(IReadOnlyList<string> args, ref int index) =>
        ++index < args.Count ? args[index] : string.Empty;
}
