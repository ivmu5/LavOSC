using Laveyana.LavOSC.Core;
using Laveyana.LavOSC.Diagnostics;
using Laveyana.Maui.UI.Core;
using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace Laveyana.LavOSC;

public sealed class LavOscApplication : Application
{
    private readonly IOscModule[] modules;
    private readonly UiScopeFactory scopes;
    private readonly OscDiagnosticJournal reports;

    public LavOscApplication(IEnumerable<IOscModule> modules, UiScopeFactory scopes, OscDiagnosticJournal reports)
    {
        this.modules = modules.ToArray();
        this.scopes = scopes;
        this.reports = reports;
        reports.Start();
        if (Microsoft.UI.Xaml.Application.Current is { } native)
            native.UnhandledException += OnNativeUnhandled;
    }

    private void OnNativeUnhandled(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        reports.Failure("ui", "winui.unhandled", args.Exception, fatal: true);
        // Do not set Handled: preserve the framework's failure policy.
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            var page = new OscReceiverPage(modules, reports);
            var window = new Window(page)
            {
                Title = "LavOSC", Width = 1280, Height = 790,
                MinimumWidth = 720, MinimumHeight = 520
            };
            var applicationScope = scopes.CreateApplication();
            page.AttachWorkspace(window, applicationScope);
            return window;
        }
        catch (Exception failure)
        {
            reports.Failure("system", "window.create-failed", failure, fatal: true);
            throw;
        }
    }
}
