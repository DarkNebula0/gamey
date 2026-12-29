using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Gamey.App.ViewModels;
using Gamey.App.Views;

namespace Gamey.App.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp()
    {
        Controls.Motion.Reduced = true;   // every picture is the same each time
        return AppBuilder.Configure<App>().UseSkia().WithMacFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    /// <summary>Runs on the UI thread of a window system without a screen.</summary>
    public static Task Run(Func<Task> test) => Session.Dispatch(async () => { await test(); return true; }, default);
}
