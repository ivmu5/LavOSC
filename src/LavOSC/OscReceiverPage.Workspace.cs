using Laveyana.LavOSC.Core;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Settings;
using Laveyana.Maui.UI.Themes;

namespace Laveyana.LavOSC;

internal enum WorkspaceSection { Dashboard, Modules, Clients, Settings, ModuleDetails, ClientDetails }

internal sealed partial class OscReceiverPage
{
    private readonly UiAdaptiveGrid pinnedCards = Ui.Cards(3);
    private readonly Label emptyDashboard = Caption("Закрепи нужные модули в каталоге.");
    private readonly Label oscOverview = Heading("", 16);
    private readonly Label vJoyOverview = Heading("", 16);
    private readonly BoxView oscIndicator = StatusIndicator();
    private readonly BoxView vJoyIndicator = StatusIndicator();
    private readonly Button settingsListen = MakeButton("Начать приём");
    private readonly Label settingsNetworkStatus = Caption();
    private ContentView? wheelSlot;
    private ContentView? pedalsSlot;
    private ContentView? detailsSlot;
    private View wheelBody = null!;
    private View pedalsBody = null!;
    private View wheelSettings = null!;
    private View? activeSection;
    private Action<ModuleEntry> openCatalogModule = null!;
    private Action openModules = null!;
    private Action openClients = null!;

    internal static IReadOnlyList<(WorkspaceSection Section, string Title)> WorkspaceTabs { get; } =
        Array.AsReadOnly<(WorkspaceSection, string)>([
            (WorkspaceSection.Dashboard, "Главная"), (WorkspaceSection.Modules, "Модули"),
            (WorkspaceSection.Clients, "Клиенты"), (WorkspaceSection.Settings, "Настройки")
        ]);
    private WorkspaceSection CurrentSection { get; set; }
    private Grid dashboardContent = null!;
    private UiAdaptiveGrid? dashboardDiagnostics;
    private UiSettingsPanel settingsPanel = null!;
    private View dashboardClients = null!;
    private View dashboardControl = null!;
    private View moduleFilters = null!;
    private View clientRules = null!;
    private View clientOptions = null!;
    private readonly ContentView selectedModuleActions = new();
    private readonly ContentView selectedClientOptions = new();
    private ModuleEntry? displayedModule;
    private OscClientEntry? displayedClient;
    private View[] workspacePages = [];

    private void BuildSectionViews()
    {
        wheelBody = new VerticalStackLayout
        {
            Spacing = 12, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                Row(Metric("Угол", angle), Metric("Ось X", axisValue)), gaugeView, sampleStatus, sensorValues, notice,
                calibrate
            }
        };
        wheelSettings = Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Heading("Настройки руля", 16),
                SliderField("Угол от центра до упора", lockDegrees, "°"),
                SliderField("Мёртвая зона", deadZone, "°"),
                SliderField("Сглаживание", smoothing, " мс"),
                Row(Caption("Инверсия руля"), invert)
            }
        });
        pedalsBody = MakePedalBody();

        LoadClients();
        var dashboard = MakeDashboard();
        catalog = MakeCatalog();
        clientsView = MakeClientsView();
        var settings = MakeSettings();
        var modulePage = MakePage(moduleDetailsScroll, WorkspaceSection.ModuleDetails, "Информация", "Настройки и OSC");
        var clientPage = MakeClientDetailsPage();
        workspacePages = [dashboard, catalog, clientsView, MakePage(settings, WorkspaceSection.Settings), modulePage, clientPage];

        openCatalogModule = entry => Navigate(WorkspaceSection.Modules, entry);
        openModules = () => Navigate(WorkspaceSection.Modules);
        openClients = () => Navigate(WorkspaceSection.Clients);
        openClient = client => Navigate(WorkspaceSection.Clients, client: client);
    }

    private void ActivateSection(WorkspaceSection section, ModuleEntry? selectedModule, OscClientEntry? selectedClient)
    {
        View page = workspacePages[(int)section];
        ClearPinnedBodies();
        if (detailsSlot is not null) detailsSlot.Content = null;
        detailsSlot = null;
        moduleDetails.Children.Clear();
        selectedModuleActions.Content = null;
        oscReferenceScroll.Content = null;
        selectedClientOptions.Content = null;
        feedbackStatus = null;
        activeSection = page;
        CurrentSection = section;
        displayedModule = selectedModule;
        displayedClient = selectedClient;

        switch (section)
        {
            case WorkspaceSection.Dashboard:
                ShowPinnedModules();
                break;
            case WorkspaceSection.Modules:
                FilterModules();
                break;
            case WorkspaceSection.ModuleDetails:
                ShowModuleDetails();
                break;
            case WorkspaceSection.ClientDetails:
                selectedClientOptions.Content = selectedClient is null
                    ? Caption("Клиент больше не доступен.") : MakeClientFeedback(selectedClient);
                RefreshClientTraffic();
                break;
        }
    }

    private Grid MakeDashboard()
    {
        var reload = MakeButton("Обновить IP");
        reload.Clicked += (_, _) => ShowAddresses();
        var diagnostics = MakeButton("Диагностика");
        var summaries = dashboardDiagnostics = Ui.Cards(1);
        summaries.SetCards([
            Card(new VerticalStackLayout
            {
                Spacing = 7,
                Children = { networkStatus, localAddresses, discoveryStatus, routingStatus, reload }
            }),
            Card(new VerticalStackLayout
            {
                Spacing = 7,
                Children = { vJoyStatus, vJoyDevices, vJoyLibrary }
            })
        ]);
        summaries.IsVisible = false;
        diagnostics.Clicked += (_, _) =>
        {
            summaries.IsVisible = !summaries.IsVisible;
            diagnostics.Text = summaries.IsVisible ? "Скрыть диагностику" : "Диагностика";
            if (summaries.IsVisible) Refresh();
        };
        dashboardControl = new ScrollView
        {
            Content = Ui.Stack(10, StatusMetric("Приём OSC", oscOverview, oscIndicator), listen,
                StatusMetric("Выход vJoy", vJoyOverview, vJoyIndicator), diagnostics, summaries)
        };
        dashboardClients = MakeDashboardClients();

        var links = Ui.Cards(3, 160);
        links.SetCards(WorkspaceTabs.Where(tab => tab.Section != WorkspaceSection.Dashboard)
            .Select(tab => (View)PageLink(tab.Title, () => Navigate(tab.Section))).ToArray());
        var add = MakeButton("+");
        add.Clicked += (_, _) => openModules();
        ToolTipProperties.SetText(add, "Добавить модуль");
        var heading = Row(Heading("Закреплённые модули", 20), add);
        var body = new VerticalStackLayout { Spacing = 10, Children = { links, heading, pinnedCards, emptyDashboard } };
        return dashboardContent = MakePage(new ScrollView { Content = body }, WorkspaceSection.Dashboard,
            "Управление", "Клиенты");
    }

    private Button PageLink(string title, Action action)
    {
        var button = MakeButton(title);
        button.MinimumHeightRequest = 46;
        button.Clicked += (_, _) => action();
        return button;
    }

    private void UpdateDashboardStatus(OscReceiverSnapshot? input, bool wheelActive, bool pedalsActive)
    {
        bool listening = input?.Listening == true;
        bool receiverError = error is not null || input?.Error is not null;
        oscOverview.Text = listening ? $"UDP {input!.Port}" : receiverError ? "Ошибка приёма" : "Остановлен";
        oscIndicator.Color = listening ? ColorFor(UiColorRole.Success) : receiverError ? Warning : Muted;
        vJoyOverview.Text = vJoyError is not null ? "Нужна настройка" : (wheelActive, pedalsActive) switch
        {
            (true, true) => "Руль и педали",
            (true, false) => "Руль подключён",
            (false, true) => "Педали подключены",
            _ => working ? "Подключение…" : vJoyScan?.DriverEnabled == true ? "Готов" : "Ожидание"
        };
        vJoyIndicator.Color = vJoyError is not null ? Warning : wheelActive || pedalsActive ? ColorFor(UiColorRole.Success) : Muted;
        listen.BackgroundColor = ColorFor(listening ? UiColorRole.Button : UiColorRole.Primary);
        listen.TextColor = ColorFor(listening ? UiColorRole.Text : UiColorRole.OnPrimary);
    }

    private static View Metric(string label, Label value) =>
        new VerticalStackLayout { Spacing = 2, Children = { Caption(label), value } };

    private static BoxView StatusIndicator() => new()
    {
        WidthRequest = 7, HeightRequest = 7, CornerRadius = 4, VerticalOptions = LayoutOptions.Center
    };

    private static View StatusMetric(string title, Label value, BoxView indicator)
    {
        value.LineBreakMode = LineBreakMode.TailTruncation;
        value.MaxLines = 1;
        var metric = new Grid
        {
            ColumnSpacing = 10, VerticalOptions = LayoutOptions.Center,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }
        };
        metric.Add(indicator);
        metric.Add(Metric(title, value), 1);
        return metric;
    }

    private View MakeSettings()
    {
        settingsListen.Clicked += (_, _) => ToggleListening();
        return settingsPanel = Ui.Settings()
            .UseNavigation(new UiSettingsNavigationOptions
            {
                Mode = UiSettingsNavigationMode.Adaptive,
                MinimumPaneWidth = 640,
                PaneWidth = 180,
                MaximumExpandedSections = 3,
                RetainedSectionCount = 3,
                OpenFirstSection = true,
                CollapseText = "Свернуть раздел",
                ExpandedText = "Развёрнут",
                CollapsedText = "Свёрнут"
            })
            .Section("Приём OSC", () => Ui.Stack(12,
                Field("UDP-порт", port), settingsListen, settingsNetworkStatus))
            .Section("vJoy", () => Ui.Stack(12,
                Ui.SettingRow("Автоматически подготавливать vJoy", autoSetup),
                Field("Устройство vJoy", device), Field("Путь к vJoyInterface.dll", dllPath), prepare))
            .Section("Оформление", MakeAppearanceSettings);
    }

    private void ShowPinnedModules()
    {
        ClearPinnedBodies();
        var cards = new List<View>();
        foreach (ModuleEntry entry in moduleEntries.Where(entry => entry.IsPinned))
            cards.Add(MakePinnedCard(entry));
        pinnedCards.SetCards(cards);
        emptyDashboard.IsVisible = cards.Count == 0;
    }

    private void ClearPinnedBodies()
    {
        if (wheelSlot is not null)
            wheelSlot.Content = null;
        if (pedalsSlot is not null)
            pedalsSlot.Content = null;
        wheelSlot = pedalsSlot = null;
    }

    private View MakePinnedCard(ModuleEntry entry)
    {
        var title = MakeButton(entry.Title);
        title.FontSize = 17;
        title.FontAttributes = FontAttributes.Bold;
        title.SetDynamicResource(Button.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Text));
        title.BackgroundColor = Colors.Transparent;
        title.Padding = new Thickness(0);
        title.HorizontalOptions = LayoutOptions.Start;
        title.MinimumWidthRequest = 0;
        title.MinimumHeightRequest = 32;
        title.HeightRequest = 32;
        title.LineBreakMode = LineBreakMode.TailTruncation;
        title.VerticalOptions = LayoutOptions.Center;
        title.Clicked += (_, _) => openCatalogModule(entry);
        SemanticProperties.SetDescription(title, $"Открыть модуль «{entry.Title}»");
        var state = MakeButton("");
        state.SetBinding(Button.TextProperty, nameof(ModuleEntry.State));
        state.SetBinding(IsEnabledProperty, nameof(ModuleEntry.Available));
        state.SetDynamicResource(Button.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Muted));
        state.SetDynamicResource(BackgroundColorProperty, UiThemeManager.ColorKey(UiColorRole.Overlay));
        state.MinimumHeightRequest = 28;
        state.Padding = new Thickness(8, 3);
        state.Triggers.Add(new DataTrigger(typeof(Button))
        {
            Binding = new Binding(nameof(ModuleEntry.IsEnabled)), Value = true,
            Setters =
            {
                new Setter { Property = Button.TextColorProperty, Value = ThemeResource(UiColorRole.Success) },
                new Setter { Property = BackgroundColorProperty, Value = ThemeResource(UiColorRole.Selected) }
            }
        });
        state.Triggers.Add(new DataTrigger(typeof(Button))
        {
            Binding = new Binding(nameof(ModuleEntry.HasError)), Value = true,
            Setters = { new Setter { Property = Button.TextColorProperty, Value = ThemeResource(UiColorRole.Warning) } }
        });
        state.Clicked += (_, _) => ToggleModule(entry);
        ToolTipProperties.SetText(state, "Включить или отключить модуль");
        var unpin = MakeButton("−");
        unpin.FontSize = 18;
        unpin.WidthRequest = 30;
        unpin.HeightRequest = 30;
        unpin.MinimumHeightRequest = 30;
        unpin.MinimumWidthRequest = 30;
        unpin.Padding = 0;
        unpin.SetDynamicResource(Button.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Danger));
        ToolTipProperties.SetText(unpin, "Убрать с главной");
        SemanticProperties.SetDescription(unpin, $"Убрать «{entry.Title}» с главной");
        unpin.Clicked += (_, _) =>
        {
            SetPinned(entry, false);
            ShowPinnedModules();
        };

        var header = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) }
        };
        header.Add(title);
        header.Add(state, 1);
        header.Add(unpin, 2);
        var body = new Grid
        {
            BindingContext = entry, RowSpacing = 8,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        body.Add(header);
        body.Add(MakeModuleError(), 0, 1);
        if (entry == wheelModule)
            body.Add(wheelSlot = new ContentView { Content = wheelBody }, 0, 2);
        else if (entry == pedalsModule)
            body.Add(pedalsSlot = new ContentView { Content = pedalsBody }, 0, 2);
        else
            body.Add(Caption(entry.Address), 0, 2);
        return Card(body);
    }

    private static void SetPinned(ModuleEntry entry, bool value)
    {
        entry.SetPinned(value);
        Preferences.Default.Set(entry.PinnedKey, value);
    }
}
