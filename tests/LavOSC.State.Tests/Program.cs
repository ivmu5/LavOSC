using Laveyana.LavOSC;
using Laveyana.LavOSC.Diagnostics;
using System.IO.Compression;
using System.Diagnostics.Tracing;
using Laveyana.Maui.UI.Core;
using Laveyana.Maui.UI.Layout;
using Laveyana.Maui.UI.Navigation;
using Laveyana.Maui.UI.Resources;
using Laveyana.Maui.UI.Scheduling;
using Laveyana.Maui.UI.State;
using Laveyana.Maui.UI.State.Collections;

// The subprocess branch deliberately triggers an unhandled managed exception
// in a disposable test process, never in the application or its test runner.
if (args is ["--diagnostics-crash-test", var crashDirectory])
{
    var crashBuffer = new UiDiagnosticBuffer(16);
    var crashJournal = new OscDiagnosticJournal(crashBuffer,
        new UiDiagnostics(TimeProvider.System, crashBuffer), crashDirectory);
    crashJournal.Start();
    crashJournal.Record("system", "test.before-crash");
    throw new InvalidOperationException("synthetic diagnostics test crash");
}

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
CheckDiagnostics().GetAwaiter().GetResult();
Console.WriteLine("LavOSC combined diagnostics checks passed.");
CheckUnhandledCrash().GetAwaiter().GetResult();
Console.WriteLine("LavOSC subprocess crash recovery checks passed.");

static async Task CheckUnhandledCrash()
{
    string directory = Path.Combine(Path.GetTempPath(), "lavosc-crash-" + Guid.NewGuid().ToString("N"));
    try
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing process path");
        var start = new System.Diagnostics.ProcessStartInfo(host)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(OscDiagnosticJournal).Assembly.Location);
        start.ArgumentList.Add("--diagnostics-crash-test");
        start.ArgumentList.Add(directory);
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        using var child = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Crash test did not start");
        var output = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await child.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); throw; }
        await Task.WhenAll(output, error);
        Require(child.ExitCode != 0, "synthetic unhandled exception was suppressed");
        Require(Directory.Exists(directory) && Directory.GetFiles(directory, "*.crash.json").Length == 1,
            "unhandled exception hook did not persist crash");
        var buffer = new UiDiagnosticBuffer(16);
        await using var recovered = new OscDiagnosticJournal(buffer, new UiDiagnostics(TimeProvider.System, buffer), directory);
        Require(recovered.ReadHistory(true).Contains("InvalidOperationException"), "unhandled crash not recoverable");
        Require(!File.ReadAllText(Directory.GetFiles(directory, "*.crash.json")[0]).Contains("synthetic diagnostics test crash"),
            "exception message escaped into report");
    }
    finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
}

static async Task CheckDiagnostics()
{
    string directory = Path.Combine(Path.GetTempPath(), "lavosc-diag-" + Guid.NewGuid().ToString("N"));
    try
    {
        var buffer = new UiDiagnosticBuffer(16);
        var shared = new UiDiagnostics(TimeProvider.System, buffer);
        await using (var journal = new OscDiagnosticJournal(buffer, shared, Path.Combine(directory, "events")))
        {
            journal.Start();
            shared.TryWrite("navigation", "library-event");
            journal.Record("osc", "receiver.started");
            try { throw new InvalidOperationException("PRIVATE 192.0.2.1 C:/private.dll"); }
            catch (Exception failure) { journal.Failure("ui", "test.crash", failure, fatal: true); }
            Require(journal.Checkpoint(), "checkpoint failed");
            Require(journal.ReadHistory(true).Contains("InvalidOperationException"), "crash absent in history");
            journal.Configure(false);
            int count = buffer.Capture().Count;
            journal.Record("osc", "disabled");
            shared.TryWrite("navigation", "disabled");
            Require(buffer.Capture().Count == count, "disabled capture accepted events");
            string zip = journal.Export(directory);
            using (var archive = ZipFile.OpenRead(zip))
            {
                string contents = string.Join("\n", archive.Entries.Select(entry =>
                {
                    using var reader = new StreamReader(entry.Open());
                    return reader.ReadToEnd();
                }));
                Require(contents.Contains("library-event") && contents.Contains("receiver.started"), "unified events absent");
                Require(contents.Contains("test.crash") && contents.Contains("InvalidOperationException"), "crash report absent");
                Require(!contents.Contains("PRIVATE") && !contents.Contains("192.0.2.1") &&
                    !contents.Contains("private.dll"), "private payload leaked");
            }
        }
        var reopenedBuffer = new UiDiagnosticBuffer(16);
        await using var reopened = new OscDiagnosticJournal(reopenedBuffer,
            new UiDiagnostics(TimeProvider.System, reopenedBuffer), Path.Combine(directory, "events"));
        Require(reopened.ReadHistory(true).Contains("test.crash") ||
            reopened.ReadHistory(true).Contains("InvalidOperationException"), "previous crash lost");
        reopened.Clear();
        Require(!reopened.ReadHistory(true).Contains("InvalidOperationException"), "clear retained crash");
    }
    finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
}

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
