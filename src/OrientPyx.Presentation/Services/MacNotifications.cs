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
/// <c>dotnet run</c>. macOS also wants the whole bundle signed under its own id — an ad-hoc signature is enough
/// (<c>build/publish-mac.sh</c>); without one it refuses before asking the judge. A refusal goes to the activity log,
/// nothing is shown and the sound + Dock bounce stay the signal. Everything runs on the UI (main) thread.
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

    // Part of every replaceable id: one left in Notification Centre by the version before an update belongs to another
    // «source», so macOS doesn't remove it but takes a new one with the same id for its update — and shows no banner.
    private static readonly string LaunchId = Guid.NewGuid().ToString("N");

    // The permission requests macOS has not answered yet — every answer is for the whole app, so it settles them all.
    private static readonly Lock AskGate = new();
    private static readonly List<TaskCompletionSource<bool>> Asking = [];
    private static bool _requested;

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

    /// <summary>The page of System Settings with this app's notification switches.</summary>
    public static Uri SettingsPage
    {
        get
        {
            var id = IsSupported ? Send(Send(Class("NSBundle"), Sel("mainBundle")), Sel("bundleIdentifier")) : IntPtr.Zero;
            var name = id == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(id, Sel("UTF8String")));
            return new Uri("x-apple.systempreferences:com.apple.Notifications-Settings.extension" + (name is null ? "" : "?id=" + name));
        }
    }

    /// <summary>
    /// Once per launch (later calls only replace <paramref name="onClick"/>): the delegate and the permission request —
    /// macOS asks the judge the first time; a «no» there (or in System Settings → Notifications) silences them.
    /// <paramref name="onRefused"/> gets the system's reason when notifications are not allowed — on any thread.
    /// </summary>
    public static void Initialize(Action onClick, Action<string> onRefused)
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

        _authorizationInvoke = (_, granted, error) =>
        {
            if (granted == 0)
                onRefused(Describe(error));
            TaskCompletionSource<bool>[] waiting;
            lock (AskGate)
            {
                waiting = [.. Asking];
                Asking.Clear();
                _requested = false;
            }
            foreach (var ask in waiting)
                ask.TrySetResult(granted != 0);
        };
        _authorizationBlock = GlobalBlock(Marshal.GetFunctionPointerForDelegate(_authorizationInvoke));
        _center = center;
        RequestAuthorization();
    }

    /// <summary>
    /// Whether macOS lets the app show notifications (after <see cref="Initialize"/>). While the judge has not decided, macOS
    /// asks and the task waits for the answer; once decided it answers at once and never asks again — a «no» is changed only
    /// on <see cref="SettingsPage"/>.
    /// </summary>
    public static Task<bool> AskAsync()
    {
        if (_center == IntPtr.Zero)
            return Task.FromResult(false);

        var ask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (AskGate)
            Asking.Add(ask);
        RequestAuthorization();
        return ask.Task;
    }

    // One request at a time, so macOS never has two questions on the screen.
    private static void RequestAuthorization()
    {
        lock (AskGate)
        {
            if (_requested)
                return;
            _requested = true;
        }

        SendOptionsBlock(_center, Sel("requestAuthorizationWithOptions:completionHandler:"), AuthorizationAlert, _authorizationBlock);
    }

    /// <summary>
    /// Shows a notification. <paramref name="replaceId"/> set ⇒ it replaces the previous one of this launch with that id (still
    /// shown or in Notification Centre); <paramref name="timeSensitive"/> lets it through a Focus that allows time-sensitive ones.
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

            var id = NsString(replaceId is null ? Guid.NewGuid().ToString("N") : $"{replaceId}-{LaunchId}");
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

    // An NSError as text («Error Domain=UNErrorDomain Code=1 …»).
    private static string Describe(IntPtr error)
    {
        var text = error == IntPtr.Zero ? IntPtr.Zero : Send(Send(error, Sel("description")), Sel("UTF8String"));
        return Marshal.PtrToStringUTF8(text) ?? "no reason given";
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
