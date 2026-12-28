using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OrthoStreamXP;

[SupportedOSPlatform("macos")]
internal sealed partial class MacOsWindowFocus(MacOsDesktop desktop) : IWindowFocus
{
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private static readonly Lazy<nint> Framework = new(() => NativeLibrary.TryLoad(AppKit, out nint handle) ? handle : 0);

    private static class Selectors
    {
        internal static readonly nint SharedWorkspace = ObjCRuntime.Selector("sharedWorkspace");
        internal static readonly nint FrontmostApplication = ObjCRuntime.Selector("frontmostApplication");
        internal static readonly nint ProcessIdentifier = ObjCRuntime.Selector("processIdentifier");
        internal static readonly nint ApplicationForPid = ObjCRuntime.Selector("runningApplicationWithProcessIdentifier:");
        internal static readonly nint FinishedLaunching = ObjCRuntime.Selector("isFinishedLaunching");
        internal static readonly nint Terminated = ObjCRuntime.Selector("isTerminated");
        internal static readonly nint ActivateWithOptions = ObjCRuntime.Selector("activateWithOptions:");
    }

    public FocusState Observe()
    {
        if (desktop.VerifiedProcesses() is not { } running) return default;
        int? target = desktop.Target.Choose(running);
        if (running.Count != 0 && target is null) return default;
        return WithAppKit(() =>
        {
            int? front = Front();
            if (target is { } id && ApplicationReady(id) == 0)
                return new FocusState(null, front);
            return new FocusState(target, front);
        });
    }

    public bool Activate(int processId) => WithAppKit(() =>
    {
        if (Front() != Environment.ProcessId) return false;
        nint app = ApplicationReady(processId);
        return ObjCRuntime.Supports(app, Selectors.ActivateWithOptions)
            && ObjCRuntime.Activate(app, Selectors.ActivateWithOptions, 0) != 0;
    });

    private static T WithAppKit<T>(Func<T> call) where T : struct
    {
        // The UI calls synchronously on its dispatcher. No borrowed objects cross this pool or thread.
        if (IsMainThread() == 0 || Framework.Value == 0) return default;
        nint pool = ObjCRuntime.PushPool();
        try
        {
            return call();
        }
        finally
        {
            ObjCRuntime.PopPool(pool);
        }
    }

    private static nint Object(nint receiver, nint selector) =>
        ObjCRuntime.Supports(receiver, selector) ? ObjCRuntime.ObjectResult(receiver, selector) : 0;

    private static int? Front()
    {
        nint workspace = Object(ObjCRuntime.GetClass("NSWorkspace"), Selectors.SharedWorkspace);
        nint front = Object(workspace, Selectors.FrontmostApplication);
        int pid = ObjCRuntime.Supports(front, Selectors.ProcessIdentifier)
            ? ObjCRuntime.Pid(front, Selectors.ProcessIdentifier) : 0;
        return pid > 0 ? pid : null;
    }

    private static nint ApplicationReady(int pid)
    {
        nint cls = ObjCRuntime.GetClass("NSRunningApplication");
        if (!ObjCRuntime.Supports(cls, Selectors.ApplicationForPid)) return 0;
        nint app = ObjCRuntime.ObjectForPid(cls, Selectors.ApplicationForPid, pid);
        return ObjCRuntime.Supports(app, Selectors.FinishedLaunching)
            && ObjCRuntime.Supports(app, Selectors.Terminated)
            && ObjCRuntime.Flag(app, Selectors.FinishedLaunching) != 0
            && ObjCRuntime.Flag(app, Selectors.Terminated) == 0 ? app : 0;
    }

    [LibraryImport(DarwinNative.Lib, EntryPoint = "pthread_main_np")]
    private static partial int IsMainThread();
}
