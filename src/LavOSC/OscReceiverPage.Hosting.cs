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
    private static readonly UiPageKey<WorkspaceSection> PageKey = new("lavosc.section");
    private UiWorkspaceWindow? uiWorkspace;
    private UiNavigationService? navigation;
    private UiNotificationHost? notifications;
    private UiWindowsChrome? chrome;
    private UiWindowsInputAdapter? nativeInput;
    private UiPageLifecyclePresenter? pageLifecycle;
    private long navigationRequest;
    private bool shutdownStarted;
    private long presentedRevision = -1;
    private readonly Dictionary<WorkspaceSection, Button> headerButtons = [];

    internal void AttachWorkspace(Window window, UiScope applicationScope)
    {
        var outlet = new ContentView();
        var header = new HorizontalStackLayout { Spacing = 6, Padding = new Thickness(12, 4) };
        header.Children.Add(new Image { Source = "lavosc.png", WidthRequest = 36, HeightRequest = 36, Aspect = Aspect.AspectFit });
        header.Children.Add(Ui.Text("LavOSC", bold: true));
        foreach (var (section, title) in WorkspaceTabs)
        {
            var button = Ui.Button(title);
            button.Clicked += (_, _) => Navigate(section);
            header.Children.Add(button);
            headerButtons.Add(section, button);
        }
        var dispatcher = new MauiUiDispatcher(window.Dispatcher);
        var definition = new UiWorkspaceBuilder()
            .View(UiWorkspaceSlots.Header, _ => header)
            .View(UiWorkspaceSlots.Content, _ => outlet)
            .Fallback("desktop", profile => profile
                .Grid([GridLength.Auto, GridLength.Star], [GridLength.Star])
                .Place(new(UiWorkspaceSlots.Header))
                .Place(new(UiWorkspaceSlots.Content, Row: 1)))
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
        // One address per section. The window owns the four existing section views;
        // each page scope owns its visual subscription, not the shared OSC state.
        var definitions = WorkspaceTabs.ToDictionary(tab => tab.Section, tab =>
            new UiPageDefinition(page =>
            {
                int fps = tab.Section switch
                {
                    WorkspaceSection.Clients => 2,
                    WorkspaceSection.Settings => 4,
                    _ => 20
                };
                page.TrackVisual(animations.TrackFrames(_ =>
                {
                    if (!closed && ReferenceEquals(activeSection, workspacePages[(int)tab.Section]))
                        Refresh();
                }, framesPerSecond: fps, visible: false));
                return new UiNavigationView(workspacePages[(int)tab.Section]);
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
            address => definitions[address.Get(PageKey)], visibility: animations.Visibility);
        pageLifecycle = presenter;
        var home = PageKey.At(WorkspaceSection.Dashboard);
        var service = workspace.UseNavigation(new UiNavigationScope(presenter,
            new() { StartPage = home, HomePage = home, Mode = UiNavigationMode.History,
                Reuse = UiNavigationReuse.SingleInScope }), input);
        navigation = service;
        workspace.UseOverlays();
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
                var options = new UiChromeOptions
                {
                    Title = "LavOSC",
                    LogoUri = new Uri("ms-appx:///lavosc.png"),
                    LogoWidth = 38, LogoHeight = 38, CaptionOpacity = 255, InputRouter = input
                };
                foreach (var (section, title) in WorkspaceTabs)
                    options.Tab(title, () => Navigate(section));
                chrome = UiWindowsChrome.Attach(window, options);
                if (chrome is not null)
                {
                    header.IsVisible = false;
                    workspace.Root.Margin = new Thickness(0, chrome.ContentInset, 0, 0);
                    AttachCaptionReconciliation(window);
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
                            catch (Exception failure) { Debug.WriteLine(failure); }
                            finally { await workspace.DisposeAsync(); }
                        }
                    }
                }
                catch (Exception failure) { Debug.WriteLine(failure); }
                finally
                {
                    try { await applicationScope.DisposeAsync(); }
                    catch (Exception failure) { Debug.WriteLine(failure); }
                }
            }
        };
    }

    private static void CleanupStep(Action action)
    {
        try { action(); }
        catch (Exception failure) { Debug.WriteLine(failure); }
    }

    private async void Navigate(WorkspaceSection section, ModuleEntry? module = null, OscClientEntry? client = null)
    {
        if (closed || navigation is null) return;
        try
        {
            long request = ++navigationRequest;
            var outcome = await navigation.Root.NavigateAsync(PageKey.At(section));
            PresentCommitted(outcome.Snapshot);
            // Selection within a section is not a second page identity. Only the
            // latest successful request may apply its optional target selection.
            if (!closed && request == navigationRequest &&
                (outcome.Status is UiNavigationStatus.Applied or UiNavigationStatus.Unchanged) &&
                outcome.Snapshot.Revision == navigation.Root.Snapshot.Revision &&
                outcome.Snapshot.Current?.Page.Get(PageKey) == section &&
                (module is not null || client is not null))
            {
                ActivateSection(section, module, client);
                Refresh();
            }
            ReportNavigationFailure(outcome);
        }
        catch (Exception failure)
        {
            Debug.WriteLine(failure);
            if (!closed) notifications?.ShowNotification("Ошибка навигации", failure.Message);
        }
    }

    private void PresentCommitted(UiNavigationSnapshot snapshot)
    {
        if (closed || navigation is null || snapshot.Revision <= presentedRevision ||
            snapshot.Revision != navigation.Root.Snapshot.Revision || snapshot.Current is null)
            return;
        var selected = snapshot.Current.Page.Get(PageKey);
        ActivateSection(selected, null, null);
        presentedRevision = snapshot.Revision;
        chrome?.SetActiveTab((int)selected);
        foreach (var (section, button) in headerButtons)
            button.SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(
                section == selected ? UiColorRole.Selected : UiColorRole.Button));
        Refresh();
    }

    private void ReportNavigationFailure(UiNavigationOutcome outcome)
    {
        if (!closed && outcome.Status == UiNavigationStatus.Failed)
            notifications?.ShowNotification("Ошибка навигации", outcome.Error?.Message ?? "Не удалось открыть раздел.");
    }
}
