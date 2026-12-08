using System.Diagnostics;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Settings;
using Laveyana.Maui.UI.Themes;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Internals;
using Microsoft.Maui.Dispatching;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private const byte StandardToolbarOpacity = 230;
    private const string AppearancePrefix = "lavosc.ui";
    private UiThemeManager? themeManager;
    private UiThemeSettings? pendingAppearance;
    private IDispatcherTimer? appearanceTimer;
    private IDispatcherTimer? appearanceSaveTimer;
    private bool appearanceDirty;

    // MAUI setters (including DataTrigger and VisualState) resolve the same
    // library resource keys as ordinary controls, rather than capturing colors.
    private static DynamicResource ThemeResource(UiColorRole role) =>
        new(UiThemeManager.ColorKey(role));

    private UiThemeSettings LoadAppearance()
    {
        try
        {
            var stored = UiThemePreferences.Load(AppearancePrefix);
            return stored with { FontFamily = "Inter" };
        }
        catch (Exception failure)
        {
            reports.Failure("ui", "theme.load-failed", failure);
            Debug.WriteLine(failure);
            return MauiProgram.InitialTheme;
        }
    }

    private View MakeAppearanceSettings()
    {
        var editor = Ui.Appearance(pendingAppearance ?? themeManager?.Settings ?? MauiProgram.InitialTheme);
        editor.SettingsChanged += (_, settings) =>
        {
            if (closed) return;
            pendingAppearance = settings;
            appearanceDirty = true;
            appearanceTimer ??= MakeAppearanceTimer(TimeSpan.FromMilliseconds(100), ApplyPendingAppearance);
            if (!appearanceTimer.IsRunning) appearanceTimer.Start();
            appearanceSaveTimer ??= MakeAppearanceTimer(TimeSpan.FromMilliseconds(400), SaveAppearance);
            appearanceSaveTimer.Stop();
            appearanceSaveTimer.Start();
        };
        return editor;
    }

    private IDispatcherTimer MakeAppearanceTimer(TimeSpan interval, Action action)
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        return timer;
    }

    private void ApplyPendingAppearance()
    {
        if (pendingAppearance is not { } settings || themeManager is null) return;
        try
        {
            themeManager.Apply(settings);
            pendingAppearance = null;
        }
        catch (Exception failure)
        {
            reports.Failure("ui", "theme.apply-failed", failure);
            Debug.WriteLine(failure);
            if (!closed) notifications?.ShowNotification("Оформление", "Не удалось применить тему.");
        }
    }

    private void SaveAppearance()
    {
        if (!appearanceDirty || themeManager is null) return;
        try
        {
            ApplyPendingAppearance();
            if (pendingAppearance is not null) return;
            UiThemePreferences.Save(themeManager.Settings, AppearancePrefix);
            appearanceDirty = false;
        }
        catch (Exception failure)
        {
            reports.Failure("ui", "theme.save-failed", failure);
            Debug.WriteLine(failure);
            if (!closed) notifications?.ShowNotification("Оформление", "Не удалось сохранить настройки темы.");
        }
    }

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        if (!closed && themeManager is not null && uiWorkspace is not null)
            ApplyAppearanceToWindow(uiWorkspace.Context.Window);
    }

    private void ApplyAppearanceToWindow(Window window)
    {
        if (themeManager is not { } manager) return;
        var theme = manager.Current;
        // The ContentPage is an ancestor of the scoped resource dictionary.
        // Its background must follow the same theme explicitly, including the
        // area outside the workspace (caption inset and fullscreen margins).
        BackgroundColor = theme[UiColorRole.Background];
        // The native theme also governs default controls and flyouts which do not
        // consume MAUI semantic resources. System mode leaves native selection automatic.
        if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native &&
            native.Content is Microsoft.UI.Xaml.FrameworkElement root)
        {
            root.RequestedTheme = manager.Settings.Mode switch
            {
                UiThemeMode.Light => Microsoft.UI.Xaml.ElementTheme.Light,
                UiThemeMode.Dark => Microsoft.UI.Xaml.ElementTheme.Dark,
                _ => Microsoft.UI.Xaml.ElementTheme.Default
            };
            if (root is Microsoft.UI.Xaml.Controls.Panel panel)
            {
                theme[UiColorRole.Background].ToRgb(out byte r, out byte g, out byte b);
                panel.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    global::Windows.UI.Color.FromArgb(255, r, g, b));
            }
        }

        // The library owns the caption and its buttons. A transparent toolbar
        // exposes the opaque black caption in AMOLED, without recoloring cards
        // throughout the app. Restore the normal opacity in other modes.
        if (chromeOptions is not null)
            chromeOptions.ToolbarOpacity = theme.IsAmoled ? (byte)0 : StandardToolbarOpacity;
        chrome?.ApplyTheme(theme);
        ApplyPageTitleTheme();
        gauge.Theme = manager.Current;
        if (gaugeView.Handler is not null) gaugeView.Invalidate();
        Refresh();
    }

    private void FinishAppearance()
    {
        appearanceTimer?.Stop();
        appearanceSaveTimer?.Stop();
        SaveAppearance();
        if (themeManager is not null)
            themeManager.ThemeChanged -= OnAppearanceChanged;
    }
}
