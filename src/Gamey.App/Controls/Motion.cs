using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Gamey.App.Controls;

/// <summary>Everything that moves asks here first.</summary>
public static class Motion
{
    /// <summary>The user switched on "Reduce motion" in the Mac's accessibility settings: pictures stand still and pages change at once.</summary>
    public static bool Reduced { get; set; } = OperatingSystem.IsMacOS() && AskedForLess();

    private static bool AskedForLess()
    {
        try { return SendBool(Send(Class("NSWorkspace"), Selector("sharedWorkspace")), Selector("accessibilityDisplayShouldReduceMotion")) != 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private const string ObjC = "/usr/lib/libobjc.dylib";
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern nint Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint to, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendBool(nint to, nint selector);

    // ----- curves: 0…1 in, 0…1 out

    /// <summary>How far <paramref name="t"/> is between <paramref name="from"/> and <paramref name="from"/> + <paramref name="length"/>.</summary>
    public static double Part(double t, double from, double length) => Math.Clamp((t - from) / length, 0, 1);
    public static double Smooth(double x) => x * x * (3 - 2 * x);
    public static double Out(double x) => 1 - Math.Pow(1 - x, 3);
    /// <summary>Shoots a little over the end and comes back.</summary>
    public static double Spring(double x) => x <= 0 ? 0 : x >= 1 ? 1 : 1 + 2.4 * Math.Pow(x - 1, 3) + 1.4 * Math.Pow(x - 1, 2);
    public static double Mix(double a, double b, double x) => a + (b - a) * x;
    public static Point Mix(Point a, Point b, double x) => new(Mix(a.X, b.X, x), Mix(a.Y, b.Y, x));
}

/// <summary>A drawing that moves. It only draws itself again while it can be seen and its window is in front.</summary>
public abstract class MotionView : Control
{
    /// <summary>Draws the picture as it is at this second and stops there.</summary>
    public static readonly StyledProperty<double?> HoldProperty = AvaloniaProperty.Register<MotionView, double?>(nameof(Hold));
    public double? Hold { get => GetValue(HoldProperty); set => SetValue(HoldProperty, value); }

    private double _time;
    private TimeSpan? _last;
    private bool _attached, _asked;

    static MotionView() => AffectsRender<MotionView>(HoldProperty);

    /// <summary>Seconds since the picture began.</summary>
    protected double Time => Hold ?? (Motion.Reduced ? Still : _time);
    /// <summary>The second that says the most when nothing may move.</summary>
    protected abstract double Still { get; }
    /// <summary>Pictures a second at most; a fast screen would ask for twice as many as anybody can see.</summary>
    protected virtual int Rate => 60;
    protected bool Moves => Hold is null && !Motion.Reduced;

    protected void Restart() { (_time, _last) = (0, null); InvalidateVisual(); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _attached = true; Ask(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { _attached = false; _last = null; base.OnDetachedFromVisualTree(e); }

    private bool Seen => IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not Window { IsActive: false } and not Window { WindowState: WindowState.Minimized };

    private void Ask()
    {
        if (_asked || !_attached || !Moves || TopLevel.GetTopLevel(this) is not { } top) return;
        _asked = true;
        if (Seen) top.RequestAnimationFrame(Frame);
        else DispatcherTimer.RunOnce(() => { (_asked, _last) = (false, null); Ask(); }, TimeSpan.FromMilliseconds(200));
    }

    private void Frame(TimeSpan now)
    {
        _asked = false;
        if (!_attached) return;
        if (_last is { } before && (now - before).TotalSeconds < 1.0 / Rate - .003) { Ask(); return; }
        if (_last is { } last) { var step = Math.Min((now - last).TotalSeconds, .1); _time += step; OnStep(step); }
        _last = now;
        InvalidateVisual();
        Ask();
    }

    /// <summary>Something besides the time moves on.</summary>
    protected virtual void OnStep(double seconds) { }
}
