using System.Diagnostics;
using System.Diagnostics.Tracing;
using Laveyana.LavOSC.Diagnostics;
using Laveyana.LavOSC.Modules.Wheel;
using Laveyana.Maui.UI.Controls;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private readonly OscDiagnosticJournal reports;
    private long nextDiagnosticSample;
    private long lastHandlerErrors, lastMalformed;
    private bool receiverHadError;
    private bool reportsBusy;

    // Sampling is independent of page visibility, but never runs per OSC packet.
    private void SampleDiagnostics()
    {
        if (!reports.Enabled || closed) return;
        long now = Stopwatch.GetTimestamp();
        if (now < nextDiagnosticSample) return;
        nextDiagnosticSample = now + Stopwatch.Frequency * 5;
        var input = receiver?.Snapshot();
        var routing = router.Snapshot();
        reports.Metric("osc", "receiver.active", input?.Listening == true ? 1 : 0);
        bool receiverError = input?.Error is not null;
        if (receiverError && !receiverHadError) reports.Record("osc", "receiver.failed", EventLevel.Error);
        receiverHadError = receiverError;
        if (input is not null)
        {
            reports.Metric("osc", "packets.total", input.Packets);
            reports.Metric("osc", "messages.total", input.Messages);
            reports.Metric("osc", "malformed.total", input.MalformedPackets);
            if (input.MalformedPackets > lastMalformed)
                reports.Record("osc", "malformed.increased", EventLevel.Warning);
            lastMalformed = input.MalformedPackets;
        }
        else lastMalformed = 0;
        reports.Metric("osc", "routing.dropped", routing.DroppedDeliveries);
        reports.Metric("osc", "routing.handler-errors", routing.HandlerErrors);
        reports.Metric("osc", "routing.peak-ms", routing.PeakQueueDelay.TotalMilliseconds);
        if (routing.HandlerErrors > lastHandlerErrors)
            reports.Record("osc", "handler.failed", EventLevel.Error);
        lastHandlerErrors = routing.HandlerErrors;
        reports.Metric("vjoy", "write.peak-ms", VJoyOutput.PeakWriteTime.TotalMilliseconds);
        reports.Metric("vjoy", "wheel.active", session?.Snapshot().OutputActive == true ? 1 : 0);
        reports.Metric("vjoy", "pedals.active", pedals?.Snapshot().OutputActive == true ? 1 : 0);
        reports.Metric("system", "managed-bytes", GC.GetTotalMemory(false));
    }

    private View MakeReportSettings()
    {
        var enabled = Ui.Switch();
        enabled.IsToggled = reports.Enabled;
        var status = Caption();
        var history = MakeButton("Последние события", glyph: ActionGlyph.Info);
        var errors = MakeButton("История ошибок", glyph: ActionGlyph.Warning);
        var export = MakeButton("Сохранить ZIP", primary: true, glyph: ActionGlyph.Save);
        var clear = MakeButton("Очистить журнал", glyph: ActionGlyph.Close);
        var details = new Label { IsVisible = false, LineBreakMode = LineBreakMode.WordWrap };
        details.SetDynamicResource(Label.TextColorProperty,
            Laveyana.Maui.UI.Themes.UiThemeManager.ColorKey(Laveyana.Maui.UI.Themes.UiColorRole.Text));
        void SetBusy(bool busy)
        {
            reportsBusy = busy;
            enabled.IsEnabled = history.IsEnabled = errors.IsEnabled = export.IsEnabled = clear.IsEnabled = !busy;
        }

        async Task RunAsync(Func<Task> action)
        {
            if (reportsBusy || closed) return;
            SetBusy(true);
            try { await action(); }
            catch (Exception failure)
            {
                reports.Failure("reports", "operation.failed", failure);
                status.Text = "Операция не выполнена: " + failure.GetType().Name;
            }
            finally { SetBusy(false); }
        }

        enabled.Toggled += async (_, args) => await RunAsync(async () =>
        {
            await Task.Run(() => reports.Configure(args.Value));
            Preferences.Default.Set("DiagnosticsEnabled", reports.Enabled);
            status.Text = reports.Enabled ? "Сбор включён." : "Сбор отключён. Сохранённые данные остаются доступными.";
        });

        async Task ShowRecent(bool errorsOnly)
        {
            details.Text = await Task.Run(() => reports.ReadHistory(errorsOnly));
            details.IsVisible = true;
            status.Text = $"Перезаписано в буфере: {reports.OverwrittenCount}.";
            if (reports.StorageFailed) status.Text += " Ошибка сохранения журнала.";
        }

        history.Clicked += async (_, _) => await RunAsync(() => ShowRecent(false));
        errors.Clicked += async (_, _) => await RunAsync(() => ShowRecent(true));
        export.Clicked += async (_, _) => await RunAsync(async () =>
        {
            status.Text = "Подготовка отчёта…";
            notifications?.ShowNotification("Отчёты", "Подготовка диагностического архива.");
            string? path = null;
            // Windows native folder picker gives the user control of the destination.
            if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native)
                throw new InvalidOperationException("Window unavailable");
            var picker = new global::Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(native));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || closed) { status.Text = "Экспорт отменён."; return; }
            path = await Task.Run(() => reports.Export(folder.Path));
            status.Text = "Сохранён отчёт: " + Path.GetFileName(path);
            if (!closed) notifications?.ShowNotification("Отчёт сохранён", Path.GetFileName(path));
        });
        clear.Clicked += async (_, _) => await RunAsync(async () =>
        {
            if (!await DisplayAlertAsync("Очистить журнал?", "Будут удалены локальные события и записи сбоев. Экспортированные ZIP сохранятся.", "Очистить", "Отмена")) return;
            await Task.Run(reports.Clear);
            details.IsVisible = false;
            status.Text = "Журнал очищен.";
        });

        return Ui.Stack(10,
            Ui.Section("Сбор и хранение", Ui.SettingRow("Собирать диагностику", enabled),
                Caption("События LavOSC и библиотеки объединены. До 4096 последних событий на запуск, до 5 сохранённых запусков. Без IP-адресов, содержимого OSC и путей к файлам.")),
            Ui.Section("Просмотр", history, errors, details,
                Caption("Последние события и аварии текущего и предыдущих запусков. ZIP содержит полный сохранённый буфер.")),
            Ui.Section("Экспорт", Caption("Архив содержит технические события, сведения о версиях и стеки аварий без сообщений исключений."), export, status),
            Ui.Section("Очистка", clear));
    }
}
