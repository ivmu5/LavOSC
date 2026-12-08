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
    private sealed record Route(WorkspaceSection Section, ModuleEntry? Module = null, OscClientEntry? Client = null);
    private static readonly UiPageKey<Route> PageKey = new("lavosc.section");
    private UiWorkspaceWindow? uiWorkspace;
    private UiNavigationService? navigation;
    private UiNotificationHost? notifications;
    private UiWindowsChrome? chrome;
    private UiWindowsInputAdapter? nativeInput;
    private IUiPageVisualActivity? visualRefresh;
    private long presentedRevision = -1;
    private readonly Dictionary<WorkspaceSection, Button> headerButtons = [];

    internal void AttachWorkspace(Window window, UiScope applicationScope)
    {
        var outlet = new ContentView();
        var header = new HorizontalStackLayout { Spacing = 6, Padding = new Thickness(12, 4) };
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
        var theme = workspace.UseTheme(MauiProgram.InitialTheme);
        var animations = workspace.UseAnimations(UiWindowsFrameLoop.Start);
        animations.SetReducedMotion(!UiWindowsFrameLoop.SystemAnimationsEnabled);
        var input = new UiInputRouter(dispatcher);
        var presenter = new UiWorkspaceNavigationPresenter(workspace, outlet, dispatcher,
            entry => new(workspacePages[(int)entry.Page.Get(PageKey).Section]));
        var home = PageKey.At(new(WorkspaceSection.Dashboard));
        var service = workspace.UseNavigation(new UiNavigationScope(presenter,
            new() { StartPage = home, HomePage = home, Mode = UiNavigationMode.History }), input);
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
                    IconFilePath = Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon", "lavosc.png"),
                    LogoWidth = 32, LogoHeight = 32, InputRouter = input
                };
                foreach (var (section, title) in WorkspaceTabs)
                    options.Tab(title, () => Navigate(section));
                chrome = UiWindowsChrome.Attach(window, options);
                if (chrome is not null)
                {
                    chrome.ApplyTheme(theme.Current);
                    header.IsVisible = false;
                    workspace.Root.Margin = new Thickness(0, chrome.ContentInset, 0, 0);
                }
                nativeInput = UiWindowsInputAdapter.Attach(window, input);
                visualRefresh = animations.TrackFrames(_ => { if (!closed) Refresh(); }, framesPerSecond: 20);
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
            try
            {
                Close();
            }
            finally
            {
                try
                {
                    nativeInput?.Dispose();
                    chrome?.Dispose();
                    visualRefresh?.Dispose();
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
                        finally { await workspace.DisposeAsync(); }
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

    private async void Navigate(WorkspaceSection section, ModuleEntry? module = null, OscClientEntry? client = null)
    {
        if (closed || navigation is null) return;
        try
        {
            var outcome = await navigation.Root.NavigateAsync(PageKey.At(new(section, module, client)));
            PresentCommitted(outcome.Snapshot);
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
        var route = snapshot.Current.Page.Get(PageKey);
        ActivateSection(route.Section, route.Module, route.Client);
        presentedRevision = snapshot.Revision;
        chrome?.SetActiveTab((int)route.Section);
        foreach (var (section, button) in headerButtons)
            button.SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(
                section == route.Section ? UiColorRole.Selected : UiColorRole.Button));
    }

    private void ReportNavigationFailure(UiNavigationOutcome outcome)
    {
        if (!closed && outcome.Status == UiNavigationStatus.Failed)
            notifications?.ShowNotification("Ошибка навигации", outcome.Error?.Message ?? "Не удалось открыть раздел.");
    }
}
