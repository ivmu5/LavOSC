using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;
using Laveyana.LavOSC.Core;
using Laveyana.Maui.UI.Controls;
using Laveyana.Maui.UI.Design;
using Laveyana.Maui.UI.Themes;
using Laveyana.LavOSC.Modules.Pedals;
using Laveyana.LavOSC.Modules.Wheel;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage : ContentPage
{
    private static readonly UiTheme DefaultPalette = UiTheme.Create(MauiProgram.InitialTheme);
    private Color ColorFor(UiColorRole role) => (themeManager?.Current ?? DefaultPalette)[role];
    private Color Muted => ColorFor(UiColorRole.Muted);
    private Color Accent => ColorFor(UiColorRole.Accent);
    private Color Warning => ColorFor(UiColorRole.Warning);

    private readonly Entry port = MakeEntry(Keyboard.Numeric);
    private readonly Picker device = MakeDevicePicker();
    private readonly Entry dllPath = MakeEntry(Keyboard.Plain);
    private readonly Button listen = MakeButton("Начать приём", glyph: ActionGlyph.Play);
    private readonly Button calibrate = MakeButton("Выставить центр", glyph: ActionGlyph.Target);
    private readonly Button prepare = MakeButton("Подготовить vJoy", glyph: ActionGlyph.Tools);
    private readonly Label networkStatus = Caption();
    private readonly Label routingStatus = Caption();
    private readonly Label sampleStatus = Caption();
    private readonly Label vJoyStatus = Caption();
    private readonly Label vJoyDevices = Caption();
    private readonly Label vJoyLibrary = Caption();
    private readonly Label localAddresses = Caption();
    private readonly Label sensorValues = Caption();
    private readonly Label angle = MetricValue(32);
    private readonly Label axisValue = MetricValue(20);
    private readonly Label notice = Caption();
    private readonly Switch invert = Ui.Switch();
    private readonly Switch autoSetup = Ui.Switch();
    private readonly Slider lockDegrees = MakeSlider(25, 110);
    private readonly Slider deadZone = MakeSlider(0, 10);
    private readonly Slider smoothing = MakeSlider(0, 150);
    private readonly SteeringGauge gauge = new();
    private readonly GraphicsView gaugeView = new() { HeightRequest = 46 };
    private readonly IDispatcherTimer timer;
    private readonly Stopwatch rateClock = Stopwatch.StartNew();
    private readonly OscRouter router;
    private OscUdpReceiver? receiver;
    private IDisposable? wheelRegistration;
    private WheelSession? session;
    private long previousCount;
    private double frequency;
    private string? error;
    private string? vJoyError;
    private string? vJoyMessage;
    private VJoyScan? vJoyScan;
    private int? preparedDeviceId;
    private int? wheelDeviceId;
    private int? pedalDeviceId;
    private bool working;
    private bool initialized;
    private bool closed;
    private VJoyAxes pendingOutputs;

    public OscReceiverPage(IReadOnlyList<IOscModule> modules, Laveyana.LavOSC.Diagnostics.OscDiagnosticJournal reports)
    {
        // The page surrounds the window-scoped workspace. Its background is
        // synchronized by ApplyAppearanceToWindow, not global theme resources.
        this.reports = reports;
        router = new(clientAccess.Accept);
        var preferences = Preferences.Default;
        port.Text = preferences.Get("OscPort", 8000).ToString(CultureInfo.InvariantCulture);
        device.Items.Add("Автоматически");
        for (int id = 1; id <= 16; id++)
            device.Items.Add($"Устройство №{id}");
        device.SelectedIndex = Math.Clamp(preferences.Get("VJoyRequestedId", 0), 0, 16);
        dllPath.Placeholder = "Автопоиск установленной DLL";
        dllPath.Text = preferences.Get("VJoyDllOverride", "");
        autoSetup.IsToggled = preferences.Get("VJoyAutoSetup", true);
        InitializeModules(modules, preferences);

        var settings = new SteeringSettings(preferences.Get("LockDegrees", 60d),
            preferences.Get("DeadZoneDegrees", 2d), preferences.Get("SmoothingMs", SteeringSettings.DefaultSmoothingMs),
            preferences.Get("Invert", false)).Normalize();
        lockDegrees.Value = settings.LockDegrees;
        deadZone.Value = settings.DeadZoneDegrees;
        smoothing.Value = settings.SmoothingMs;
        invert.IsToggled = settings.Invert;

        gaugeView.Drawable = gauge;
        SemanticProperties.SetDescription(gaugeView, "Положение оси руля");
        listen.Clicked += (_, _) => ToggleListening();
        calibrate.Clicked += (_, _) =>
        {
            session?.Calibrate();
            Refresh();
        };
        prepare.Clicked += async (_, _) => await PrepareVJoyAsync(arm: false, GetInactiveOutputAxes());
        invert.Toggled += (_, _) => SaveSteeringSettings();
        autoSetup.Toggled += (_, args) =>
        {
            preferences.Set("VJoyAutoSetup", args.Value);
        };
        device.SelectedIndexChanged += (_, _) =>
        {
            preferences.Set("VJoyRequestedId", Math.Max(0, device.SelectedIndex));
            ClearPreparedDevice();
        };
        dllPath.TextChanged += (_, args) =>
        {
            preferences.Set("VJoyDllOverride", args.NewTextValue ?? "");
            ClearPreparedDevice();
        };

        BuildSectionViews();

        ShowAddresses();
        Refresh();
        timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.Tick += async (_, _) =>
        {
            if (closed) return;
            try { SampleDiagnostics(); }
            catch (Exception failure)
            {
                // A failed measurement must never prevent OSC/vJoy processing.
                reports.Failure("reports", "sampling.failed", failure);
            }
            try
            {
                ResetBlockedSources();
                await ConnectReadyOutputAsync();
            }
            catch (Exception failure)
            {
                // An incomplete output transition is not safe to continue.
                reports.Failure("system", "output.transition-failed", failure);
                StopListening();
                error = "Не удалось обновить состояние выходов. Приём OSC остановлен.";
                notifications?.ShowNotification("Ошибка OSC/vJoy", error);
                Refresh();
            }
        };
        timer.Start();
        StartClientMonitoring();
        Loaded += (_, _) =>
        {
            if (initialized || closed)
                return;

            initialized = true;
            ToggleListening();
        };
    }

    public void Close()
    {
        if (closed)
            return;

        closed = true;
        timer.Stop();
        clientTimer.Stop();
        CleanupStep(() => vJoyJobs?.RequestStop());
        CleanupStep(() => feedbackDelivery?.Dispose());
        CleanupStep(StopListening);
        CleanupStep(CloseExtensionModules);
        CleanupStep(() => moduleList.ItemsSource = null);
        CleanupStep(() => clientsList.ItemsSource = null);
        CleanupStep(() => filteredModules?.Dispose());
        filteredModules = null;
    }

    private void ToggleListening()
    {
        if (closed) return;
        error = null;
        if (receiver?.Snapshot().Listening == true)
        {
            StopListening();
        }
        else if (!TryNumber(port.Text, 1, 65535, out int value))
        {
            error = "UDP-порт должен быть в диапазоне 1–65535.";
        }
        else
        {
            StopListening();
            try
            {
                if (wheelModule.IsEnabled)
                    AttachWheel();
                if (pedalsModule.IsEnabled)
                    AttachPedals();
                receiver = new OscUdpReceiver(value, router, clientTraffic.Received);
                AdvertiseHost(receiver.Snapshot().Port);
                Preferences.Default.Set("OscPort", value);
                reports.Record("osc", "receiver.started");
            }
            catch (Exception exception)
            {
                reports.Failure("osc", "receiver.start-failed", exception);
                StopListening();
                error = $"Не удалось запустить приём OSC на порту {value}. {exception.Message}";
                notifications?.ShowNotification("Ошибка приёма OSC", error);
            }
        }

        ConfigureFeedback();
        Refresh();
    }

    private void AttachWheel()
    {
        var next = new WheelSession(CurrentSettings());
        try
        {
            wheelRegistration = router.Register(next, WheelAlias);
            session = next;
            wheelModule.SetError(null);
            pendingOutputs |= VJoyAxes.X;
        }
        catch
        {
            next.Dispose();
            throw;
        }
    }

    private void StopListening()
    {
        var previous = receiver;
        receiver = null;
        if (previous is not null) reports.Record("osc", "receiver.stopped");
        CleanupStep(() => previous?.Dispose());
        CleanupStep(() => AdvertiseHost(null));
        CleanupStep(DetachWheel);
        CleanupStep(DetachPedals);
        CleanupStep(SyncClients);
    }

    private void DetachWheel()
    {
        CancelArmedPreparation(VJoyAxes.X);
        wheelRegistration?.Dispose();
        wheelRegistration = null;
        session?.Dispose();
        session = null;
        pendingOutputs &= ~VJoyAxes.X;
        wheelDeviceId = null;
        previousCount = 0;
        frequency = 0;
        rateClock.Restart();
    }

    private void Refresh()
    {
        if (closed || activeSection is null || pageLifecycle?.ActivePage?.IsRendering != true)
            return;

        if (CurrentSection is WorkspaceSection.Clients or WorkspaceSection.ClientDetails)
        {
            RefreshFeedbackStatus();
            RefreshClientTraffic();
            return;
        }

        WheelSnapshot? snapshot = session?.Snapshot();
        PedalSnapshot? pedalSnapshot = pedals?.Snapshot();
        bool active = snapshot?.OutputActive == true;
        bool pedalsActive = pedalSnapshot?.OutputActive == true;
        if (CurrentSection == WorkspaceSection.Settings)
        {
            var input = receiver?.Snapshot();
            RefreshNetworkStatus(settingsNetworkStatus, input);
            port.IsEnabled = input?.Listening != true;
            device.IsEnabled = !active && !pedalsActive && !working;
            dllPath.IsEnabled = device.IsEnabled;
            prepare.IsEnabled = !working && GetInactiveOutputAxes(active, pedalsActive) != VJoyAxes.None;
            UpdateListenButton(settingsListen, input?.Listening == true);
            return;
        }

        bool wheelVisible = CurrentSection == WorkspaceSection.Dashboard
            ? wheelSlot is not null
            : ReferenceEquals(displayedModule, wheelModule);
        bool pedalsVisible = CurrentSection == WorkspaceSection.Dashboard
            ? pedalsSlot is not null
            : ReferenceEquals(displayedModule, pedalsModule);

        if (CurrentSection == WorkspaceSection.Dashboard)
        {
            var input = receiver?.Snapshot();
            UpdateListenButton(listen, input?.Listening == true);
            UpdateDashboardStatus(input, active, pedalsActive);
            if (dashboardDiagnostics?.IsVisible == true)
            {
                RefreshNetworkStatus(networkStatus, input);
                var routing = router.Snapshot();
                routingStatus.IsVisible = input?.Listening == true;
                routingStatus.TextColor = routing.DroppedDeliveries > 0 || routing.HandlerErrors > 0 ? Warning : Muted;
                routingStatus.Text = $"Макс. приём → обработчик: {routing.PeakQueueDelay.TotalMilliseconds:F1} мс · vJoy: {VJoyOutput.PeakWriteTime.TotalMilliseconds:F1} мс\n" +
                    $"Заменено старых значений: {routing.SupersededDeliveries:N0} · Пропущено: {routing.DroppedDeliveries:N0} · Ошибок: {routing.HandlerErrors:N0}" +
                    (routing.LastHandlerError is { } handlerError ? $"\n{handlerError}" : "");
                vJoyStatus.Text = vJoyError ?? vJoyMessage ?? "Ожидание настройки";
                vJoyStatus.TextColor = vJoyError is not null ? Warning : active || pedalsActive ? Accent : Muted;
                vJoyLibrary.Text = vJoyScan?.DllPath ?? "";
                vJoyLibrary.IsVisible = vJoyScan is not null;
                vJoyDevices.Text = DescribeDevices(vJoyScan, active, pedalsActive);
                vJoyDevices.IsVisible = vJoyScan?.DriverEnabled == true;
            }
        }

        if (wheelVisible)
            RefreshWheel(snapshot);
        if (pedalsVisible)
            RefreshPedals(pedalSnapshot);
    }

    private void RefreshNetworkStatus(Label statusLabel, OscReceiverSnapshot? input)
    {
        statusLabel.Text = error ?? (input switch
        {
            { Error: { } failure } => $"Приём UDP остановлен · {failure}",
            { Listening: true, LastSender: { } sender } =>
                $"UDP {input.Port} · {sender.IpAddress}:{sender.Port}\n" +
                $"Сообщений: {input.Messages:N0} · Пакетов: {input.Packets:N0}\n" +
                $"Последний адрес: {input.LastAddress ?? "—"} · Ошибки пакетов: {input.MalformedPackets:N0}",
            { Listening: true } => $"UDP {input.Port} · пакеты OSC не получены",
            _ => "Приём OSC отключён"
        });
        statusLabel.TextColor = error is not null || input?.Error is not null ? Warning
            : input?.LastSender is not null ? Accent : Muted;
    }

    private void RefreshWheel(WheelSnapshot? snapshot)
    {
        bool receiving = snapshot?.Fresh == true;
        bool calibrated = snapshot?.Calibrated == true;
        bool active = snapshot?.OutputActive == true;
        if (rateClock.Elapsed.TotalSeconds >= 1)
        {
            long count = snapshot?.Samples ?? 0;
            frequency = (count - previousCount) / rateClock.Elapsed.TotalSeconds;
            previousCount = count;
            rateClock.Restart();
        }
        sampleStatus.IsVisible = wheelModule.IsEnabled;
        sampleStatus.Text = receiving
            ? $"/accxyz · {snapshot!.Sender} · ≈ {frequency:F0} Гц"
            : "Нет сигнала /accxyz";
        if (snapshot is { RejectedSensorSamples: > 0 } sensor)
            sampleStatus.Text += $" · Отклонено: {sensor.RejectedSensorSamples:N0}";
        angle.Text = snapshot?.Angle is { } value ? $"{value:+0.0;-0.0;0.0}°" : "—°";
        axisValue.Text = calibrated && receiving ? $"{snapshot!.Position * 100:+0;-0;0}%" : "—%";
        sensorValues.Text = receiving ? $"X {snapshot!.X:F2}     Y {snapshot.Y:F2}     Z {snapshot.Z:F2}" : "X —     Y —     Z —";
        string? issue = snapshot?.Notice;
        notice.IsVisible = issue is not null || receiving && !calibrated;
        notice.Text = issue ?? "Требуется калибровка.";
        notice.SetDynamicResource(Label.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Warning));

        double position = snapshot?.Position ?? 0;
        if (gauge.Position != position || gauge.Active != active)
        {
            gauge.Position = position;
            gauge.Active = active;
            gaugeView.Invalidate();
        }
        calibrate.IsEnabled = receiving;
    }

    private void ShowAddresses()
    {
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                    item.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(item => item.GetIPProperties().UnicastAddresses
                    .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork &&
                                      !address.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    .Select(address => $"{address.Address} ({item.Name})"))
                .ToArray();

            localAddresses.Text = addresses.Length == 0
                ? "IPv4-адрес не найден"
                : "IPv4 ПК" + Environment.NewLine + string.Join(Environment.NewLine, addresses);
        }
        catch (NetworkInformationException)
        {
            localAddresses.Text = "IPv4 можно посмотреть в ipconfig.";
        }
    }

    private SteeringSettings CurrentSettings() =>
        new(Math.Round(lockDegrees.Value), Math.Round(deadZone.Value), Math.Round(smoothing.Value), invert.IsToggled);

    private void SaveSteeringSettings()
    {
        SteeringSettings value = CurrentSettings();
        session?.Configure(value);
        Preferences.Default.Set("LockDegrees", value.LockDegrees);
        Preferences.Default.Set("DeadZoneDegrees", value.DeadZoneDegrees);
        Preferences.Default.Set("SmoothingMs", value.SmoothingMs);
        Preferences.Default.Set("Invert", value.Invert);
    }

    private static bool TryNumber(string? text, int min, int max, out int number) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) &&
        number >= min && number <= max;

    private static Label Caption(string value = "")
    {
        var label = Ui.Text(value, UiTextRole.Secondary, UiColorRole.Muted);
        label.VerticalOptions = LayoutOptions.Center;
        return label;
    }

    private static Label Heading(string value, double size) =>
        Ui.Text(value, size, bold: true);

    private static Label MetricValue(double size)
    {
        var label = Ui.Text("", size, font: "Consolas");
        label.VerticalOptions = LayoutOptions.Center;
        return label;
    }

    private static Button MakeButton(string text, bool primary = false, string? glyph = null)
    {
        var button = Ui.Button(text, primary);
        if (glyph is not null) SetButtonGlyph(button, glyph);
        return button;
    }
    private static Entry MakeEntry(Keyboard keyboard) => Ui.Entry(keyboard: keyboard);
    private static Slider MakeSlider(double min, double max) => Ui.Slider(min, max, min);

    private static Picker MakeDevicePicker()
    {
        var picker = new Picker();
        picker.SetDynamicResource(Picker.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Text));
        picker.SetDynamicResource(Picker.FontSizeProperty, UiThemeManager.FontSizeKey(UiTextRole.Body));
        picker.SetDynamicResource(Picker.FontFamilyProperty, UiThemeManager.FontFamilyKey);
        return picker;
    }

    private View SliderField(string text, Slider slider, string unit)
    {
        var value = Caption($"{slider.Value:F0}{unit}");
        slider.ValueChanged += (_, args) =>
        {
            value.Text = $"{args.NewValue:F0}{unit}";
            SaveSteeringSettings();
        };
        SemanticProperties.SetDescription(slider, text);
        return Row(Field(text, slider), value);
    }

    private static View Field(string caption, View control)
    {
        SemanticProperties.SetDescription(control, caption);
        return new VerticalStackLayout { Spacing = 2, Children = { Caption(caption), control } };
    }

    private static Grid Row(View start, View end)
    {
        var items = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        items.Add(start, 0, 0);
        items.Add(end, 1, 0);
        return items;
    }

    private static Border Card(View content) => Ui.Card(content);

    private sealed class SteeringGauge : IDrawable
    {
        public double Position { get; set; }
        public bool Active { get; set; }
        public UiTheme Theme { get; set; } = DefaultPalette;

        public void Draw(ICanvas canvas, RectF area)
        {
            float left = area.Left + 12;
            float width = Math.Max(0, area.Width - 24);
            if (width == 0)
                return;
            float middle = area.Center.Y;
            float center = left + width / 2;
            float point = center + (float)Math.Clamp(Position, -1, 1) * width / 2;
            canvas.FillColor = Theme[UiColorRole.Overlay];
            canvas.FillRoundedRectangle(area.Left, middle - 12, area.Width, 24, 8);
            canvas.FillColor = Theme[UiColorRole.Border].WithAlpha(.72f);
            canvas.FillRoundedRectangle(left, middle - 2, width, 4, 2);
            for (int tick = 0; tick <= 8; tick++)
            {
                float x = left + width * tick / 8;
                canvas.FillRectangle(x - .5f, middle + 14, 1, tick % 4 == 0 ? 6 : 3);
            }
            var pointer = Theme[Active ? UiColorRole.Accent : UiColorRole.Muted];
            if (point != center)
            {
                canvas.FillColor = pointer.WithAlpha(.75f);
                canvas.FillRectangle(Math.Min(center, point), middle - 2, Math.Abs(point - center), 4);
            }
            canvas.FillColor = Theme[UiColorRole.Border];
            canvas.FillRoundedRectangle(center - 1, middle - 7, 2, 14, 1);
            canvas.FillColor = pointer.WithAlpha(.18f);
            canvas.FillCircle(point, middle, 10);
            canvas.FillColor = pointer;
            canvas.FillCircle(point, middle, 5);
        }
    }
}
