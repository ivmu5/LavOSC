using Laveyana.Maui.UI.Themes;
using System.ComponentModel;
using Microsoft.Maui.Controls;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private readonly Label discoveryStatus = Caption();
    private OscHostAdvertisement? advertisement;
    private Task advertisementUpdate = Task.CompletedTask;
    private int advertisementVersion;

    private void AdvertiseHost(int? port)
    {
        int version = ++advertisementVersion;
        if (port is null)
            discoveryStatus.IsVisible = false;
        advertisementUpdate = UpdateAdvertisementAsync(advertisementUpdate, version, port);
    }

    private async Task UpdateAdvertisementAsync(Task previous, int version, int? port)
    {
        try { await previous; }
        catch (Exception failure) { reports.Failure("osc", "discovery.previous-failed", failure); System.Diagnostics.Debug.WriteLine(failure); }
        if (version != advertisementVersion)
            return;

        try
        {
            var old = advertisement;
            advertisement = null;
            if (old is not null)
                await old.DisposeAsync();
            if (version != advertisementVersion || closed)
                return;

            discoveryStatus.IsVisible = port.HasValue;
            if (port is not int listeningPort)
                return;

            discoveryStatus.SetDynamicResource(Label.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Muted));
            discoveryStatus.Text = "Регистрация Zeroconf…";
            advertisement = new OscHostAdvertisement(listeningPort);
            await advertisement.WaitUntilRegisteredAsync();
            if (version == advertisementVersion && !closed)
                discoveryStatus.Text = "Обнаружение Zeroconf активно.";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            reports.Failure("osc", "discovery.failed", exception);
            if (version == advertisementVersion && !closed)
            {
                discoveryStatus.IsVisible = port.HasValue;
                discoveryStatus.SetDynamicResource(Label.TextColorProperty, UiThemeManager.ColorKey(UiColorRole.Warning));
                discoveryStatus.Text = $"Zeroconf недоступен. Возможно подключение по IP. {exception.Message}";
            }
        }
    }
}
