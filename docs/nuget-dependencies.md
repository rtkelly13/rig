# NuGet dependencies

rig's C# packages are managed by Paket ([ADR 0025](adr/0025-paket-for-nuget-dependencies.md)): `dotnet tool restore`
once, then `dotnet restore`. Versions live in `paket.dependencies`, and `paket.lock` records the resolution.

## Pinned and floating packages

`paket.lock` records one exact version for every package, so a build is reproducible either way. What the line in
`paket.dependencies` decides is which packages may move when the lock is regenerated.

| Kind | Line | Moves when |
|---|---|---|
| Pinned | `nuget X = 1.2.3` | Someone edits the line. |
| Floating | `nuget X ~> 1.2 lowest_matching: false` | `paket update` regenerates the lock: newest `1.*`, never `2.0`. |

- **`=`, not `==`.** Paket's `==` is a conflict override that forces a version over other packages' requirements. An
  exact pin is `=`.
- **Floating lines need `lowest_matching: false`.** The file-wide `lowest_matching: true` would hold a `~>` range at
  its floor. `strategy: min` still keeps transitives at their floor for both kinds.
- **Pinned:**
  - the CLI stack (ADR 0023 item 4);
  - `Microsoft.Data.Sqlite`, kept with the .NET runtime;
  - the 0.x packages (`Spectre.Console`, `Microsoft.Windows.CsWin32`);
  - `ModelContextProtocol`;
  - `Microsoft.CodeAnalysis.BannedApiAnalyzers`, because a new rule is a build error;
  - pairs that must move together:
    - `xunit.v3.mtp-v2` with `Microsoft.Testing.Extensions.TrxReport`;
    - `SkiaSharp.NativeAssets.Linux.NoDependencies` with the SkiaSharp that `Svg.Skia` brings in;
    - `Microsoft.Playwright` with `ChromiumRenderer.PinnedBrowserVersion`, since each release drives a different
      Chromium build;
  - the whole `Sidecar` group, so Paket.Core matches the Paket tool.
- **Floating** (on `~> major.minor`):
  - stable libraries: Markdig, YamlDotNet, Tomlyn, NetTopologySuite;
  - test-only packages;
  - the image stack evaluation packages (ImageSharp, Svg.Skia). Their upgrades can change rendered output, which the
    image cross-check catches.
- **How changes arrive:**
  - Renovate's weekly lock-file maintenance runs `paket update`, which moves floating packages and transitives in one
    reviewable `paket.lock` diff.
  - A new major, or a new version of a pinned package, arrives as a Renovate PR that edits the line.
  - By hand: `dotnet paket update` (everything that may move) or `dotnet paket update <package>`. `paket install`
    changes nothing already locked.

## What moved when Paket came in

`dotnet list package --include-transitive` before (CPM) and after (Paket), per project, 18 projects. The same pattern
recurs in all of them:

- `Microsoft.Bcl.AsyncInterfaces` 6.0.0 to 9.0.6 in every project that has it.
- `Microsoft.Extensions.{Configuration,DependencyInjection,FileProviders}.Abstractions` and `Primitives` 10.0.12 to
  10.0.14 in the test projects.
- Added: `System.Text.Json` 8.0.5, `System.Diagnostics.DiagnosticSource` 5.0.0, `System.Security.Principal.Windows`
  5.0.0, `System.Memory` 4.5.3 (Rig.Core), `System.Threading.Channels` 9.0.6 (Rig.Specs).
- Removed from Rig.Cli, Rig.Specs and the test projects: `Microsoft.Extensions.*` packages that Rig.Web's
  `Microsoft.AspNetCore.App` framework reference now prunes.

None of these is a package rig references directly.
