using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// macOS notifications for the finish alerts — the counterpart of <see cref="WindowsToasts"/>: UserNotifications.framework
/// (<c>UNUserNotificationCenter</c>) called through the Objective-C runtime, the same way <c>DesktopAlerts</c> bounces the
/// Dock icon, so no binding package is needed. Silent (our own sounds play), «collect-chip» replaces the previous one,
/// an unknown chip is «time sensitive» (macOS 12+). A delegate class built at run time shows the banner even while the
/// app is in front (the example button) and brings the window forward on a click.
///
/// Works only in an app bundle (<c>OrientPyx.app</c> — the installed build): without a bundle identifier the notification
/// center raises an Objective-C exception that would kill the process, so <see cref="IsSupported"/> is false for
/// <c>dotnet run</c>. Whether macOS shows notifications of an app signed only ad hoc (no Developer ID) is up to the
/// system; if it refuses, nothing is shown and the sound + Dock bounce stay the signal. Everything runs on the UI
/// (main) thread.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacNotifications
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string Framework = "/System/Library/Frameworks/UserNotifications.framework/UserNotifications";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    private const nuint AuthorizationAlert = 1 << 2;               // UNAuthorizationOptionAlert
    private const nuint PresentList = 1 << 3;                      // UNNotificationPresentationOptionList
    private const nuint PresentBanner = 1 << 4;                    // UNNotificationPresentationOptionBanner
    private const nuint InterruptionTimeSensitive = 2;             // UNNotificationInterruptionLevelTimeSensitive
    private const int BlockIsGlobal = 1 << 28;

    private static readonly Lazy<bool> Supported = new(Probe);

    // Kept alive for the process: the runtime holds raw pointers to these.
    private static DelegateMethod? _willPresent;
    private static DelegateMethod? _didReceive;
    private static AuthorizationInvoke? _authorizationInvoke;
    private static IntPtr _authorizationBlock;
    private static IntPtr _delegate;
    private static IntPtr _center;
    private static Action? _onClick;

    /// <summary>macOS 11+ running from an app bundle with UserNotifications available.</summary>
    public static bool IsSupported => OperatingSystem.IsMacOSVersionAtLeast(11) && Supported.Value;

    /// <summary>
    /// Once per launch (later calls only replace <paramref name="onClick"/>): the delegate and the permission request —
    /// macOS asks the judge the first time; a «no» there (or in System Settings → Notifications) silences them.
    /// </summary>
    public static void Initialize(Action onClick)
    {
        _onClick = onClick;
        if (_center != IntPtr.Zero || !IsSupported)
            return;

        var center = Send(Class("UNUserNotificationCenter"), Sel("currentNotificationCenter"));
        if (center == IntPtr.Zero)
            return;

        _delegate = CreateDelegate();
        if (_delegate != IntPtr.Zero)
            Send(center, Sel("setDelegate:"), _delegate);

        _authorizationBlock = GlobalBlock(Marshal.GetFunctionPointerForDelegate(_authorizationInvoke = (_, _, _) => { }));
        SendOptionsBlock(center, Sel("requestAuthorizationWithOptions:completionHandler:"), AuthorizationAlert, _authorizationBlock);
        _center = center;
    }

    /// <summary>
    /// Shows a notification. <paramref name="replaceId"/> set ⇒ it replaces the previous one with that id (still shown or
    /// in Notification Centre); <paramref name="timeSensitive"/> lets it through a Focus that allows time-sensitive ones.
    /// </summary>
    public static void Show(string title, string body, string? replaceId, bool timeSensitive)
    {
        if (_center == IntPtr.Zero)
            return;

        var content = Send(Send(Class("UNMutableNotificationContent"), Sel("alloc")), Sel("init"));
        if (content == IntPtr.Zero)
            return;
        try
        {
            Send(content, Sel("setTitle:"), NsString(title));
            Send(content, Sel("setBody:"), NsString(body));
            Send(content, Sel("setThreadIdentifier:"), NsString("finish"));
            if (timeSensitive && OperatingSystem.IsMacOSVersionAtLeast(12))
                SendOptions(content, Sel("setInterruptionLevel:"), InterruptionTimeSensitive);

            var id = NsString(replaceId ?? Guid.NewGuid().ToString("N"));
            var request = Send(Class("UNNotificationRequest"), Sel("requestWithIdentifier:content:trigger:"), id, content, IntPtr.Zero);
            if (request != IntPtr.Zero)
                Send(_center, Sel("addNotificationRequest:withCompletionHandler:"), request, IntPtr.Zero);
        }
        finally
        {
            Send(content, Sel("release"));
        }
    }

    private static bool Probe()
    {
        try
        {
            if (!NativeLibrary.TryLoad(Framework, out _))
                return false;
            var bundle = Send(Class("NSBundle"), Sel("mainBundle"));
            return bundle != IntPtr.Zero
                   && Send(bundle, Sel("bundleIdentifier")) != IntPtr.Zero
                   && Class("UNUserNotificationCenter") != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    // An NSObject subclass implementing UNUserNotificationCenterDelegate's two methods.
    private static IntPtr CreateDelegate()
    {
        var cls = objc_allocateClassPair(Class("NSObject"), "OrientPyxNotificationDelegate", 0);
        if (cls == IntPtr.Zero)
            cls = Class("OrientPyxNotificationDelegate"); // already registered (a second Initialize in one process)
        else
        {
            _willPresent = WillPresent;
            _didReceive = DidReceive;
            class_addMethod(cls, Sel("userNotificationCenter:willPresentNotification:withCompletionHandler:"),
                Marshal.GetFunctionPointerForDelegate(_willPresent), "v@:@@@?");
            class_addMethod(cls, Sel("userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:"),
                Marshal.GetFunctionPointerForDelegate(_didReceive), "v@:@@@?");
            var protocol = objc_getProtocol("UNUserNotificationCenterDelegate");
            if (protocol != IntPtr.Zero)
                class_addProtocol(cls, protocol);
            objc_registerClassPair(cls);
        }
        return cls == IntPtr.Zero ? IntPtr.Zero : Send(Send(cls, Sel("alloc")), Sel("init"));
    }

    // In front: show the banner anyway (the example button runs while the window is active).
    private static void WillPresent(IntPtr self, IntPtr cmd, IntPtr center, IntPtr notification, IntPtr completion) =>
        Marshal.GetDelegateForFunctionPointer<PresentationInvoke>(BlockInvoke(completion))(completion, PresentBanner | PresentList);

    // A click (macOS has already brought the app forward): restore the window.
    private static void DidReceive(IntPtr self, IntPtr cmd, IntPtr center, IntPtr response, IntPtr completion)
    {
        try
        {
            _onClick?.Invoke();
        }
        finally
        {
            Marshal.GetDelegateForFunctionPointer<VoidInvoke>(BlockInvoke(completion))(completion);
        }
    }

    // Block layout (clang ABI): isa, flags, reserved, invoke, descriptor — invoke at offset 16 on 64-bit.
    private static IntPtr BlockInvoke(IntPtr block) => Marshal.ReadIntPtr(block, 16);

    // A global block (no captures, never copied) calling invoke; lives for the process.
    private static IntPtr GlobalBlock(IntPtr invoke)
    {
        var descriptor = Marshal.AllocHGlobal(16);
        Marshal.WriteInt64(descriptor, 0, 0);
        Marshal.WriteInt64(descriptor, 8, 32);

        var block = Marshal.AllocHGlobal(32);
        Marshal.WriteIntPtr(block, 0, NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "_NSConcreteGlobalBlock"));
        Marshal.WriteInt32(block, 8, BlockIsGlobal);
        Marshal.WriteInt32(block, 12, 0);
        Marshal.WriteIntPtr(block, 16, invoke);
        Marshal.WriteIntPtr(block, 24, descriptor);
        return block;
    }

    private static IntPtr NsString(string value) => SendUtf8(Class("NSString"), Sel("stringWithUTF8String:"), value);

    private static IntPtr Class(string name) => objc_getClass(name);

    private static IntPtr Sel(string name) => sel_registerName(name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DelegateMethod(IntPtr self, IntPtr cmd, IntPtr center, IntPtr argument, IntPtr completion);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PresentationInvoke(IntPtr block, nuint options);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidInvoke(IntPtr block);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AuthorizationInvoke(IntPtr block, byte granted, IntPtr error);

    [DllImport(ObjC)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjC)]
    private static extern IntPtr objc_getProtocol(string name);

    [DllImport(ObjC)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjC)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, nint extraBytes);

    [DllImport(ObjC)]
    private static extern void objc_registerClassPair(IntPtr cls);

    [DllImport(ObjC)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool class_addMethod(IntPtr cls, IntPtr selector, IntPtr implementation, string types);

    [DllImport(ObjC)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool class_addProtocol(IntPtr cls, IntPtr protocol);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b, IntPtr c);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendOptions(IntPtr receiver, IntPtr selector, nuint value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendOptionsBlock(IntPtr receiver, IntPtr selector, nuint options, IntPtr block);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendUtf8(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
}
