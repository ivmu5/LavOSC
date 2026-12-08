using Laveyana.LavOSC.Core;
using Laveyana.Maui.UI.Core;
using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace Laveyana.LavOSC;

public sealed class LavOscApplication : Application
{
    private readonly IOscModule[] modules;
    private readonly UiScopeFactory scopes;

    public LavOscApplication(IEnumerable<IOscModule> modules, UiScopeFactory scopes)
    {
        this.modules = modules.ToArray();
        this.scopes = scopes;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = new OscReceiverPage(modules);
        var window = new Window(page)
        {
            Title = "LavOSC", Width = 1120, Height = 790,
            MinimumWidth = 720, MinimumHeight = 520
        };
        var applicationScope = scopes.CreateApplication();
        page.AttachWorkspace(window, applicationScope);
        return window;
    }
}
