using Rig.Core.Estate;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Tests.Otel;

namespace Rig.Core.Tests.Estate;

public sealed class MacVolumeTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;

    private readonly TempDir _root = new();

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string SamplePlist = """
        <?xml version="1.0" encoding="UTF-8"?>
        <plist version="1.0">
        <dict>
          <key>Containers</key>
          <array>
            <dict>
              <key>ContainerReference</key><string>disk1</string>
              <key>CapacityCeiling</key><integer>524288000</integer>
              <key>CapacityFree</key><integer>500000000</integer>
              <key>Volumes</key><array/>
            </dict>
            <dict>
              <key>ContainerReference</key><string>disk3</string>
              <key>CapacityCeiling</key><integer>245107195904</integer>
              <key>CapacityFree</key><integer>21474836480</integer>
              <key>Volumes</key>
              <array>
                <dict>
                  <key>MountPoint</key><string>/System/Volumes/Data</string>
                  <key>CapacityInUse</key><integer>194386927616</integer>
                  <key>Roles</key><array><string>Data</string></array>
                </dict>
                <dict>
                  <key>MountPoint</key><string>/System/Volumes/VM</string>
                  <key>CapacityInUse</key><integer>2147545088</integer>
                  <key>Roles</key><array><string>VM</string></array>
                </dict>
                <dict>
                  <key>MountPoint</key><string>/</string>
                  <key>CapacityInUse</key><integer>13756952576</integer>
                  <key>Roles</key><array><string>System</string></array>
                </dict>
                <dict>
                  <key>MountPoint</key><string>/System/Volumes/Preboot</string>
                  <key>CapacityInUse</key><integer>9675702272</integer>
                  <key>Roles</key><array><string>Preboot</string></array>
                </dict>
              </array>
            </dict>
          </array>
        </dict>
        </plist>
        """;

    [Fact]
    public void ParseApfsList_picks_the_data_container_and_sums_volumes_by_role()
    {
        var summary = MacVolume.ParseApfsList(SamplePlist, ["com.apple.os.update-abc"]);

        Assert.NotNull(summary);
        Assert.Equal("disk3", summary.Container);
        Assert.Equal(245107195904L, summary.Total);
        Assert.Equal(21474836480L, summary.Free);
        Assert.Equal(245107195904L - 21474836480L, summary.Used);
        Assert.Equal(194386927616L, summary.DataUsed);
        Assert.Equal(2147545088L, summary.VmUsed);
        Assert.Equal(13756952576L + 9675702272L, summary.SystemUsed);
        Assert.Equal(["com.apple.os.update-abc"], summary.Snapshots);
    }

    [Fact]
    public void ParseApfsList_returns_null_on_malformed_xml_or_missing_containers()
    {
        Assert.Null(MacVolume.ParseApfsList("<not-xml"));
        Assert.Null(MacVolume.ParseApfsList("<plist><dict></dict></plist>"));
    }

    [Fact]
    public void ParseSnapshots_ignores_headers_and_blank_lines()
    {
        var parsed = MacVolume.ParseSnapshots(
            "Snapshots for disk /:\ncom.apple.os.update-123\n\ncom.apple.TimeMachine.2026-12-11-120000.local\n");

        Assert.Equal(["com.apple.os.update-123", "com.apple.TimeMachine.2026-12-11-120000.local"], parsed);
    }

    [Fact]
    public void ExpandMatches_expands_home_and_trailing_wildcards()
    {
        var home = _root.Folder("home");
        var a = _root.Folder("home/Library/Caches/com.a.ShipIt");
        var b = _root.Folder("home/Library/Caches/com.b.ShipIt");
        _ = _root.Folder("home/Library/Caches/other");

        var matches = MacVolume.ExpandMatches("~/Library/Caches/*.ShipIt", home);

        Assert.Equal([a, b], matches);
        Assert.Empty(MacVolume.ExpandMatches("~/Library/Caches/missing", home));
    }

    [Fact]
    public async Task InspectAsync_reads_container_roots_and_hogs_sorted_by_freeable_bytes()
    {
        var home = _root.Folder("home");
        var code = _root.Folder("home/code");
        var personal = _root.Folder("home/code/personal");
        var nuget = _root.Folder("home/.nuget/packages");
        var gradle = _root.Folder("home/.gradle/caches");
        var proc = new FakeProc()
            .Answer(new Ran(0, SamplePlist, string.Empty), "diskutil", "apfs", "list", "-plist")
            .Answer(new Ran(0, "Snapshots for disk /:\ncom.apple.os.update-xyz\n", string.Empty), "tmutil", "listlocalsnapshots", "/");
        var sizes = new Dictionary<string, TreeSize>(StringComparer.Ordinal)
        {
            [Path.GetFullPath(personal)] = new(10 * GB, 50 * GB),
            [Path.GetFullPath(nuget)] = new(15 * GB, 0),
            [Path.GetFullPath(gradle)] = new(4 * GB, 0),
        };
        var volume = new MacVolume(proc, path => sizes.GetValueOrDefault(Path.GetFullPath(path), new TreeSize(0, 0)));

        var report = await volume.InspectAsync(home, code, rootFloor: GB, hogFloor: GB, Token);

        Assert.NotNull(report.Container);
        Assert.Equal("disk3", report.Container.Container);
        Assert.Equal(["com.apple.os.update-xyz"], report.Container.Snapshots);
        Assert.Contains(report.Roots, r => r.Path == personal && r.Size == new TreeSize(10 * GB, 50 * GB));
        Assert.Equal(
            [("Gradle caches", "situational", 4 * GB), ("NuGet global packages", "refillable", 15 * GB)],
            report.Hogs
                .Where(h => h.Hog.Label is "NuGet global packages" or "Gradle caches")
                .Select(h => (h.Hog.Label, h.Hog.Lifecycle, h.Size.Freeable)));
    }

    [Fact]
    public void FindSupersededVersions_keeps_symlink_target_and_flags_older_versions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix symlink for version stack.");
        var home = _root.Folder("stack-home");
        var v1 = _root.Folder("stack-home/releases/1.0.0");
        var v2 = _root.Folder("stack-home/releases/2.0.0");
        var v3 = _root.Folder("stack-home/releases/3.0.0");
        var current = Path.Join(home, "current");
        _ = Directory.CreateSymbolicLink(current, v2);
        var store = new VersionedStore("Old releases", "~/releases", "~/current", "delete old");

        var (active, stale) = MacVolume.FindSupersededVersions(store, home);

        Assert.Equal("2.0.0", active);
        Assert.Equal([v1, v3], stale);
    }

    [Fact]
    public void FindSupersededVersions_falls_back_to_newest_entry_when_no_symlink_exists()
    {
        var home = _root.Folder("nosym-home");
        var oldDir = _root.Folder("nosym-home/versions/1.0");
        var newDir = _root.Folder("nosym-home/versions/2.0");
        Directory.SetLastWriteTimeUtc(oldDir, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(newDir, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var store = new VersionedStore("Old versions", "~/versions", "~/missing-link", "delete old");

        var (active, stale) = MacVolume.FindSupersededVersions(store, home);

        Assert.Equal("2.0", active);
        Assert.Equal([oldDir], stale);
    }

    [Fact]
    public void ParseApfsList_prefers_mounted_boot_data_volume_over_earlier_data_role_container()
    {
        const string multiInstallPlist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict><key>Containers</key><array>
              <dict>
                <key>ContainerReference</key><string>disk2</string>
                <key>CapacityCeiling</key><integer>500000000000</integer>
                <key>CapacityFree</key><integer>400000000000</integer>
                <key>Volumes</key><array>
                  <dict>
                    <key>MountPoint</key><string>/Volumes/OtherOS - Data</string>
                    <key>CapacityInUse</key><integer>90000000000</integer>
                    <key>Roles</key><array><string>Data</string></array>
                  </dict>
                </array>
              </dict>
              <dict>
                <key>ContainerReference</key><string>disk3</string>
                <key>CapacityCeiling</key><integer>245107195904</integer>
                <key>CapacityFree</key><integer>21474836480</integer>
                <key>Volumes</key><array>
                  <dict>
                    <key>MountPoint</key><string>/System/Volumes/Data</string>
                    <key>CapacityInUse</key><integer>194386927616</integer>
                    <key>Roles</key><array><string>Data</string></array>
                  </dict>
                </array>
              </dict>
            </array></dict></plist>
            """;

        var summary = MacVolume.ParseApfsList(multiInstallPlist);

        Assert.NotNull(summary);
        Assert.Equal("disk3", summary.Container);
        Assert.Equal(194386927616L, summary.DataUsed);
    }

    [Fact]
    public void NonOverlappingFreeable_excludes_nested_hog_paths_from_subtotal()
    {
        var outerPath = _root.Folder("opt/homebrew");
        var innerPath = _root.Folder("opt/homebrew/share/android-commandlinetools");
        var siblingPath = _root.Folder("opt/homebrew-extra");
        MacHogHit[] hits =
        [
            new(new MacHog("Homebrew", outerPath, "clean", "review", "situational"), new TreeSize(14 * GB, 0), [outerPath]),
            new(new MacHog("Android SDK", innerPath, "drop", "review", "situational"), new TreeSize(9 * GB, 0), [innerPath]),
            new(new MacHog("Extra", siblingPath, "drop", "review", "situational"), new TreeSize(2 * GB, 0), [siblingPath]),
        ];

        Assert.Equal(16 * GB, MacVolume.NonOverlappingFreeable(hits));
    }

    [Fact]
    public async Task ReadContainerAsync_returns_null_when_diskutil_fails()
    {
        var volume = new MacVolume(new FakeProc().Answer(new Ran(1, string.Empty, "err"), "diskutil"), _ => new TreeSize(0, 0));

        Assert.Null(await volume.ReadContainerAsync(Token));
    }

    [Fact]
    public void ParseApfsList_falls_back_to_a_data_role_container_when_nothing_mounts_the_boot_volume()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict><key>Containers</key><array>
              <dict>
                <key>ContainerReference</key><string>disk1</string>
                <key>CapacityCeiling</key><integer>100</integer>
                <key>CapacityFree</key><integer>50</integer>
                <key>Volumes</key><array/>
              </dict>
              <dict>
                <key>ContainerReference</key><string>disk2</string>
                <key>CapacityCeiling</key><integer>200</integer>
                <key>CapacityFree</key><integer>40</integer>
                <key>Volumes</key><array>
                  <dict><key>MountPoint</key><string>/Volumes/Other</string><key>CapacityInUse</key><integer>120</integer><key>Roles</key><array><string>Data</string></array></dict>
                </array>
              </dict>
            </array></dict></plist>
            """;

        Assert.Equal("disk2", MacVolume.ParseApfsList(plist)?.Container);
    }

    [Fact]
    public void ParseApfsList_falls_back_to_the_largest_container_when_none_has_a_data_volume()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict><key>Containers</key><array>
              <dict><key>ContainerReference</key><string>disk1</string><key>CapacityCeiling</key><integer>100</integer><key>CapacityFree</key><integer>50</integer></dict>
              <dict><key>ContainerReference</key><string>disk9</string><key>CapacityCeiling</key><integer>500</integer><key>CapacityFree</key><integer>200</integer></dict>
            </array></dict></plist>
            """;

        Assert.Equal("disk9", MacVolume.ParseApfsList(plist)?.Container);
    }

    [Fact]
    public void ExpandMatches_returns_home_itself_and_nothing_under_a_missing_parent()
    {
        var home = _root.Folder("home");

        Assert.Equal([home], MacVolume.ExpandMatches("~", home));
        Assert.Empty(MacVolume.ExpandMatches("~/missing-parent/*", home));
    }

    [Fact]
    public void FindSupersededVersions_flags_nothing_for_a_missing_or_single_version_store()
    {
        var home = _root.Folder("home");
        _ = _root.Folder("home/single/1.0");

        Assert.Equal((null, []), MacVolume.FindSupersededVersions(new VersionedStore("None", "~/absent", "~/link", "del"), home));
        Assert.Equal(("1.0", []), MacVolume.FindSupersededVersions(new VersionedStore("One", "~/single", "~/link", "del"), home));
    }

    [Fact]
    public async Task ScanRootsAsync_measures_a_code_root_without_child_folders_as_a_whole()
    {
        var home = _root.Folder("home");
        var emptyCode = _root.Folder("code");
        var volume = new MacVolume(new FakeProc(), _ => new TreeSize(2 * GB, 0));

        var roots = await volume.ScanRootsAsync(home, emptyCode, floor: GB, Token);

        Assert.Contains(roots, r => Path.GetFullPath(r.Path) == Path.GetFullPath(emptyCode));
    }

    [Fact]
    public async Task ScanHogsAsync_reports_superseded_versions_when_the_active_link_is_missing()
    {
        var home = _root.Folder("home");
        var old = _root.Folder("home/stack/1.0");
        var current = _root.Folder("home/stack/2.0");
        Directory.SetLastWriteTimeUtc(old, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(current, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var volume = new MacVolume(new FakeProc(), _ => new TreeSize(2 * GB, 0));

        var hogs = await volume.ScanHogsAsync(home, [], [new VersionedStore("Old stack", "~/stack", "~/absent", "del")], floor: GB, Token);

        var hit = Assert.Single(hogs);
        Assert.Equal("superseded", hit.Hog.Lifecycle);
        Assert.Equal([old], hit.Paths);
    }

    [Fact]
    public void MeasureLocal_excludes_Library_CloudStorage_and_Mobile_Documents_but_measures_other_Library_subfolders()
    {
        var library = _root.Folder("home/Library");
        var cacheFile = Path.Join(_root.Folder("home/Library/Caches"), "keep.bin");
        var driveFile = Path.Join(_root.Folder("home/Library/CloudStorage/GoogleDrive"), "cloud.bin");
        var icloudFile = Path.Join(_root.Folder("home/Library/Mobile Documents/iCloud"), "doc.bin");
        File.WriteAllBytes(cacheFile, new byte[4096]);
        File.WriteAllBytes(driveFile, new byte[65536]);
        File.WriteAllBytes(icloudFile, new byte[65536]);

        var size = DiskUsage.WalkSize(library, inspect: null, MacVolume.IsExcludedCloudPath);

        Assert.Equal(new TreeSize(DiskUsage.Cluster, 0), size);
        Assert.False(MacVolume.IsExcludedCloudPath(Path.Join(_root.Path, "other/CloudStorage")));
    }

    [Fact]
    public void VersionedStores_flags_superseded_pnpm_store_versions()
    {
        var home = _root.Folder("pnpm-home");
        var v3 = _root.Folder("pnpm-home/Library/pnpm/store/v3");
        var v10 = _root.Folder("pnpm-home/Library/pnpm/store/v10");
        var v11 = _root.Folder("pnpm-home/Library/pnpm/store/v11");
        Directory.SetLastWriteTimeUtc(v3, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(v10, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(v11, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));
        var pnpmStore = Assert.Single(MacVolume.VersionedStores, s => s.Label == "Old pnpm stores");

        var (active, stale) = MacVolume.FindSupersededVersions(pnpmStore, home);

        Assert.Equal("v11", active);
        Assert.Equal([v10, v3], stale);
    }

    [Theory]
    [InlineData("superseded", 0)]
    [InlineData("situational", 1)]
    [InlineData("history", 2)]
    [InlineData("refillable", 3)]
    [InlineData("other", 4)]
    public void LifecycleRank_orders_permanent_wins_first_and_unknown_lifecycles_last(string lifecycle, int rank) =>
        Assert.Equal(rank, MacVolume.LifecycleRank(lifecycle));
}
