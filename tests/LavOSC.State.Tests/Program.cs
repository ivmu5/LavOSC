using Laveyana.LavOSC;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Navigation;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.State;
using Laveyana.Maui.UI.State.Collections;

var module = new ModuleEntry("wheel", "Руль", "wheel.enabled", enabled: true);
Require(module.State == "Включён" && !module.HasError && !module.IsPinned, "initial module state");
var changes = new List<string?>();
((IObservableState)module).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
module.SetPinned(true);
Require(module.PinGlyph == "★" && changes.Contains(nameof(ModuleEntry.PinGlyph)), "computed pin state");
module.SetError("error");
Require(module.HasError && module.State == "Ошибка", "error overrides enabled state");
module.SetError(null);
Require(module.State == "Включён", "error recovery");
long revision = module.GetRevision();
module.SetEnabled(true);
Require(module.GetRevision() == revision, "no-op setter advanced revision");
var unavailable = new ModuleEntry("bad", "Bad", "bad.enabled", validationError: "invalid");
Require(!unavailable.Available && unavailable.HasError, "invalid module initialization");

var rule = new ClientAccessRule("127.0.0.1");
var client = new OscClientEntry(rule, false);
int observed = 0;
using var observer = client.Subscribe(_ =>
{
    Require(client.Allowed && client.FeedbackPort == 9999 && client.FeedbackEnabled, "partial client commit");
    Require(client.FeedbackState == "Отправка · UDP 9999", "computed client state");
    observed++;
});
client.Update(rule with { FeedbackPort = 9999, FeedbackEnabled = true }, true);
Require(observed == 1, "client update did not publish exactly one batch");
client.Update(rule with { FeedbackPort = 9999, FeedbackEnabled = true }, true);
Require(observed == 1, "unchanged client published a batch");

var source = new UiObservableCollection<ModuleEntry>([module, unavailable]);
using var view = new UiCollectionView<ModuleEntry>(source, new()
{
    Mode = UiCollectionViewMode.OnDemand,
    Filter = item => item.IsPinned
});
view.Refresh();
Require(view.Count == 1 && ReferenceEquals(view[0], module), "initial projection");
var id = view.GetEntry(0).Id;
view.Refresh();
Require(view.GetEntry(0).Id == id, "projection lost row identity");
module.SetPinned(false);
view.Refresh();
Require(view.Count == 0, "unpinned module remained in projection");
Console.WriteLine("LavOSC observable state checks passed.");
CheckJobLifetime().GetAwaiter().GetResult();
Console.WriteLine("LavOSC job lifetime checks passed.");
CheckWorkspace();
Console.WriteLine("LavOSC route and workspace geometry checks passed.");

static void CheckWorkspace()
{
    var route = new UiPageKey<PageRoute>("lavosc.section");
    var wheel = route.At(new(WorkspaceSection.ModuleDetails, "wheel"));
    Require(wheel.Equals(route.At(new(WorkspaceSection.ModuleDetails, "wheel"))), "module identity is unstable");
    Require(!wheel.Equals(route.At(new(WorkspaceSection.ModuleDetails, "pedals"))), "distinct modules share a route");
    Require(!wheel.Equals(route.At(new(WorkspaceSection.ClientDetails, "wheel"))), "different section types share a route");

    UiWorkspaceLayout Measure(double width, bool allowRails = true) => UiWorkspaceLayout.Measure(width,
        OscWorkspaceDimensions.Center, OscWorkspaceDimensions.MinimumRail, OscWorkspaceDimensions.MaximumRail,
        OscWorkspaceDimensions.Auxiliary, OscWorkspaceDimensions.Gap, allowRails);
    var compact = Measure(1135);
    Require(!compact.HasRails && !compact.HasAuxiliary && compact.ContentWidth == 720, "compact boundary");
    var medium = Measure(1136);
    Require(medium.HasRails && !medium.HasAuxiliary && medium.RailWidth == 200, "context rail boundary");
    Require(!Measure(1327).HasAuxiliary, "auxiliary rails admitted too early");
    var wide = Measure(1328);
    Require(wide.HasAuxiliary && wide.RailWidth == 200 && wide.ContentX == 304, "five-zone boundary");
    Require(!Measure(1800, false).HasRails, "portrait policy");
    Require(Measure(600).ContentWidth == 600, "small viewport center overflow");
}

static async Task CheckJobLifetime()
{
    var key = new UiKey<UiResourceGroup>("vjoy-test");
    using var coordinator = new UiResourceCoordinator(new UiResourceProfile(new(1, 1, 1)));
    await using var scheduler = new UiJobScheduler(coordinator, capacity: 4);
    await using var group = scheduler.CreateGroup(key);
    var options = new UiJobOptions(new(key, MinimumCpu: 1, PreferredCpu: 1,
        MaximumCpu: 1, Reads: 1, Writes: 1), UiJobExecution.Serial);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var first = group.Submit<int>(options, async context =>
    {
        started.TrySetResult();
        try { await Task.Delay(Timeout.InfiniteTimeSpan, context.Stopping); }
        finally { released.TrySetResult(); }
        return 1;
    });
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var second = group.Submit<int>(options, context =>
    {
        Require(released.Task.IsCompleted, "serial job acquired before predecessor cleanup");
        return ValueTask.FromResult(2);
    });
    first.RequestCancellation();
    var cancelled = await first.WaitAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Require(cancelled.Status == UiResultStatus.Cancelled, "cancelled job reported success");
    var completed = await second.WaitAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Require(completed.TryGetValue(out int value) && value == 2, "resource lease not reused");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
