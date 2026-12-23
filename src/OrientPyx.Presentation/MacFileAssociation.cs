using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OrientPyx.Presentation;

/// <summary>
/// macOS side of the <c>.opyx</c> association: the type is declared in the bundle's <c>Info.plist</c>; here Launch Services is
/// asked which program opens it and told to use this bundle (a portable copy it has not seen yet, or after the user or
/// another copy took the type over).
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacFileAssociation
{
    // Both as in build/mac/Info.plist.
    internal const string BundleId = "com.orientpyx.OrientPyx";
    internal const string ContentType = "com.orientpyx.opyx";

    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint AllRoles = 0xFFFFFFFF;
    private const uint Utf8 = 0x08000100;

    /// <summary>The path of the program that opens archives now; null = none.</summary>
    public static string? CurrentHandler()
    {
        var type = CFStringCreateWithCString(IntPtr.Zero, ContentType, Utf8);
        if (type == IntPtr.Zero)
            return null;
        var url = IntPtr.Zero;
        try
        {
            url = LSCopyDefaultApplicationURLForContentType(type, AllRoles, IntPtr.Zero);
            if (url == IntPtr.Zero)
                return null;
            var buffer = new byte[4096];
            if (!CFURLGetFileSystemRepresentation(url, true, buffer, buffer.Length))
                return null;
            return Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
        }
        finally
        {
            if (url != IntPtr.Zero)
                CFRelease(url);
            CFRelease(type);
        }
    }

    /// <summary>Registers the bundle and makes it the default for archives. Best-effort: the caller checks the outcome.</summary>
    public static void Register(string bundlePath)
    {
        var path = Encoding.UTF8.GetBytes(bundlePath);
        var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, path, path.Length, true);
        if (url != IntPtr.Zero)
        {
            _ = LSRegisterURL(url, true);
            CFRelease(url);
        }

        var type = CFStringCreateWithCString(IntPtr.Zero, ContentType, Utf8);
        var bundle = CFStringCreateWithCString(IntPtr.Zero, BundleId, Utf8);
        if (type != IntPtr.Zero && bundle != IntPtr.Zero)
            _ = LSSetDefaultRoleHandlerForContentType(type, AllRoles, bundle);
        if (type != IntPtr.Zero)
            CFRelease(type);
        if (bundle != IntPtr.Zero)
            CFRelease(bundle);
    }

    [DllImport(CoreServices)]
    private static extern IntPtr LSCopyDefaultApplicationURLForContentType(IntPtr contentType, uint roles, IntPtr error);

    [DllImport(CoreServices)]
    private static extern int LSRegisterURL(IntPtr url, [MarshalAs(UnmanagedType.U1)] bool update);

    [DllImport(CoreServices)]
    private static extern int LSSetDefaultRoleHandlerForContentType(IntPtr contentType, uint roles, IntPtr bundleId);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFURLCreateFromFileSystemRepresentation(
        IntPtr allocator, byte[] path, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFURLGetFileSystemRepresentation(
        IntPtr url, [MarshalAs(UnmanagedType.U1)] bool resolveAgainstBase, [Out] byte[] buffer, nint length);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr reference);
}
