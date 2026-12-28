using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal static partial class ObjCRuntime
{
    private const string Metal = "/System/Library/Frameworks/Metal.framework/Metal";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    internal static bool Supports(nint receiver, nint selector) => receiver != 0 && selector != 0
        && Responds(receiver, Selectors.RespondsToSelector, selector) != 0;

    private static class Selectors
    {
        internal static readonly nint RespondsToSelector = Selector("respondsToSelector:");
    }

    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetClass(string name);
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Selector(string name);
    [LibraryImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")]
    internal static partial nint PushPool();
    [LibraryImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")]
    internal static partial void PopPool(nint pool);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint ObjectResult(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint ObjectForPid(nint receiver, nint selector, int pid);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial int Pid(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial byte Flag(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial byte Responds(nint receiver, nint selector, nint candidate);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial byte Activate(nint receiver, nint selector, nuint options);

    [LibraryImport(ObjC, EntryPoint = "objc_release")]
    internal static partial void Release(nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial ulong Bytes(nint receiver, nint selector);
    [LibraryImport(Metal, EntryPoint = "MTLCreateSystemDefaultDevice")]
    internal static partial nint CreateDefaultMetalDevice();
}
