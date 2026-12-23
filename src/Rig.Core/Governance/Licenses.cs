using System.Text.RegularExpressions;

namespace Rig.Core.Governance;

/// <summary>What auditing a repo's LICENSE found.</summary>
/// <param name="RepoName">The clone's folder name.</param>
/// <param name="Exists">Whether a licence file sits in the repo root.</param>
/// <param name="LicenseFile">Its file name, when one does.</param>
/// <param name="DetectedType">The licence its text reads as, or null when none is recognised.</param>
/// <param name="ExpectedType">The licence the policy (or <c>--type</c>) asks for.</param>
/// <param name="HolderValid">Whether the expected copyright holder is named.</param>
/// <param name="YearsValid">Whether the current year, or <c>present</c>, appears.</param>
/// <param name="IsAligned">True when the type matches and, unless it is the Unlicense, the holder and year do too.</param>
/// <param name="Details">A line per problem.</param>
public sealed record LicenseAudit(
    string RepoName,
    bool Exists,
    string? LicenseFile,
    string? DetectedType,
    string ExpectedType,
    bool HolderValid,
    bool YearsValid,
    bool IsAligned,
    IReadOnlyList<string> Details)
{
    /// <summary>The copyright notice lines found in the licence, excluding Apache-2.0 appendix placeholders.</summary>
    public IReadOnlyList<string> CopyrightLines { get; init; } = [];

    /// <summary>Whether the repo was audited under fork rules (upstream notice + owner line).</summary>
    public bool IsFork { get; init; }

    /// <summary>Whether at least one copyright notice for someone other than the policy holder is present.</summary>
    public bool HasUpstreamNotice { get; init; }
}

/// <summary>How many source files a scan looked at, and which lack an SPDX header.</summary>
/// <param name="TotalFiles">The source files scanned.</param>
/// <param name="MissingSpdx">Those without the identifier in their first 15 lines, relative to the repo, with <c>/</c> separators.</param>
public sealed record SpdxScan(int TotalFiles, IReadOnlyList<string> MissingSpdx);

/// <summary>Whether writing a governed file changed it (or, on a dry run, would), and what was done.</summary>
/// <param name="Changed">True when the file was, or would be, written.</param>
/// <param name="Message">The line reported for it.</param>
public sealed record FileChange(bool Changed, string Message);

/// <summary>
/// Audits and writes the canonical open source LICENSE (MIT, Apache-2.0, BSD-3-Clause or the Unlicense) and scans source
/// files for SPDX headers.
/// </summary>
public static partial class Licenses
{
    /// <summary>The licence names the filenames are tried in, in the repo root.</summary>
    public static readonly IReadOnlyList<string> Candidates = ["LICENSE", "LICENSE.md", "LICENSE.txt", "license", "license.md"];

    /// <summary>The source file extensions an SPDX scan looks at.</summary>
    public static readonly IReadOnlyList<string> SourceExtensions = [".py", ".ts", ".tsx", ".js", ".mjs", ".cs", ".fs", ".fsi"];

    /// <summary>The folders an SPDX scan skips, at any depth.</summary>
    public static readonly IReadOnlySet<string> IgnoredDirs =
        new HashSet<string>(StringComparer.Ordinal) { ".git", ".venv", "venv", "node_modules", "temp", "dist", "build", "out", "bin", "obj", ".next" };

    private const string Mit = """
        MIT License

        Copyright (c) {year} {holder}

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.

        """;

    private const string Apache = """
        Apache License
        Version 2.0, January 2004
        http://www.apache.org/licenses/

        Copyright {year} {holder}

        Licensed under the Apache License, Version 2.0 (the "License");
        you may not use this file except in compliance with the License.
        You may obtain a copy of the License at

            http://www.apache.org/licenses/LICENSE-2.0

        Unless required by applicable law or agreed to in writing, software
        distributed under the License is distributed on an "AS IS" BASIS,
        WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
        See the License for the specific language governing permissions and
        limitations under the License.

        """;

    private const string Bsd3 = """
        BSD 3-Clause License

        Copyright (c) {year}, {holder}
        All rights reserved.

        Redistribution and use in source and binary forms, with or without
        modification, are permitted provided that the following conditions are met:

        1. Redistributions of source code must retain the above copyright notice, this
           list of conditions and the following disclaimer.

        2. Redistributions in binary form must reproduce the above copyright notice,
           this list of conditions and the following disclaimer in the documentation
           and/or other materials provided with the distribution.

        3. Neither the name of the copyright holder nor the names of its
           contributors may be used to endorse or promote products derived from
           this software without specific prior written permission.

        THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
        AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
        IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
        DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
        FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
        DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
        SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
        CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
        OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
        OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

        """;

    private const string Unlicense = """
        This is free and unencumbered software released into the public domain.

        Anyone is free to copy, modify, publish, use, compile, sell, or
        distribute this software, either in source code form or as a compiled
        binary, for any purpose, commercial or non-commercial, and by any
        means.

        In jurisdictions that recognize copyright laws, the author or authors
        of this software dedicate any and all copyright interest in the
        software to the public domain. We make this dedication for the benefit
        of the public at large and to the detriment of our heirs and
        successors. We intend this dedication to be an overt act of
        relinquishment in perpetuity of all present and future rights to this
        software under copyright law.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
        EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
        MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
        IN NO EVENT SHALL THE AUTHORS BE LIABLE FOR ANY CLAIM, DAMAGES OR
        OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
        ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
        OTHER DEALINGS IN THE SOFTWARE.

        For more information, please refer to <http://unlicense.org/>

        """;

    private const string Apache2VerbatimTerms = """
        Apache License
        Version 2.0, January 2004
        http://www.apache.org/licenses/

        TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

        1. Definitions.

           "License" shall mean the terms and conditions for use, reproduction,
           and distribution as defined by Sections 1 through 9 of this document.

           "Licensor" shall mean the copyright owner or entity authorized by
           the copyright owner that is granting the License.

           "Legal Entity" shall mean the union of the acting entity and all
           other entities that control, are controlled by, or are under common
           control with that entity. For the purposes of this definition,
           "control" means (i) the power, direct or indirect, to cause the
           direction or management of such entity, whether by contract or
           otherwise, or (ii) ownership of fifty percent (50%) or more of the
           outstanding shares, or (iii) beneficial ownership of such entity.

           "You" (or "Your") shall mean an individual or Legal Entity
           exercising permissions granted by this License.

           "Source" form shall mean the preferred form for making modifications,
           including but not limited to software source code, documentation
           source, and configuration files.

           "Object" form shall mean any form resulting from mechanical
           transformation or translation of a Source form, including but
           not limited to compiled object code, generated documentation,
           and conversions to other media types.

           "Work" shall mean the work of authorship, whether in Source or
           Object form, made available under the License, as indicated by a
           copyright notice that is included in or attached to the work
           (an example is provided in the Appendix below).

           "Derivative Works" shall mean any work, whether in Source or Object
           form, that is based on (or derived from) the Work and for which the
           editorial revisions, annotations, elaborations, or other modifications
           represent, as a whole, an original work of authorship. For the purposes
           of this License, Derivative Works shall not include works that remain
           separable from, or merely link (or bind by name) to the interfaces of,
           the Work and Derivative Works thereof.

           "Contribution" shall mean any work of authorship, including
           the original version of the Work and any modifications or additions
           to that Work or Derivative Works thereof, that is intentionally
           submitted to Licensor for inclusion in the Work by the copyright owner
           or by an individual or Legal Entity authorized to submit on behalf of
           the copyright owner. For the purposes of this definition, "submitted"
           means any form of electronic, verbal, or written communication sent
           to the Licensor or its representatives, including but not limited to
           communication on electronic mailing lists, source code control systems,
           and issue tracking systems that are managed by, or on behalf of, the
           Licensor for the purpose of discussing and improving the Work, but
           excluding communication that is conspicuously marked or otherwise
           designated in writing by the copyright owner as "Not a Contribution."

           "Contributor" shall mean Licensor and any individual or Legal Entity
           on behalf of whom a Contribution has been received by Licensor and
           subsequently incorporated within the Work.

        2. Grant of Copyright License. Subject to the terms and conditions of
           this License, each Contributor hereby grants to You a perpetual,
           worldwide, non-exclusive, no-charge, royalty-free, irrevocable
           copyright license to reproduce, prepare Derivative Works of,
           publicly display, publicly perform, sublicense, and distribute the
           Work and such Derivative Works in Source or Object form.

        3. Grant of Patent License. Subject to the terms and conditions of
           this License, each Contributor hereby grants to You a perpetual,
           worldwide, non-exclusive, no-charge, royalty-free, irrevocable
           (except as stated in this section) patent license to make, have made,
           use, offer to sell, sell, import, and otherwise transfer the Work,
           where such license applies only to those patent claims licensable
           by such Contributor that are necessarily infringed by their
           Contribution(s) alone or by combination of their Contribution(s)
           with the Work to which such Contribution(s) was submitted. If You
           institute patent litigation against any entity (including a
           cross-claim or counterclaim in a lawsuit) alleging that the Work
           or a Contribution incorporated within the Work constitutes direct
           or contributory patent infringement, then any patent licenses
           granted to You under this License for that Work shall terminate
           as of the date such litigation is filed.

        4. Redistribution. You may reproduce and distribute copies of the
           Work or Derivative Works thereof in any medium, with or without
           modifications, and in Source or Object form, provided that You
           meet the following conditions:

           (a) You must give any other recipients of the Work or
               Derivative Works a copy of this License; and

           (b) You must cause any modified files to carry prominent notices
               stating that You changed the files; and

           (c) You must retain, in the Source form of any Derivative Works
               that You distribute, all copyright, patent, trademark, and
               attribution notices from the Source form of the Work,
               excluding those notices that do not pertain to any part of
               the Derivative Works; and

           (d) If the Work includes a "NOTICE" text file as part of its
               distribution, then any Derivative Works that You distribute must
               include a readable copy of the attribution notices contained
               within such NOTICE file, excluding those notices that do not
               pertain to any part of the Derivative Works, in at least one
               of the following places: within a NOTICE text file distributed
               as part of the Derivative Works; within the Source form or
               documentation, if provided along with the Derivative Works; or,
               within a display generated by the Derivative Works, if and
               wherever such third-party notices normally appear. The contents
               of the NOTICE file are for informational purposes only and
               do not modify the License. You may add Your own attribution
               notices within Derivative Works that You distribute, alongside
               or as an addendum to the NOTICE text from the Work, provided
               that such additional attribution notices cannot be construed
               as modifying the License.

           You may add Your own copyright statement to Your modifications and
           may provide additional or different license terms and conditions
           for use, reproduction, or distribution of Your modifications, or
           for any such Derivative Works as a whole, provided Your use,
           reproduction, and distribution of the Work otherwise complies with
           the conditions stated in this License.

        5. Submission of Contributions. Unless You explicitly state otherwise,
           any Contribution intentionally submitted for inclusion in the Work
           by You to the Licensor shall be under the terms and conditions of
           this License, without any additional terms or conditions.
           Notwithstanding the above, nothing herein shall supersede or modify
           the terms of any separate license agreement you may have executed
           with Licensor regarding such Contributions.

        6. Trademarks. This License does not grant permission to use the trade
           names, trademarks, service marks, or product names of the Licensor,
           except as required for reasonable and customary use in describing the
           origin of the Work and reproducing the content of the NOTICE file.

        7. Disclaimer of Warranty. Unless required by applicable law or
           agreed to in writing, Licensor provides the Work (and each
           Contributor provides its Contributions) on an "AS IS" BASIS,
           WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
           implied, including, without limitation, any warranties or conditions
           of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
           PARTICULAR PURPOSE. You are solely responsible for determining the
           appropriateness of using or redistributing the Work and assume any
           risks associated with Your exercise of permissions under this License.

        8. Limitation of Liability. In no event and under no legal theory,
           whether in tort (including negligence), contract, or otherwise,
           unless required by applicable law (such as deliberate and grossly
           negligent acts) or agreed to in writing, shall any Contributor be
           liable to You for damages, including any direct, indirect, special,
           incidental, or consequential damages of any character arising as a
           result of this License or out of the use or inability to use the
           Work (including but not limited to damages for loss of goodwill,
           work stoppage, computer failure or malfunction, or any and all
           other commercial damages or losses), even if such Contributor
           has been advised of the possibility of such damages.

        9. Accepting Warranty or Additional Liability. While redistributing
           the Work or Derivative Works thereof, You may choose to offer,
           and charge a fee for, acceptance of support, warranty, indemnity,
           or other liability obligations and/or rights consistent with this
           License. However, in accepting such obligations, You may act only
           on Your own behalf and on Your sole responsibility, not on behalf
           of any other Contributor, and only if You agree to indemnify,
           defend, and hold each Contributor harmless for any liability
           incurred by, or claims asserted against, such Contributor by reason
           of your accepting any such warranty or additional liability.

        END OF TERMS AND CONDITIONS
        """;

    private const string Apache2VerbatimAppendix = """
        APPENDIX: How to apply the Apache License to your work.

           To apply the Apache License to your work, attach the following
           boilerplate notice, with the fields enclosed by brackets "[]"
           replaced with your own identifying information. (Don't include
           the brackets!)  The text should be enclosed in the appropriate
           comment syntax for the file format. We also recommend that a
           file or class name and description of purpose be included on the
           same "printed page" as the copyright notice for easier
           identification within third-party archives.

        Copyright [yyyy] [name of copyright owner]

        Licensed under the Apache License, Version 2.0 (the "License");
        you may not use this file except in compliance with the License.
        You may obtain a copy of the License at

            http://www.apache.org/licenses/LICENSE-2.0

        Unless required by applicable law or agreed to in writing, software
        distributed under the License is distributed on an "AS IS" BASIS,
        WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
        See the License for the specific language governing permissions and
        limitations under the License.
        """;

    internal const string Apache2VerbatimText = Apache2VerbatimTerms + "\n\n" + Apache2VerbatimAppendix + "\n";

    private static readonly string NormalizedApache2Terms = NormalizeApache2(Apache2VerbatimTerms);
    private static readonly string NormalizedApache2Full = NormalizeApache2(Apache2VerbatimText);

    /// <summary>The licence texts by type; <c>{year}</c> and <c>{holder}</c> are filled in.</summary>
    public static readonly IReadOnlyDictionary<string, string> Templates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["MIT"] = Mit,
        ["Apache-2.0"] = Apache,
        ["BSD-3-Clause"] = Bsd3,
        ["Unlicense"] = Unlicense,
    };

    /// <summary>The licence file in <paramref name="repoPath"/>'s root, or null when there is none.</summary>
    public static string? FindLicenseFile(string repoPath) =>
        Candidates.Select(name => Path.Join(repoPath, name)).FirstOrDefault(File.Exists);

    /// <summary>The licence <paramref name="content"/> reads as, by its hallmark text, or null.</summary>
    public static string? Detect(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = content.ToLowerInvariant();
        if (text.Contains("permission is hereby granted, free of charge", StringComparison.Ordinal) && text.Contains("mit license", StringComparison.Ordinal))
        {
            return "MIT";
        }

        if (text.Contains("apache license", StringComparison.Ordinal) && text.Contains("version 2.0", StringComparison.Ordinal))
        {
            return "Apache-2.0";
        }

        if (text.Contains("bsd 3-clause license", StringComparison.Ordinal)
            || (text.Contains("redistribution and use in source and binary forms", StringComparison.Ordinal) && text.Contains("neither the name", StringComparison.Ordinal)))
        {
            return "BSD-3-Clause";
        }

        return text.Contains("free and unencumbered software released into the public domain", StringComparison.Ordinal) ? "Unlicense" : null;
    }

    /// <summary>Extracts copyright notice lines from <paramref name="content"/>, normalizing Markdown emphasis and excluding license prose and placeholders.</summary>
    public static IReadOnlyList<string> ExtractCopyrightLines(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (IsVerbatimApache2(content))
        {
            return [];
        }

        var notices = new List<string>();
        foreach (var rawLine in content.ReplaceLineEndings("\n").Split('\n'))
        {
            var normalized = NormalizeNoticeLine(rawLine);
            if (CopyrightNoticeLine().IsMatch(normalized)
                && !normalized.Contains("[yyyy]", StringComparison.OrdinalIgnoreCase)
                && !normalized.Contains("[name of copyright owner]", StringComparison.OrdinalIgnoreCase))
            {
                notices.Add(normalized);
            }
        }

        return notices;
    }

    /// <summary>Whether <paramref name="content"/> is the complete verbatim Apache-2.0 licence text (with or without its appendix).</summary>
    public static bool IsVerbatimApache2(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var normalized = NormalizeApache2(content);
        return string.Equals(normalized, NormalizedApache2Full, StringComparison.Ordinal)
            || string.Equals(normalized, NormalizedApache2Terms, StringComparison.Ordinal);
    }

    /// <summary>Audits <paramref name="repoPath"/>'s root for a licence of <paramref name="expectedType"/> naming <paramref name="holder"/> and <paramref name="year"/>.</summary>
    public static LicenseAudit Inspect(string repoPath, string expectedType, string holder, int year, bool isFork = false, bool isPrivate = false)
    {
        ArgumentNullException.ThrowIfNull(repoPath);
        ArgumentNullException.ThrowIfNull(holder);
        var repoName = Path.GetFileName(Path.TrimEndingDirectorySeparator(repoPath));
        if (FindLicenseFile(repoPath) is not { } file)
        {
            return isPrivate
                ? new(repoName, false, null, null, expectedType, false, false, true, ["No LICENSE file (private repo)."]) { IsFork = isFork }
                : new(repoName, false, null, null, expectedType, false, false, false, ["No LICENSE file found in repository root."]) { IsFork = isFork };
        }

        var content = ReadText(file);
        var detected = Detect(content);
        var copyrightLines = ExtractCopyrightLines(content);
        var details = new List<string>();
        if (detected != expectedType)
        {
            details.Add($"Detected license '{detected ?? "None"}' differs from expected '{expectedType}'.");
        }

        var noNoticeRequired = expectedType == "Unlicense" || (expectedType == "Apache-2.0" && detected == "Apache-2.0" && IsVerbatimApache2(content));
        var current = year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (isFork && !noNoticeRequired)
        {
            var ownerLines = copyrightLines.Where(line => line.Contains(holder, StringComparison.OrdinalIgnoreCase)).ToList();
            var hasUpstream = copyrightLines.Any(line => !line.Contains(holder, StringComparison.OrdinalIgnoreCase));
            var forkHolderValid = ownerLines.Count > 0;
            var forkYearValid = ownerLines.Any(line => line.Contains(current, StringComparison.Ordinal) || line.Contains("present", StringComparison.OrdinalIgnoreCase));
            if (!hasUpstream)
            {
                details.Add("Fork is missing an upstream copyright notice.");
            }

            if (!forkHolderValid)
            {
                details.Add($"Copyright holder '{holder}' not found in fork license (add under upstream notice).");
            }
            else if (!forkYearValid)
            {
                details.Add($"Current year ({current}) or 'present' not found in owner copyright line.");
            }

            var forkAligned = detected == expectedType && hasUpstream && forkHolderValid && forkYearValid;
            return new(repoName, true, Path.GetFileName(file), detected, expectedType, forkHolderValid, forkYearValid, forkAligned, details)
            {
                CopyrightLines = copyrightLines,
                IsFork = true,
                HasUpstreamNotice = hasUpstream,
            };
        }

        var lower = content.ToLowerInvariant();
        var holderValid = lower.Contains(holder.ToLowerInvariant(), StringComparison.Ordinal);
        if (!holderValid && !noNoticeRequired)
        {
            details.Add($"Copyright holder '{holder}' not found in license.");
        }

        var yearValid = content.Contains(current, StringComparison.Ordinal) || lower.Contains("present", StringComparison.Ordinal);
        if (!yearValid && !noNoticeRequired)
        {
            details.Add($"Current year ({current}) or 'present' not found in copyright line.");
        }

        var aligned = detected == expectedType && (holderValid || noNoticeRequired) && (yearValid || noNoticeRequired);
        return new(repoName, true, Path.GetFileName(file), detected, expectedType, holderValid, yearValid, aligned, details)
        {
            CopyrightLines = copyrightLines,
            IsFork = isFork,
            HasUpstreamNotice = copyrightLines.Any(line => !line.Contains(holder, StringComparison.OrdinalIgnoreCase)),
        };
    }

    /// <summary>The canonical <paramref name="licenseType"/> text (MIT when unknown) for <paramref name="holder"/> in <paramref name="year"/>.</summary>
    public static string Generate(string licenseType, string holder, int year)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var template = Templates.TryGetValue(licenseType, out var known) ? known : Mit;
        return template
            .Replace("{year}", year.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{holder}", holder, StringComparison.Ordinal);
    }

    /// <summary>
    /// Keeps <paramref name="existing"/>'s copyright lines in <paramref name="generated"/>: other holders verbatim, the
    /// policy holder's with its first year kept and the range run to <paramref name="year"/>. MIT, BSD and Apache require
    /// existing notices be retained, so a new holder is added beside them rather than replacing them.
    /// </summary>
    public static string PreserveExistingNotices(string generated, string existing, string holder, int year)
    {
        ArgumentNullException.ThrowIfNull(generated);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(holder);
        var lines = ExtractCopyrightLines(existing);
        var fresh = CopyrightLine().Match(generated);
        if (lines.Count == 0 || !fresh.Success)
        {
            return generated;
        }

        var kept = new List<string>();
        var hasHolder = false;
        foreach (var line in lines)
        {
            var kept1 = line;
            if (line.ToLowerInvariant().Contains(holder.ToLowerInvariant(), StringComparison.Ordinal))
            {
                hasHolder = true;
                if (YearStart().Match(line) is { Success: true } first)
                {
                    var start = int.Parse(first.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    var range = start < year ? $"{start}-{year}" : year.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    kept1 = YearRange().Replace(line, range, 1);
                }
            }

            kept.Add(kept1.TrimEnd());
        }

        if (!hasHolder)
        {
            kept.Add(fresh.Value);
        }

        return string.Concat(generated.AsSpan(0, fresh.Index), string.Join('\n', kept), generated.AsSpan(fresh.Index + fresh.Length));
    }

    /// <summary>
    /// Writes the canonical LICENSE to <paramref name="repoPath"/>, keeping existing copyright notices, unless what is
    /// there already matches. Nothing is written on a dry run.
    /// </summary>
    public static FileChange Align(string repoPath, string licenseType, string holder, int year, bool dryRun)
    {
        var file = Path.Join(repoPath, "LICENSE");
        var content = Generate(licenseType, holder, year);
        if (File.Exists(file))
        {
            var current = ReadText(file);
            if (licenseType == "Apache-2.0" && IsVerbatimApache2(current))
            {
                return new(false, "Already up to date.");
            }

            content = PreserveExistingNotices(content, current, holder, year);
            if (current.Trim() == content.Trim())
            {
                return new(false, "Already up to date.");
            }
        }

        if (dryRun)
        {
            return new(true, $"[Dry Run] Would write canonical {licenseType} LICENSE to LICENSE.");
        }

        File.WriteAllText(file, content);
        return new(true, $"Wrote canonical {licenseType} LICENSE to LICENSE.");
    }

    /// <summary>
    /// Scans <paramref name="repoPath"/>'s source files for <c>SPDX-License-Identifier: <paramref name="spdxId"/></c>
    /// in their first 15 lines, ignoring case. <see cref="IgnoredDirs"/> are pruned, not walked.
    /// </summary>
    public static SpdxScan AuditSpdx(string repoPath, string spdxId)
    {
        var marker = $"SPDX-License-Identifier: {spdxId}".ToLowerInvariant();
        var missing = new List<string>();
        var total = 0;
        foreach (var file in SourceFiles(repoPath))
        {
            total++;
            try
            {
                using var reader = new StreamReader(file, new System.Text.UTF8Encoding(false, false));
                var header = new List<string>();
                for (var i = 0; i < 15 && reader.ReadLine() is { } line; i++)
                {
                    header.Add(line);
                }

                if (!string.Join('\n', header).ToLowerInvariant().Contains(marker, StringComparison.Ordinal))
                {
                    missing.Add(Path.GetRelativePath(repoPath, file).Replace('\\', '/'));
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return new(total, missing);
    }

    /// <summary>The text of <paramref name="file"/> with line endings read as <c>\n</c>.</summary>
    internal static string ReadText(string file) => File.ReadAllText(file).ReplaceLineEndings("\n");

    private static IEnumerable<string> SourceFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(directory, "*", options).Order(StringComparer.Ordinal))
            {
                if (SourceExtensions.Any(extension => file.EndsWith(extension, StringComparison.Ordinal)))
                {
                    yield return file;
                }
            }

            foreach (var child in Directory.EnumerateDirectories(directory, "*", options).Where(child => !IgnoredDirs.Contains(Path.GetFileName(child))))
            {
                pending.Push(child);
            }
        }
    }

    private static string NormalizeApache2(string content) =>
        WhitespaceRun().Replace(
            content.Replace("https://www.apache.org/licenses/", "http://www.apache.org/licenses/", StringComparison.OrdinalIgnoreCase),
            " ").Trim();

    private static string NormalizeNoticeLine(string line)
    {
        var normalized = MarkdownLinePrefix().Replace(line.Trim(), string.Empty);
        normalized = MarkdownBoldItalicAsterisks().Replace(normalized, "$1");
        normalized = MarkdownBoldItalicUnderscores().Replace(normalized, "$1");
        normalized = MarkdownBoldAsterisks().Replace(normalized, "$1");
        normalized = MarkdownBoldUnderscores().Replace(normalized, "$1");
        normalized = MarkdownItalicAsterisks().Replace(normalized, "$1");
        normalized = MarkdownItalicUnderscores().Replace(normalized, "$1");
        normalized = MarkdownInlineCode().Replace(normalized, "$1");
        return normalized.Trim();
    }

    [GeneratedRegex(@"^[ \t]*Copyright\b.*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyrightLine();

    [GeneratedRegex(@"^Copyright\b:?\s*(?:(?:\(c\)|©)\s*(?:(?:19|20)\d{2}(?:\s*[-–,]\s*(?:(?:19|20)\d{2}|present))*,?\s+\S.*|(?!(?:19|20)\d{2}\b)\S.*)|(?:19|20)\d{2}(?:\s*[-–,]\s*(?:(?:19|20)\d{2}|present))*,?\s+\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyrightNoticeLine();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRun();

    [GeneratedRegex(@"^(?:(?:>\s*)+|#+\s+|[-*+]\s+)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinePrefix();

    [GeneratedRegex(@"\*\*\*(?!\s)(.+?)(?<!\s)\*\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldItalicAsterisks();

    [GeneratedRegex(@"(?<!\w)___(?!\s)(.+?)(?<!\s)___(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldItalicUnderscores();

    [GeneratedRegex(@"\*\*(?!\s)(.+?)(?<!\s)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldAsterisks();

    [GeneratedRegex(@"(?<!\w)__(?!\s)(.+?)(?<!\s)__(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldUnderscores();

    [GeneratedRegex(@"(?<!\w)\*(?!\s)(.+?)(?<!\s)\*(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownItalicAsterisks();

    [GeneratedRegex(@"(?<!\w)_(?!\s)(.+?)(?<!\s)_(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownItalicUnderscores();

    [GeneratedRegex(@"`([^`\r\n]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownInlineCode();

    [GeneratedRegex(@"\b((?:19|20)\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex YearStart();

    [GeneratedRegex(@"\b(?:19|20)\d{2}(?:\s*-\s*(?:19|20)\d{2})?\b", RegexOptions.CultureInvariant)]
    private static partial Regex YearRange();
}
