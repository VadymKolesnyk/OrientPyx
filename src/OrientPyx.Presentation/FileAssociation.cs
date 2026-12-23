using System.Runtime.InteropServices;
using Microsoft.Win32;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation;

/// <summary>
/// Associates competition archives (<c>.opyx</c>) with the installed app, so double-clicking one in Explorer
/// launches OrientPyx and starts importing it. Per-user (HKCU\Software\Classes — no admin rights needed) and
/// Windows-only; every call is best-effort and never throws. On macOS the association is declared statically in
/// the bundle's <c>Info.plist</c> (<c>build/mac/Info.plist</c>, CFBundleDocumentTypes) and Finder hands the file
/// over as a file activation (see <c>App.OnFrameworkInitializationCompleted</c>), not as an argument.
/// </summary>
internal static class FileAssociation
{
    private const string ProgId = "OrientPyx.Archive";
    private static string ExtensionKey => $@"Software\Classes\.{EventArchiveConstants.Extension}";
    private const string ProgIdKey = @"Software\Classes\" + ProgId;

    /// <summary>Points <c>.opyx</c> at <paramref name="exePath"/>. Idempotent. A launch calls it only when
    /// <see cref="Services.ArchiveAssociation.ClaimsOnLaunch"/> agrees; the install and the settings button always do.</summary>
    public static void Register(string? exePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(exePath))
            return;

        try
        {
            using (var ext = Registry.CurrentUser.CreateSubKey(ExtensionKey))
                ext.SetValue(string.Empty, ProgId);

            using (var progId = Registry.CurrentUser.CreateSubKey(ProgIdKey))
            {
                progId.SetValue(string.Empty, "OrientPyx");
                using (var icon = progId.CreateSubKey("DefaultIcon"))
                    icon.SetValue(string.Empty, $"\"{exePath}\",0");
                using (var command = progId.CreateSubKey(@"shell\open\command"))
                    command.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
            }

            NotifyShell();
        }
        catch
        {
            // Best-effort: the app works without the association.
        }
    }

    /// <summary>Removes the association (on uninstall).</summary>
    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            // Only drop the extension's default if it still points at us — another app may have taken it over.
            using (var ext = Registry.CurrentUser.OpenSubKey(ExtensionKey, writable: true))
            {
                if (ext?.GetValue(string.Empty) as string == ProgId)
                    ext.DeleteValue(string.Empty, throwOnMissingValue: false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(ProgIdKey, throwOnMissingSubKey: false);
            NotifyShell();
        }
        catch
        {
            // Best-effort.
        }
    }

    /// <summary>The competition archive the app was launched to open (a double-clicked <c>.opyx</c>), if any.</summary>
    public static string? FindArchiveArgument(string[] args) => args.FirstOrDefault(IsArchivePath);

    /// <summary>True for an existing local file with the <c>.opyx</c> extension.</summary>
    public static bool IsArchivePath(string? path) =>
        !string.IsNullOrEmpty(path)
        && string.Equals(Path.GetExtension(path), $".{EventArchiveConstants.Extension}", StringComparison.OrdinalIgnoreCase)
        && File.Exists(path);

    /// <summary>The program Explorer opens <c>.opyx</c> with now (the user's own «Open with» choice included); null = none.</summary>
    public static string? CurrentHandler()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        const int ignoreUnknown = 0x400;   // ASSOCF_INIT_IGNOREUNKNOWN: not the «how do you want to open this» picker
        const int executable = 2;          // ASSOCSTR_EXECUTABLE
        var buffer = new char[2048];
        var length = (uint)buffer.Length;
        return AssocQueryString(ignoreUnknown, executable, $".{EventArchiveConstants.Extension}", "open", buffer, ref length) == 0
            ? new string(buffer, 0, (int)Math.Max(0, (long)length - 1))
            : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, [Out] char[] buffer, ref uint length);

    // Tells Explorer the association changed, so the new icon/handler shows without a re-login.
    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
