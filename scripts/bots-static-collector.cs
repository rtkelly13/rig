#:property PublishAot=false
// Deterministic local Stage 1 silent collector for `rig bots review`.
// Reads ReviewTarget JSON from stdin, scans diff lines for estate invariants (unpinned GitHub Actions,
// banned shell scripts, or hardcoded AWS keys), and writes normalized ReviewClaim[] JSON to stdout.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

var claims = new List<object>();
var input = Console.In.ReadToEnd();
if (!string.IsNullOrWhiteSpace(input))
{
    using var doc = JsonDocument.Parse(input);
    var diff = doc.RootElement.TryGetProperty("diff_content", out var diffProp) && diffProp.ValueKind == JsonValueKind.String
        ? diffProp.GetString() ?? string.Empty
        : string.Empty;

    var currentFile = "unknown";
    var lineNumber = 0;
    var claimIndex = 0;

    var unpinnedAction = new Regex(@"^\+\s*(?:-\s*)?uses:\s*([A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+)@(?!([0-9a-fA-F]{40})\b)([^\s#]+)", RegexOptions.Compiled);
    var awsKey = new Regex(@"^\+.*\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled);

    foreach (var rawLine in diff.Split('\n'))
    {
        var line = rawLine.TrimEnd('\r');
        if (line.StartsWith("+++ b/", StringComparison.Ordinal))
        {
            currentFile = line[6..];
            lineNumber = 0;
            if (currentFile.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) || currentFile.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                claimIndex++;
                claims.Add(new
                {
                    id = $"STATIC-{claimIndex:D3}",
                    collector = "local-static",
                    kind = "Deterministic",
                    model_family = "deterministic",
                    file = currentFile,
                    start_line = 1,
                    end_line = 1,
                    category = "governance",
                    severity = "P1",
                    claim = $"Banned shell script extension added: {currentFile} (use .cs/.mjs/.ts per script language policy).",
                    evidence = new[] { $"diff header +++ b/{currentFile}" },
                });
            }

            continue;
        }

        if (line.StartsWith("@@", StringComparison.Ordinal))
        {
            var match = Regex.Match(line, @"\+(\d+)");
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                lineNumber = parsed - 1;
            }

            continue;
        }

        if (line.Length == 0 || line[0] != '-')
        {
            lineNumber++;
        }

        if (unpinnedAction.Match(line) is { Success: true } actionMatch)
        {
            claimIndex++;
            claims.Add(new
            {
                id = $"STATIC-{claimIndex:D3}",
                collector = "local-static",
                kind = "Deterministic",
                model_family = "deterministic",
                file = currentFile,
                start_line = lineNumber,
                end_line = lineNumber,
                category = "security",
                severity = "P0",
                claim = $"Unpinned GitHub Action '{actionMatch.Groups[1].Value}@{actionMatch.Groups[3].Value}' (must use a 40-char commit SHA).",
                evidence = new[] { $"{currentFile}:{lineNumber}: {line.Trim()}" },
            });
        }

        if (awsKey.IsMatch(line))
        {
            claimIndex++;
            claims.Add(new
            {
                id = $"STATIC-{claimIndex:D3}",
                collector = "local-static",
                kind = "Deterministic",
                model_family = "deterministic",
                file = currentFile,
                start_line = lineNumber,
                end_line = lineNumber,
                category = "security",
                severity = "P0",
                claim = "Potential hardcoded AWS Access Key ID detected in diff.",
                evidence = new[] { $"{currentFile}:{lineNumber}" },
            });
        }
    }
}

Console.WriteLine(JsonSerializer.Serialize(claims));
