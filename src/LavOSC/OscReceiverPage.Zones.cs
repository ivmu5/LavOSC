using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Overlays;
using Laveyana.Maui.UI.Themes;
using Laveyana.Maui.UI.Windowing;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using NativePanel = Microsoft.UI.Xaml.Controls.Panel;
using NativeGrid = Microsoft.UI.Xaml.Controls.Grid;
using NativeText = Microsoft.UI.Xaml.Controls.TextBlock;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private readonly ContentView leftRail = new();
    private readonly ContentView rightRail = new();
    private readonly Dictionary<WorkspaceSection, (Button? Left, Button? Right)> compactButtons = [];
    private UiOverlayHost? railOverlayHost;
    private UiOverlaySession? railSession;
    private ContentView? railOverlayBody, railOverlayOwner;
    private NativePanel? pageTitleRoot;
    private NativeGrid? pageTitleOverlay;
    private NativeText? nativePageTitle;
    private bool railLayoutQueued;
    private bool settingsRailAttached;
    private ScrollView? clientRulesScroll, clientOptionsScroll;

    private View MakeFallbackHeader()
    {
        var header = new Grid { HeightRequest = 44, Padding = new Thickness(12, 0) };
        var brand = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center,
            Children = { new Image { Source = "lavosc.png", WidthRequest = 36, HeightRequest = 36, Aspect = Aspect.AspectFit },
                Ui.Text("LavOSC", bold: true) } };
        fallbackTitle.HorizontalOptions = LayoutOptions.Center;
        fallbackTitle.VerticalOptions = LayoutOptions.Center;
        header.Add(brand);
        header.Add(fallbackTitle);
        return header;
    }

    private Grid MakePage(View content, WorkspaceSection section, string? leftTitle = null, string? rightTitle = null)
    {
        var bar = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto) }
        };
        if (section != WorkspaceSection.Dashboard)
        {
            var back = MakeButton("Назад", glyph: ActionGlyph.Back);
            back.Clicked += (_, _) => NavigateBack();
            bar.Add(back);
        }
        Button? left = null, right = null;
        if (leftTitle is not null)
        {
            left = MakeButton(leftTitle, glyph: NavigationGlyph(leftTitle));
            left.Clicked += (_, _) => ShowRailOverlay(leftRail, leftTitle);
            bar.Add(left, 1);
        }
        if (rightTitle is not null)
        {
            right = MakeButton(rightTitle, glyph: NavigationGlyph(rightTitle));
            right.Clicked += (_, _) => ShowRailOverlay(rightRail, rightTitle);
            bar.Add(right, 2);
        }
        compactButtons.Add(section, (left, right));
        void UpdateBar() => bar.IsVisible = section != WorkspaceSection.Dashboard ||
            left?.IsVisible == true || right?.IsVisible == true;
        if (left is not null) left.PropertyChanged += (_, args) =>
        { if (args.PropertyName == nameof(IsVisible)) UpdateBar(); };
        if (right is not null) right.PropertyChanged += (_, args) =>
        { if (args.PropertyName == nameof(IsVisible)) UpdateBar(); };

        var page = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10), RowSpacing = 8,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        page.Add(bar);
        page.Add(content, 0, 1);
        return page;
    }

    private View? moduleActionPanel;
    private View? moduleInfoPanel;

    private void UpdateRails()
    {
        DetachSettingsRail();
        leftRail.Content = null;
        rightRail.Content = null;
        if (moduleInfoPanel is ScrollView info) info.Content = null;
        // The views have a single owner at any moment. Only the workspace
        // controls rail geometry; content changes with committed navigation.
        switch (CurrentSection)
        {
            case WorkspaceSection.Dashboard:
                leftRail.Content = dashboardControl;
                rightRail.Content = dashboardClients;
                break;
            case WorkspaceSection.Modules:
                leftRail.Content = moduleFilters;
                break;
            case WorkspaceSection.ModuleDetails:
                moduleInfoPanel ??= new ScrollView();
                ((ScrollView)moduleInfoPanel).Content = Ui.Stack(8, Heading("Модуль", 16),
                    Caption(displayedModule?.Title ?? "Недоступен"), Caption(displayedModule?.Address ?? ""));
                moduleActionPanel ??= new Grid
                {
                    RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
                };
                if (moduleActionPanel is Grid panel && panel.Children.Count == 0)
                {
                    panel.Add(new ScrollView { Content = selectedModuleActions, MaximumHeightRequest = 310 });
                    panel.Add(oscReferenceScroll, 0, 1);
                }
                leftRail.Content = moduleInfoPanel;
                rightRail.Content = moduleActionPanel;
                break;
            case WorkspaceSection.Clients:
                rightRail.Content = clientRulesScroll ??= new ScrollView { Content = clientRules };
                break;
            case WorkspaceSection.ClientDetails:
                rightRail.Content = clientOptionsScroll ??= new ScrollView { Content = clientOptions };
                break;
        }
        UpdateSettingsRail();
        UpdateCompactButtons();
    }

    private void DetachSettingsRail()
    {
        if (!settingsRailAttached) return;
        settingsPanel.SetNavigationRail(null);
        settingsRailAttached = false;
    }

    private void UpdateSettingsRail()
    {
        bool external = CurrentSection == WorkspaceSection.Settings &&
            uiWorkspace?.IsSectionVisible(UiWorkspaceSlots.Navigation) == true;
        if (!external) { DetachSettingsRail(); return; }
        if (settingsRailAttached) return;
        settingsPanel.SetNavigationRail(leftRail);
        settingsRailAttached = true;
    }

    private void OnWorkspaceLayoutChanged(object? sender, UiWorkspaceLayoutPlan plan)
    {
        if (closed || railLayoutQueued) return;
        // The layout notification is delivered during a workspace commit.
        // Defer overlay dismissal until the transaction has finished.
        railLayoutQueued = true;
        if (!Dispatcher.Dispatch(() =>
        {
            railLayoutQueued = false;
            if (closed) return;
            if (railOverlayOwner is { } owner &&
                uiWorkspace?.IsSectionVisible(ReferenceEquals(owner, leftRail) ? UiWorkspaceSlots.Navigation : UiWorkspaceSlots.Actions) == true)
                CloseRailOverlay();
            UpdateSettingsRail();
            UpdateCompactButtons();
        })) railLayoutQueued = false;
    }

    private void UpdateCompactButtons()
    {
        if (uiWorkspace is null || !compactButtons.TryGetValue(CurrentSection, out var buttons)) return;
        if (buttons.Left is not null)
            buttons.Left.IsVisible = leftRail.Content is not null && !uiWorkspace.IsSectionVisible(UiWorkspaceSlots.Navigation);
        if (buttons.Right is not null)
            buttons.Right.IsVisible = rightRail.Content is not null && !uiWorkspace.IsSectionVisible(UiWorkspaceSlots.Actions);
    }

    private async void ShowRailOverlay(ContentView owner, string title)
    {
        if (closed || railOverlayHost is null) return;
        CloseRailOverlay();
        if (owner.Content is not View content) return;
        owner.Content = null;
        var body = new ContentView { Content = content };
        var close = MakeButton("Закрыть", glyph: ActionGlyph.Close);
        close.Clicked += (_, _) => CloseRailOverlay();
        var panel = new Grid
        {
            WidthRequest = Math.Min(420, Math.Max(240, Width - 48)),
            HeightRequest = Math.Min(650, Math.Max(240, Height - 96)),
            RowSpacing = 10,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        panel.Add(Row(Heading(title, 18), close));
        panel.Add(body, 0, 1);
        railOverlayOwner = owner;
        railOverlayBody = body;
        try
        {
            var session = railSession = railOverlayHost.Show(Card(panel), new UiOverlayOptions
            { IsModal = true, DismissOnBack = true, DismissOnOutsideTap = true });
            await session.Completion;
            if (ReferenceEquals(railSession, session)) CloseRailOverlay();
        }
        catch (Exception failure)
        {
            System.Diagnostics.Debug.WriteLine(failure);
            CloseRailOverlay();
        }
    }

    private void CloseRailOverlay()
    {
        var session = railSession;
        railSession = null;
        try { session?.Close(); }
        finally
        {
            if (railOverlayBody is { } body && railOverlayOwner is { } owner)
            {
                var content = body.Content;
                body.Content = null;
                if (owner.Content is null) owner.Content = content;
            }
            railOverlayBody = railOverlayOwner = null;
            if (!closed) UpdateCompactButtons();
        }
    }

    // Same centered, input-transparent native title as LavPulse; independent
    // of the library caption's fullscreen animation.
    private void AttachPageTitle(Window window, int height)
    {
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native ||
            native.Content is not NativePanel root) return;
        pageTitleRoot = root;
        nativePageTitle = new NativeText
        {
            FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis,
            MaxWidth = 260, IsHitTestVisible = false,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center
        };
        pageTitleOverlay = new NativeGrid
        {
            Height = height, VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Top,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch, IsHitTestVisible = false
        };
        pageTitleOverlay.Children.Add(nativePageTitle);
        Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(pageTitleOverlay, 1001);
        root.Children.Add(pageTitleOverlay);
        UpdatePageTitle(CurrentSection, displayedModule, displayedClient);
    }

    private void UpdatePageTitle(WorkspaceSection section, ModuleEntry? module, OscClientEntry? client)
    {
        string title = section switch
        {
            WorkspaceSection.Dashboard => "",
            WorkspaceSection.ModuleDetails => module?.Title ?? "Модуль",
            WorkspaceSection.ClientDetails => client?.Address ?? "Клиент",
            _ => WorkspaceTabs.First(tab => tab.Section == section).Title
        };
        fallbackTitle.Text = title;
        if (nativePageTitle is not null)
        {
            nativePageTitle.Text = title;
            ApplyPageTitleTheme();
        }
    }

    private void ApplyPageTitleTheme()
    {
        if (nativePageTitle is null) return;
        ColorFor(UiColorRole.Text).ToRgb(out byte r, out byte g, out byte b);
        nativePageTitle.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            global::Windows.UI.Color.FromArgb(255, r, g, b));
    }

    private void DetachPageTitle()
    {
        if (pageTitleOverlay is not null) pageTitleRoot?.Children.Remove(pageTitleOverlay);
        pageTitleOverlay = null;
        pageTitleRoot = null;
        nativePageTitle = null;
    }
}
