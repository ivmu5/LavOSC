using System.Diagnostics;
using Laveyana.Maui.UI.Animation;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Dispatching;
using Laveyana.Maui.UI.Input;
using Laveyana.Maui.UI.Navigation;
using Laveyana.Maui.UI.Notifications;
using Laveyana.Maui.UI.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windowing;
using Laveyana.Maui.UI.Windows.Display;
using Laveyana.Maui.UI.Windows.Input;
using Laveyana.Maui.UI.Windows.Windowing;
using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private static readonly UiPageKey<PageRoute> PageKey = new("lavosc.section");
    private UiWorkspaceWindow? uiWorkspace;
    private UiNavigationService? navigation;
    private UiNotificationHost? notifications;
    private UiWindowsChrome? chrome;
    private UiChromeOptions? chromeOptions;
    private UiWindowsInputAdapter? nativeInput;
    private UiPageLifecyclePresenter? pageLifecycle;
    private bool shutdownStarted;
    private long presentedRevision = -1;
    private readonly Label fallbackTitle = Heading("", 16);

    internal void AttachWorkspace(Window window, UiScope applicationScope)
    {
        var outlet = new ContentView();
        var header = MakeFallbackHeader();
        var dispatcher = new MauiUiDispatcher(window.Dispatcher);
        var definition = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Header, _ => header)
            .View(UiWorkspaceSlots.Content, _ => outlet)
            .View(UiWorkspaceSlots.Navigation, _ => leftRail)
            .View(UiWorkspaceSlots.Actions, _ => rightRail)
            .FiveZoneFallback("lavosc", new UiFiveZoneWorkspaceOptions
            {
                ContentWidth = OscWorkspaceDimensions.Center, MinimumRailWidth = OscWorkspaceDimensions.MinimumRail,
                MaximumRailWidth = OscWorkspaceDimensions.MaximumRail,
                AuxiliaryWidth = OscWorkspaceDimensions.Auxiliary, Gap = OscWorkspaceDimensions.Gap,
                OverlayAuxiliaryWhenCompact = true
            })
            .Build();
        var workspace = new UiWorkspaceFactory(definition)
            .AttachOwned(window, applicationScope.CreateChild(UiScopeKind.Window), dispatcher);
        uiWorkspace = workspace;
        var theme = themeManager = workspace.UseTheme(LoadAppearance());
        workspace.Root.SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Background));
        theme.ThemeChanged += OnAppearanceChanged;
        ApplyAppearanceToWindow(window);
        var animations = workspace.UseAnimations(UiWindowsFrameLoop.Start);
        settingsPanel.UseAnimations(animations);
        animations.SetReducedMotion(!UiWindowsFrameLoop.SystemAnimationsEnabled);
        var input = new UiInputRouter(dispatcher);
        // Each section has one window-owned view; item routes carry stable keys.
        // Each page scope owns its visual subscription, not shared OSC state.
        var definitions = Enum.GetValues<WorkspaceSection>().ToDictionary(section => section, section =>
            new UiPageDefinition(page =>
            {
                int fps = section switch
                {
                    WorkspaceSection.Clients or WorkspaceSection.ClientDetails => 2,
                    WorkspaceSection.Modules => 4,
                    WorkspaceSection.Settings => 4,
                    _ => 20
                };
                page.TrackVisual(animations.TrackFrames(_ =>
                {
                    if (!closed && ReferenceEquals(activeSection, workspacePages[(int)section]))
                        Refresh();
                }, framesPerSecond: fps, visible: false));
                return new UiNavigationView(workspacePages[(int)section]);
            })
            {
                OwnsView = false,
                BindsViewModel = false,
                Retention = new()
                {
                    State = UiPageRetention.Transient,
                    ViewModel = UiPageRetention.Transient,
                    View = UiPageRetention.Transient
                }
            });
        var presenter = new UiPageLifecyclePresenter(workspace, outlet, dispatcher,
            address => definitions[address.Get(PageKey).Section], visibility: animations.Visibility);
        pageLifecycle = presenter;
        var home = PageKey.At(new PageRoute(WorkspaceSection.Dashboard));
        var service = workspace.UseNavigation(new UiNavigationScope(presenter,
            new() { StartPage = home, HomePage = home, Mode = UiNavigationMode.History,
                Reuse = UiNavigationReuse.SingleInScope }), input);
        navigation = service;
        railOverlayHost = workspace.UseOverlays();
        workspace.LayoutChanged += OnWorkspaceLayoutChanged;
        notifications = workspace.UseNotifications();
        vJoyJobs = applicationScope.Services.GetRequiredService<UiJobScheduler>().CreateGroup(VJoyWork);
        jobCards = notifications.ObserveJobs(new()
        {
            MaximumActive = 4,
            Pause = "Приостановить", Resume = "Продолжить",
            Cancel = "Отменить", Cancelling = "Отмена…",
            StatusText = status => status switch
            {
                UiJobStatus.Queued => "В очереди",
                UiJobStatus.WaitingForDependencies => "Ожидание зависимостей",
                UiJobStatus.WaitingForResources => "Ожидание ресурсов",
                UiJobStatus.Running => "Выполняется",
                UiJobStatus.Paused => "Приостановлено",
                UiJobStatus.Waiting => "Ожидание",
                UiJobStatus.WaitingForRetry => "Ожидание повтора",
                UiJobStatus.Succeeded => "Завершено",
                UiJobStatus.Failed => "Ошибка",
                UiJobStatus.Cancelled => "Отменено",
                _ => status.ToString()
            }
        });
        service.Root.Changed += (_, snapshot) =>
        {
            if (Dispatcher.IsDispatchRequired)
                Dispatcher.Dispatch(() => PresentCommitted(snapshot));
            else
                PresentCommitted(snapshot);
        };

        window.Created += async (_, _) =>
        {
            try
            {
                var options = chromeOptions = new UiChromeOptions
                {
                    Title = "LavOSC",
                    LogoUri = new Uri("ms-appx:///lavosc.png"),
                    LogoWidth = 38, LogoHeight = 38, CaptionOpacity = 255, InputRouter = input,
                    Background = theme.Current[UiColorRole.Background],
                    Surface = theme.Current[UiColorRole.Card], Text = theme.Current[UiColorRole.Text],
                    Accent = theme.Current[UiColorRole.Accent], Border = theme.Current[UiColorRole.Border],
                    ToolbarOpacity = theme.Current.IsAmoled ? (byte)0 : StandardToolbarOpacity
                };
                chrome = UiWindowsChrome.Attach(window, options);
                if (chrome is not null)
                {
                    header.IsVisible = false;
                    workspace.Root.Margin = new Thickness(0, chrome.ContentInset, 0, 0);
                    AttachCaptionReconciliation(window);
                    AttachPageTitle(window, chrome.ContentInset);
                }
                ApplyAppearanceToWindow(window);
                nativeInput = UiWindowsInputAdapter.Attach(window, input);
                var outcome = await service.Root.StartAsync();
                PresentCommitted(outcome.Snapshot);
                ReportNavigationFailure(outcome);
            }
            catch (Exception failure)
            {
                Debug.WriteLine(failure);
                if (!closed) notifications?.ShowNotification("Ошибка интерфейса", failure.Message);
            }
        };
        window.Activated += (_, _) => animations.SetReducedMotion(!UiWindowsFrameLoop.SystemAnimationsEnabled);
        window.Destroying += async (_, _) =>
        {
            if (shutdownStarted) return;
            shutdownStarted = true;
            try
            {
                CleanupStep(FinishAppearance);
                Close();
            }
            finally
            {
                try
                {
                    CleanupStep(() => nativeInput?.Dispose());
                    CleanupStep(CloseRailOverlay);
                    workspace.LayoutChanged -= OnWorkspaceLayoutChanged;
                    CleanupStep(DetachSettingsRail);
                    CleanupStep(DetachPageTitle);
                    CleanupStep(DetachCaptionReconciliation);
                    CleanupStep(() => chrome?.Dispose());
                    CleanupStep(() => navigation?.RequestStop());
                    try
                    {
                        if (vJoyJobs is not null)
                            await vJoyJobs.DisposeAsync();
                    }
                    finally
                    {
                        // The job may have finished with an unclaimed native output.
                        // Join the UI-side completion before releasing the workspace.
                        try { await activePreparation; }
                        finally
                        {
                            try { await advertisementUpdate.WaitAsync(TimeSpan.FromSeconds(2)); }
                            catch (Exception failure) { reports.Failure("system", "cleanup.failed", failure); Debug.WriteLine(failure); }
                            finally { await workspace.DisposeAsync(); }
                        }
                    }
                }
                catch (Exception failure) { reports.Failure("system", "window.dispose-failed", failure); Debug.WriteLine(failure); }
                finally
                {
                    try { await applicationScope.DisposeAsync(); }
                    catch (Exception failure) { reports.Failure("system", "scope.dispose-failed", failure); Debug.WriteLine(failure); }
                    finally { await reports.DisposeAsync(); }
                }
            }
        };
    }

    private void CleanupStep(Action action)
    {
        try { action(); }
        catch (Exception failure) { reports.Failure("system", "cleanup.failed", failure); Debug.WriteLine(failure); }
    }

    private async void Navigate(WorkspaceSection section, ModuleEntry? module = null, OscClientEntry? client = null)
    {
        if (closed || navigation is null) return;
        try
        {
            CloseRailOverlay();
            if (module is not null) section = WorkspaceSection.ModuleDetails;
            if (client is not null) section = WorkspaceSection.ClientDetails;
            var route = new PageRoute(section, module?.Name ?? client?.Address);
            var outcome = await navigation.Root.NavigateAsync(PageKey.At(route));
            PresentCommitted(outcome.Snapshot);
            ReportNavigationFailure(outcome);
        }
        catch (Exception failure)
        {
            reports.Failure("ui", "navigation.failed", failure);
            Debug.WriteLine(failure);
            if (!closed) notifications?.ShowNotification("Ошибка навигации", failure.Message);
        }
    }

    private async void NavigateBack()
    {
        if (closed || navigation is null) return;
        try
        {
            CloseRailOverlay();
            var outcome = await navigation.Root.BackAsync();
            PresentCommitted(outcome.Snapshot);
            ReportNavigationFailure(outcome);
        }
        catch (Exception failure)
        {
            reports.Failure("ui", "navigation.failed", failure);
            Debug.WriteLine(failure);
            if (!closed) notifications?.ShowNotification("Ошибка навигации", failure.Message);
        }
    }

    private void PresentCommitted(UiNavigationSnapshot snapshot)
    {
        if (closed || navigation is null || snapshot.Revision <= presentedRevision ||
            snapshot.Revision != navigation.Root.Snapshot.Revision || snapshot.Current is null)
            return;
        var route = snapshot.Current.Page.Get(PageKey);
        CloseRailOverlay();
        var module = route.Section == WorkspaceSection.ModuleDetails
            ? moduleEntries.FirstOrDefault(entry => entry.Name == route.Item) : null;
        var client = route.Section == WorkspaceSection.ClientDetails && route.Item is not null
            ? clientsByAddress.GetValueOrDefault(route.Item) : null;
        ActivateSection(route.Section, module, client);
        presentedRevision = snapshot.Revision;
        reports.Record("ui", "page." + route.Section);
        UpdatePageTitle(route.Section, module, client);
        UpdateRails();
        Refresh();
    }

    private void ReportNavigationFailure(UiNavigationOutcome outcome)
    {
        if (!closed && outcome.Status == UiNavigationStatus.Failed)
        {
            reports.Record("ui", "navigation.rejected", System.Diagnostics.Tracing.EventLevel.Error);
            notifications?.ShowNotification("Ошибка навигации", outcome.Error?.Message ?? "Не удалось открыть раздел.");
        }
    }
}
