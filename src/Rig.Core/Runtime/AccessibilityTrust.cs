using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Rig.Core.Runtime;

/// <summary>
/// Whether macOS trusts this process for Accessibility, and the one call that asks the user to grant it. Kept apart from
/// <see cref="Chrome.MacOS.IAxApi.Trusted"/>, which never prompts, so only the hidden <c>rig runtime accessibility --prompt</c>, which an interactive <c>rig runtime install</c> has launchd run, can
/// show the dialog: a scheduled tick never does.
/// </summary>
public interface IAccessibilityTrust
{
    /// <summary>Whether this process is trusted. Never prompts.</summary>
    bool Trusted();

    /// <summary>
    /// Asks macOS to prompt: it adds this program to the Accessibility list, switched off, and offers to open System Settings.
    /// macOS credits the process responsible for this one, so it must be started by launchd, not from a terminal.
    /// </summary>
    /// <returns>Whether this process was already trusted.</returns>
    bool Prompt();
}

/// <summary><see cref="IAccessibilityTrust"/> through <c>AXIsProcessTrustedWithOptions</c>.</summary>
[SupportedOSPlatform("macos")]
[ExcludeFromCodeCoverage(Justification = "macOS TCC interop; prompting shows a system dialog and no CI job runs macOS, so no test calls it. Checked by hand with `rig runtime doctor` and `rig runtime install`.")]
public sealed unsafe partial class NativeAccessibilityTrust : IAccessibilityTrust
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    /// <inheritdoc/>
    public bool Trusted() => Check(prompt: false);

    /// <inheritdoc/>
    public bool Prompt() => Check(prompt: true);

    // kAXTrustedCheckOptionPrompt and the CFBooleans are pointer-valued globals, so their exports are read through; the
    // dictionary callbacks are structs, passed by the export's own address.
    private static bool Check(bool prompt)
    {
        var foundation = NativeLibrary.Load(CoreFoundation);
        var services = NativeLibrary.Load(ApplicationServices);
        var key = Marshal.ReadIntPtr(NativeLibrary.GetExport(services, "kAXTrustedCheckOptionPrompt"));
        var value = Marshal.ReadIntPtr(NativeLibrary.GetExport(foundation, prompt ? "kCFBooleanTrue" : "kCFBooleanFalse"));
        var keyCallbacks = NativeLibrary.GetExport(foundation, "kCFTypeDictionaryKeyCallBacks");
        var valueCallbacks = NativeLibrary.GetExport(foundation, "kCFTypeDictionaryValueCallBacks");
        var options = CFDictionaryCreate(0, &key, &value, 1, keyCallbacks, valueCallbacks);
        try
        {
            return AXIsProcessTrustedWithOptions(options);
        }
        finally
        {
            if (options != 0)
            {
                CFRelease(options);
            }
        }
    }

    [LibraryImport(CoreFoundation)]
    private static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallBacks, nint valueCallBacks);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);

    [LibraryImport(ApplicationServices)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool AXIsProcessTrustedWithOptions(nint options);
}
