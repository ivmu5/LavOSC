using Laveyana.LavOSC;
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

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
