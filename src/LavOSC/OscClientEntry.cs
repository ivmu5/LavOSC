using Laveyana.Maui.UI.State;

namespace Laveyana.LavOSC;

[ObservableObject]
internal sealed partial class OscClientEntry
{
    public OscClientEntry(ClientAccessRule rule, bool allowed)
    {
        Address = rule.Address;
        Update(rule, allowed);
    }

    public string Address { get; }
    [Observable] public partial bool Allowed { get; private set; }
    [Observable] public partial int FeedbackPort { get; private set; }
    [Observable] public partial bool FeedbackEnabled { get; private set; }

    [Computed(nameof(FormatFeedbackState), nameof(FeedbackEnabled), nameof(Allowed), nameof(FeedbackPort))]
    public partial string FeedbackState { get; }
    [Computed(nameof(FormatState), nameof(Allowed))]
    public partial string State { get; }
    [Computed(nameof(FormatAction), nameof(Allowed))]
    public partial string Action { get; }

    private string FormatFeedbackState() => FeedbackEnabled
        ? Allowed ? $"Отправка · UDP {FeedbackPort}" : "Отправка приостановлена"
        : "Отправка выключена";
    private string FormatState() => Allowed ? "Доступ разрешён" : "Доступ закрыт";
    private string FormatAction() => Allowed ? "Заблокировать" : "Разрешить";

    public void Update(ClientAccessRule settings, bool allowed)
    {
        using (this.BeginUpdate())
        {
            Allowed = allowed;
            FeedbackPort = settings.FeedbackPort;
            FeedbackEnabled = settings.FeedbackEnabled;
        }
    }
}
