using Avalonia;
using System;

namespace Gamey.App;

public static class Program
{
    /// <summary>The font of macOS itself (San Francisco). Avalonia would take Helvetica: it asks for a default font by its public name, and this one has none.</summary>
    public static AppBuilder WithMacFont(this AppBuilder app) => app.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = ".AppleSystemUIFont" });

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithMacFont()
            .LogToTrace();
}
