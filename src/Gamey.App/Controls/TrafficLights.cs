using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Gamey.App.Controls;

/// <summary>
/// Puts the Mac's red, yellow and green buttons inside the side bar. macOS places them for a normal title bar and has no
/// setting for that, so the strip they live in is made taller; macOS undoes it when the window changes, so call it again then.
/// </summary>
public static class TrafficLights
{
    private const string ObjC = "/usr/lib/libobjc.dylib";

    /// <param name="x">The middle of the red button, from the window's left edge.</param>
    /// <param name="y">The middle of the buttons, from the window's top edge.</param>
    public static void Place(Window window, double x, double y)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return;
        if (window.WindowState == WindowState.FullScreen || window.TryGetPlatformHandle() is not { HandleDescriptor: "NSWindow", Handle: not 0 and var ns }) return;
        var buttons = Enumerable.Range(0, 3).Select(i => Send(ns, "standardWindowButton:", i)).ToArray();
        if (buttons.Contains(0)) return;
        var strip = Send(Send(buttons[0], "superview"), "superview");
        if (strip == 0) return;

        var height = Frame(ns).Height;
        var (first, second) = (Frame(buttons[0]), Frame(buttons[1]));
        var step = second.X - first.X;
        var tall = y * 2;
        SetFrame(strip, new Rect(0, height - tall, Frame(ns).Width, tall));
        for (var i = 0; i < 3; i++) SetOrigin(buttons[i], new Point(x - first.Width / 2 + i * step, (tall - first.Height) / 2));
    }

    private static nint Send(nint to, string message, nint argument = 0) => to == 0 ? 0 : SendRaw(to, Selector(message), argument);
    private static Rect Frame(nint view) => RectOf(view, Selector("frame"));
    private static void SetFrame(nint view, Rect frame) => SendRect(view, Selector("setFrame:"), frame);
    private static void SetOrigin(nint view, Point at) => SendPoint(view, Selector("setFrameOrigin:"), at);

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Rect(double X, double Y, double Width, double Height);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(double X, double Y);

    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendRaw(nint to, nint selector, nint argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Rect RectOf(nint to, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendRect(nint to, nint selector, Rect frame);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendPoint(nint to, nint selector, Point at);
}
