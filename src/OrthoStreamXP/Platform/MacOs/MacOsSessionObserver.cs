using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

/// <summary>Listens for logout, restart and shutdown independently of Avalonia's app delegate.</summary>
[SupportedOSPlatform("macos")]
internal sealed partial class MacOsSessionObserver : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static Func<Task>? _endSession;
    private readonly nint _center;
    private nint _observer;

    public unsafe MacOsSessionObserver(Func<Task> endSession)
    {
        nint workspace = Send(GetClass("NSWorkspace"), Selector("sharedWorkspace"));
        _center = Send(workspace, Selector("notificationCenter"));
        if (_center == 0) throw new InvalidOperationException("The macOS workspace notification center is unavailable.");
        nint observerClass = AllocateClass(GetClass("NSObject"), "OrthoStreamXPSessionObserver", 0);
        if (observerClass == 0 || !AddMethod(observerClass, Selector("systemWillPowerOff:"), (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnPowerOff, "v@:@"))
            throw new InvalidOperationException("The macOS session observer could not be registered.");
        RegisterClass(observerClass);
        _observer = Send(Send(observerClass, Selector("alloc")), Selector("init"));
        nint name = SendString(GetClass("NSString"), Selector("stringWithUTF8String:"), "NSWorkspaceWillPowerOffNotification");
        Volatile.Write(ref _endSession, endSession);
        AddObserver(_center, Selector("addObserver:selector:name:object:"), _observer, Selector("systemWillPowerOff:"), name, 0);
    }

    [UnmanagedCallersOnly]
    private static void OnPowerOff(nint self, nint command, nint notification)
    {
        try
        {
            if (Volatile.Read(ref _endSession)?.Invoke() is { } ending && !ending.Wait(TimeSpan.FromSeconds(4)))
                Log.Warning("macOS session end exceeded the mount detachment deadline");
        }
        catch (Exception ex) { Log.Error("macOS shutdown notification failed", ex); }
    }

    public void Dispose()
    {
        if (_observer == 0) return;
        _ = SendPointer(_center, Selector("removeObserver:"), _observer);
        _ = Send(_observer, Selector("release"));
        _observer = 0;
        Volatile.Write(ref _endSession, null);
    }

    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Selector(string name);
    [LibraryImport(ObjC, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint AllocateClass(nint parent, string name, nuint extraBytes);
    [LibraryImport(ObjC, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool AddMethod(nint observerClass, nint selector, nint method, string types);
    [LibraryImport(ObjC, EntryPoint = "objc_registerClassPair")]
    private static partial void RegisterClass(nint observerClass);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint SendPointer(nint receiver, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendString(nint receiver, nint selector, string text);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void AddObserver(nint receiver, nint selector, nint observer, nint action, nint name, nint sender);
}
