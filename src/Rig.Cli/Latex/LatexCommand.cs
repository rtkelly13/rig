using DotMake.CommandLine;
using Rig.Cli.Commands;

namespace Rig.Cli.Latex;

/// <summary>
/// <c>rig latex doctor|setup|build</c>: provisions XeLaTeX and builds the blog's CV PDF the way its GitHub workflow
/// does. Exit codes: 0 done (doctor always reports and exits 0), 1 a missing tool or a failed install or build.
/// </summary>
[CliCommand(Name = "latex", Description = "Manage and compile LaTeX documents locally with XeLaTeX.")]
internal sealed class LatexCommand(ICliHandler<LatexCommand> handler)
{
    /// <summary>A group named without one of its verbs is the parser's error.</summary>
    public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);

    /// <summary><c>rig latex doctor</c>: what is installed and what is missing.</summary>
    [CliCommand(Name = "doctor", Description = "Diagnose the local LaTeX / XeLaTeX toolchain.")]
    internal sealed class DoctorCommand(ICliHandler<DoctorCommand> handler)
    {
        /// <summary>One line per tool, then a verdict; always exit 0.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig latex setup</c>: BasicTeX and the packages, through Homebrew.</summary>
    [CliCommand(Name = "setup", Description = "Install BasicTeX and the LaTeX packages the CV needs, on macOS via Homebrew.")]
    internal sealed class SetupCommand(ICliHandler<SetupCommand> handler)
    {
        /// <summary>Installs what is missing; stops at the first failure.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }

    /// <summary><c>rig latex build</c>: the CV PDF, compiled the way the blog's workflow does.</summary>
    [CliCommand(Name = "build", Description = "Compile the CV with XeLaTeX, exactly as the blog's GitHub workflow does.")]
    internal sealed class BuildCommand(ICliHandler<BuildCommand> handler)
    {
        /// <summary>The .tex file to compile (default: blog/cv/template.tex).</summary>
        [CliOption(Name = "--file", Aliases = ["-f"], Required = false, Description = "The .tex file to compile (default: blog/cv/template.tex).")]
        public string? TexFile { get; set; }

        /// <summary>Where the PDF goes (default: blog/public/cv.pdf).</summary>
        [CliOption(Name = "--output", Aliases = ["-o"], Required = false, Description = "Where the PDF goes (default: blog/public/cv.pdf).")]
        public string? Target { get; set; }

        /// <summary>Regenerate template.tex from data/about/*.json first. This is what build always does.</summary>
        [CliOption(Name = "--sync-data", Description = "Regenerate template.tex from data/about/*.json first (the default).")]
        public bool SyncData { get; set; }

        /// <summary>Compile template.tex as it is.</summary>
        [CliOption(Name = "--no-sync-data", Description = "Compile template.tex as it is.")]
        public bool NoSyncData { get; set; }

        /// <summary>Compiles and, when XeLaTeX wrote one, copies the PDF into place.</summary>
        public Task<int> RunAsync(CliContext context) => handler.HandleAsync(this, context);
    }
}
