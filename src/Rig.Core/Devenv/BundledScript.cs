using Rig.Core.Storage;

namespace Rig.Core.Devenv;

/// <summary>A script embedded in Rig.Core that devenv copies onto the machine, compared and written with LF line endings.</summary>
/// <param name="Resource">The script's manifest resource name in Rig.Core.</param>
public sealed class BundledScript(string Resource)
{
    private readonly Lazy<byte[]> _bundled = new(() => Load(Resource));

    /// <summary>The bundled script, with LF line endings.</summary>
    public ReadOnlySpan<byte> Bytes => _bundled.Value;

    /// <summary>Whether the file at <paramref name="path"/> matches the bundled script, line endings aside.</summary>
    public bool Current(string path) =>
        FileGuard.Try(() => Canonical(File.ReadAllBytes(path)).AsSpan().SequenceEqual(Bytes), false);

    /// <summary>Copies the bundled script to <paramref name="path"/>; throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot.</summary>
    public void Install(string path)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, _bundled.Value);
    }

    private static byte[] Load(string resource)
    {
        using var stream = typeof(BundledScript).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{resource} is not embedded in Rig.Core.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Canonical(copy.ToArray());
    }

    private static byte[] Canonical(byte[] data) =>
        [.. data.Where((value, i) => !(value == '\r' && i + 1 < data.Length && data[i + 1] == '\n'))];
}
