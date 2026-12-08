namespace Laveyana.LavOSC;

internal enum WorkspaceSection { Dashboard, Modules, Clients, Settings, ModuleDetails, ClientDetails }

internal sealed record PageRoute(WorkspaceSection Section, string? Item = null);

internal static class OscWorkspaceDimensions
{
    internal const double Center = 720;
    internal const double MinimumRail = 200;
    internal const double MaximumRail = 280;
    internal const double Auxiliary = 88;
    internal const double Gap = 8;
}
