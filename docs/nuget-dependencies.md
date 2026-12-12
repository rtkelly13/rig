# NuGet dependencies

rig's C# packages are managed by Paket ([ADR 0025](adr/0025-paket-for-nuget-dependencies.md)): `dotnet tool restore`
once, then `dotnet restore`. Versions live in `paket.dependencies`, and `paket.lock` records the resolution.

## Pinned and floating packages

`paket.lock` records one exact version for every package, so a build is reproducible either way. `paket.dependencies`
uses `lowest_matching: false` (floating by default with hard `~>` upper bounds) and `strategy: min` (unconstrained
transitives stay at their floor):

| Kind | Line | Moves when |
|---|---|---|
| Minor+patch float | `nuget X ~> 1.2` | `paket update` regenerates the lock: newest `1.*` (`< 2.0`). |
| Patch-only float | `nuget X ~> 1.2.3` | `paket update` regenerates the lock: newest `1.2.*` (`< 1.3`), used for 0.x and fast-moving APIs. |
| Exact pin | `nuget X = 1.2.3` | Someone edits the line (reserved for coupled versions). |

- **`=`, not `==`.** Paket's `==` is a conflict override that forces a version over other packages' requirements. An
  exact pin is `=`.
- **Exact pins (only where versions are coupled or break on patch):**
  - `Paket.Core`, kept in step with the Paket tool in `.config/dotnet-tools.json`;
  - `Microsoft.CodeAnalysis.BannedApiAnalyzers`, because a new rule is a build error;
  - pairs that must move together:
    - `xunit.v3.mtp-v2` with `Microsoft.Testing.Extensions.TrxReport`;
    - `SkiaSharp.NativeAssets.Linux.NoDependencies` with the SkiaSharp that `Svg.Skia` brings in;
    - `Microsoft.Playwright` with `ChromiumRenderer.PinnedBrowserVersion`, since each release drives a different
      Chromium build.
- **Floating with hard limits (`~>`):**
  - patch-only (`~> x.y.z`): the CLI stack (`DotMake.CommandLine`, `System.CommandLine`, `Spectre.Console`),
    `ModelContextProtocol*`, `Microsoft.Windows.CsWin32`, and legacy `4.3.*` `Sidecar` advisory floors;
  - minor+patch (`~> x.y`): `Microsoft.Data.Sqlite`, `Sidecar` `10.*` advisory overrides (`WinHttpHandler`, `Pkcs`),
    stable libraries (`Markdig`, `YamlDotNet`, `Tomlyn`, `NetTopologySuite`), test-only packages, and the image stack
    evaluation packages (`ImageSharp`, `Svg.Skia`, guarded by the image cross-check).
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
