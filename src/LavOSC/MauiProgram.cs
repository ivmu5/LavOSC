using Laveyana.Maui.UI;
using Laveyana.LavOSC.Diagnostics;
using Microsoft.Maui.Storage;
using Microsoft.Extensions.DependencyInjection;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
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
        builder.Services.AddLaveyanaDiagnosticBuffer(OscDiagnosticJournal.Capacity,
            enabled: Preferences.Default.Get("DiagnosticsEnabled", true));
        builder.Services.AddSingleton(provider => new OscDiagnosticJournal(
            provider.GetRequiredService<UiDiagnosticBuffer>(), provider.GetRequiredService<UiDiagnostics>(),
            Path.Combine(FileSystem.AppDataDirectory, "diagnostic-events-v1")));
        builder.Services.AddLaveyanaResources(new UiResourceProfile(
            new UiResourceAmounts(Math.Max(1, Environment.ProcessorCount - 1), 2, 1),
            groups: [new UiResourceGroup(OscReceiverPage.VJoyWork, new UiResourceAmounts(1, 1, 1))]));
        builder.Services.AddLaveyanaJobs(capacity: 32);
        return builder.Build();
    }
}
