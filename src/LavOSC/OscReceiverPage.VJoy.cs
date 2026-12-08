using Laveyana.LavOSC.Modules.Pedals;
using Laveyana.LavOSC.Modules.Wheel;
using Microsoft.Maui.Storage;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.Notifications;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    internal static readonly UiKey<UiResourceGroup> VJoyWork = new("lavosc.vjoy");
    private UiJobGroup? vJoyJobs;
    private UiJobNotificationAdapter? jobCards;
    private Task activePreparation = Task.CompletedTask;
    private long preparationGeneration;
    private UiJobHandle<VJoyPreparation>? preparationJob;
    private VJoyAxes armedPreparation;

    private void CancelArmedPreparation(VJoyAxes axes)
    {
        if ((armedPreparation & axes) != 0)
        {
            ++preparationGeneration;
            preparationJob?.RequestCancellation();
        }
    }

    private VJoyAxes GetInactiveOutputAxes() => GetInactiveOutputAxes(
        session?.Snapshot().OutputActive == true, pedals?.Snapshot().OutputActive == true);

    private VJoyAxes GetInactiveOutputAxes(bool wheelActive, bool pedalsActive) =>
        (wheelModule.IsEnabled && !wheelActive ? VJoyAxes.X : VJoyAxes.None) |
        (pedalsModule.IsEnabled && !pedalsActive ? VJoyAxes.Pedals : VJoyAxes.None);

    private async Task ConnectReadyOutputAsync()
    {
        if (working || closed || vJoyJobs is null || pendingOutputs == VJoyAxes.None)
            return;

        VJoyAxes axes = VJoyAxes.None;
        if ((pendingOutputs & VJoyAxes.X) != 0 &&
            session?.Snapshot() is { Fresh: true, Calibrated: true, OutputActive: false })
            axes = VJoyAxes.X;
        else if ((pendingOutputs & VJoyAxes.Pedals) != 0 &&
            pedals?.Snapshot() is { Sender: not null, OutputActive: false })
            axes = VJoyAxes.Pedals;

        if (axes == VJoyAxes.None)
            return;
        pendingOutputs &= ~axes;
        await PrepareVJoyAsync(arm: true, axes);
    }

    private Task PrepareVJoyAsync(bool arm, VJoyAxes axes)
    {
        if (working || closed || vJoyJobs is null || axes == VJoyAxes.None)
            return Task.CompletedTask;

        activePreparation = PrepareVJoyCoreAsync(vJoyJobs, arm, axes);
        return activePreparation;
    }

    private async Task PrepareVJoyCoreAsync(UiJobGroup jobs, bool arm, VJoyAxes axes)
    {

        WheelSession? currentWheel = session;
        PedalSession? currentPedals = pedals;
        bool wheelActive = currentWheel?.Snapshot().OutputActive == true;
        bool pedalsActive = currentPedals?.Snapshot().OutputActive == true;
        if ((axes == VJoyAxes.X && wheelActive) || (axes == VJoyAxes.Pedals && pedalsActive))
            return;

        bool SessionIsCurrent() => axes switch
        {
            VJoyAxes.X => currentWheel is not null && ReferenceEquals(session, currentWheel),
            VJoyAxes.Pedals => currentPedals is not null && ReferenceEquals(pedals, currentPedals),
            _ => false
        };
        if (arm && !SessionIsCurrent())
            return;

        int? sharedId = axes == VJoyAxes.X && pedalsActive ? pedalDeviceId :
            axes == VJoyAxes.Pedals && wheelActive ? wheelDeviceId : null;
        bool allowSystemChanges = !arm || autoSetup.IsToggled;
        var options = new VJoySetupOptions(dllPath.Text, Math.Max(0, device.SelectedIndex),
            sharedId ?? preparedDeviceId ?? Preferences.Default.Get("VJoyDevice", 0), axes,
            AllowDeviceCreation: allowSystemChanges && !wheelActive && !pedalsActive,
            AllowDriverRecovery: allowSystemChanges);

        reports.Record("vjoy", arm ? "output.prepare" : "device.prepare");
        working = true;
        armedPreparation = arm ? axes : VJoyAxes.None;
        vJoyError = null;
        vJoyMessage = "Поиск установленного vJoy…";
        Refresh();
        long generation = ++preparationGeneration;
        // Never return a disposable native output through UiResult: the scheduler
        // may discard a successful callback value if cancellation wins at completion.
        // This local has one worker writer; the UI reads it only after joining the job.
        VJoyOutput? pending = null;
        UiJobHandle<VJoyPreparation>? job = null;
        bool tracked = false;
        try
        {
            var progress = new Progress<VJoyProgress>(update =>
            {
                if (closed || !working || generation != preparationGeneration)
                    return;
                vJoyMessage = update.Message;
                vJoyScan = update.Scan;
                Refresh();
            });

            var request = new UiResourceRequest(VJoyWork, MinimumCpu: 1, PreferredCpu: 1,
                MaximumCpu: 1, Reads: 1, Writes: 1, Priority: UiResourcePriority.AboveNormal)
                { WaitForProfileChanges = false };
            preparationJob = job = jobs.Submit<VJoyPreparation>(new UiJobOptions(request, UiJobExecution.Serial), async context =>
            {
                await context.CheckpointAsync();
                var prepared = await VJoySetup.PrepareAsync(options, progress, context.Stopping).ConfigureAwait(false);
                // Pausing is cooperative. Never suspend halfway through an elevated
                // driver configuration operation or hold a native output while paused.
                await context.CheckpointAsync();
                if (arm)
                {
                    context.Stopping.ThrowIfCancellationRequested();
                    pending = VJoyOutput.Connect((uint)prepared.Id, prepared.Scan.DllPath, axes);
                }
                return prepared;
            });

            try
            {
                tracked = jobCards?.TryTrack(job, arm ? "Подготовка выхода vJoy" : "Подготовка vJoy",
                    VJoyOutput.FormatAxes(axes)) == true;
            }
            catch (Exception failure)
            {
                System.Diagnostics.Debug.WriteLine(failure);
            }

            // Do not cancel the wait independently: a late native acquisition must
            // always be observed and cleaned up before this operation is released.
            var result = await job.WaitAsync();
            if (closed || generation != preparationGeneration)
                return;
            if (result.Status == UiResultStatus.Cancelled)
            {
                reports.Record("vjoy", "prepare.cancelled");
                vJoyMessage = "Подготовка vJoy отменена.";
                if (!tracked) notifications?.ShowNotification("vJoy", vJoyMessage);
                return;
            }
            if (!result.TryGetValue(out var prepared))
                throw new InvalidOperationException(result.Error?.Message ?? "Не удалось подготовить vJoy.");

            reports.Record("vjoy", "device.prepared");
            vJoyScan = prepared.Scan;
            preparedDeviceId = prepared.Id;
            vJoyMessage = prepared.Created ? $"Создано устройство №{prepared.Id} · оси X, Y, Z" :
                $"Подготовлено устройство №{prepared.Id} · {VJoyOutput.FormatAxes(axes)}";

            if (!arm)
            {
                pendingOutputs |= GetInactiveOutputAxes();
                if (!tracked) notifications?.ShowNotification("vJoy", vJoyMessage);
                return;
            }
            if (!SessionIsCurrent())
                return;

            // Transfer ownership only when the session actually invokes the
            // acquisition delegate. A session that rejects the output leaves
            // the pending handle owned by this operation.
            VJoyOutput TakeOutput()
            {
                var output = pending ?? throw new InvalidOperationException("Выход vJoy не подготовлен.");
                pending = null;
                return output;
            }

            if (axes == VJoyAxes.X)
            {
                currentWheel!.EnableOutput(TakeOutput);
                if (!currentWheel.Snapshot().OutputActive)
                    throw new InvalidOperationException(currentWheel.Snapshot().Notice ?? "Руль не подключён к vJoy.");
                wheelDeviceId = prepared.Id;
                wheelModule.SetError(null);
            }
            else
            {
                currentPedals!.EnableOutput(TakeOutput);
                if (!currentPedals.Snapshot().OutputActive)
                    throw new InvalidOperationException("Педали не подключены к vJoy.");
                pedalDeviceId = prepared.Id;
                pedalsModule.SetError(null);
            }

            vJoyMessage = $"Устройство №{prepared.Id} · {VJoyOutput.FormatAxes(axes)}";
            reports.Record("vjoy", "output.connected");
            Preferences.Default.Set("VJoyDevice", prepared.Id);
            if (!tracked) notifications?.ShowNotification("vJoy подключён", vJoyMessage);
        }
        catch (Exception exception)
        {
            reports.Failure("vjoy", "prepare.failed", exception);
            if (closed || generation != preparationGeneration) return;
            vJoyError = exception.Message;
            if (arm && SessionIsCurrent())
                (axes == VJoyAxes.X ? wheelModule : pedalsModule).SetError(exception.Message);
            // A successful driver job can still fail when attached to a session.
            // Report that failure separately rather than hiding it behind a green card.
            if (!tracked || job?.Snapshot.Status == UiJobStatus.Succeeded)
                notifications?.ShowNotification("Ошибка vJoy", exception.Message);
        }
        finally
        {
            try { pending?.Dispose(); }
            finally
            {
                preparationJob = null;
                armedPreparation = VJoyAxes.None;
                working = false;
                if (!closed) Refresh();
            }
        }
    }

    private void ClearPreparedDevice()
    {
        ++preparationGeneration;
        preparationJob?.RequestCancellation();
        preparedDeviceId = null;
        vJoyError = null;
        vJoyMessage = null;
        vJoyScan = null;
        pendingOutputs |= GetInactiveOutputAxes();
        Refresh();
    }

    private string DescribeDevices(VJoyScan? scan, bool wheelActive, bool pedalsActive)
    {
        if (scan?.DriverEnabled != true)
            return "";

        var devices = scan.Devices.Where(item => item.State != VJoyDeviceState.Missing).Select(item =>
        {
            VJoyAxes leased = (wheelActive && item.Id == wheelDeviceId ? VJoyAxes.X : VJoyAxes.None) |
                (pedalsActive && item.Id == pedalDeviceId ? VJoyAxes.Pedals : VJoyAxes.None);
            string status = leased != VJoyAxes.None ? $"передача · {VJoyOutput.FormatAxes(leased)}" : item.State switch
            {
                VJoyDeviceState.Free => "свободно при проверке",
                VJoyDeviceState.Owned or VJoyDeviceState.Busy => "занято при проверке",
                _ => "состояние неизвестно"
            };
            string axes = item.Axes == VJoyAxes.None ? "оси недоступны" : $"оси {VJoyOutput.FormatAxes(item.Axes)}";
            return $"№{item.Id} · {status} · {axes}";
        }).ToArray();
        return devices.Length == 0 ? "Виртуальные устройства отсутствуют" : string.Join(Environment.NewLine, devices);
    }
}
