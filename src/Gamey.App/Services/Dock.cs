using System.Runtime.InteropServices;

namespace Gamey.App.Services;

/// <summary>Lets the icon in the Dock jump once when something long is done. macOS ignores it while the app is in front.</summary>
public static class Dock
{
    private const string ObjC = "/usr/lib/libobjc.dylib";
    private const nint Informational = 10;   // NSInformationalRequest

    public static void Jump()
    {
        if (!OperatingSystem.IsMacOS() || Avalonia.Application.Current?.ApplicationLifetime is null) return;   // no Dock icon in tests
        var app = Send(Class("NSApplication"), Selector("sharedApplication"), 0);
        if (app != 0) Send(app, Selector("requestUserAttention:"), Informational);
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern nint Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint to, nint selector, nint argument);
}
