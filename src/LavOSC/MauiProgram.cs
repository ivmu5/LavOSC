using Laveyana.Maui.UI;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windows.Windowing;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.LifecycleEvents;

namespace Laveyana.LavOSC;

public static class MauiProgram
{
    internal static UiThemeSettings InitialTheme { get; } = new()
    {
        Mode = UiThemeMode.Dark, Preset = UiPalettePreset.Laveyana, FontFamily = "Inter"
    };

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<LavOscApplication>()
            .UseLaveyanaMauiUi(InitialTheme)
            .ConfigureFonts(fonts => fonts.AddFont("InterVariable.ttf", "Inter"))
            .ConfigureLifecycleEvents(events => events.AddWindows(windows => windows
                .OnPlatformWindowSubclassed((window, _) => UiWindowsChrome.Prepare(window))
                .OnWindowCreated(window =>
                {
                    string iconPath = Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon", "lavosc.ico");
                    if (File.Exists(iconPath))
                        window.AppWindow.SetIcon(iconPath);
                })));
        builder.Services.AddLaveyanaUiCore();
        return builder.Build();
    }
}
