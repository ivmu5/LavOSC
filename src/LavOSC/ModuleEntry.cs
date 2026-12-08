using Laveyana.LavOSC.Core;
using Laveyana.Maui.UI.State;

namespace Laveyana.LavOSC;

[ObservableObject]
internal sealed partial class ModuleEntry
{
    public ModuleEntry(string name, string title, string enabledKey,
        bool enabled = false, bool pinned = false, IOscModule? extension = null, string? validationError = null,
        bool supportsFeedback = false)
    {
        Name = name;
        Title = title;
        EnabledKey = enabledKey;
        Extension = extension;
        Available = validationError is null;
        SupportsFeedback = supportsFeedback || extension is IOscFeedbackSource;
        using (this.BeginUpdate())
        {
            IsEnabled = enabled;
            IsPinned = pinned;
            Error = validationError;
        }
    }

    public string Name { get; }
    public string Title { get; }
    public string Address => $"/{Name}";
    public string EnabledKey { get; }
    public string PinnedKey => $"OscModulePinned.{Name}";
    public string FeedbackKey => $"OscModuleFeedback.{Name}";
    public IOscModule? Extension { get; }
    public IDisposable? Registration { get; set; }
    public bool Available { get; }
    public bool SupportsFeedback { get; }

    [Observable] public partial bool FeedbackEnabled { get; private set; }
    [Observable] public partial bool IsEnabled { get; private set; }
    [Observable] public partial bool IsPinned { get; private set; }
    [Observable] public partial string? Error { get; private set; }

    [Computed(nameof(FormatPinAction), nameof(IsPinned))]
    public partial string PinAction { get; }
    [Computed(nameof(FormatPinGlyph), nameof(IsPinned))]
    public partial string PinGlyph { get; }
    [Computed(nameof(FormatState), nameof(Error), nameof(IsEnabled))]
    public partial string State { get; }
    [Computed(nameof(GetHasError), nameof(Error))]
    public partial bool HasError { get; }

    private string FormatPinAction() => IsPinned ? "Убрать с главной" : "На главный экран";
    private string FormatPinGlyph() => IsPinned ? "★" : "☆";
    private string FormatState() => Error is not null ? "Ошибка" : IsEnabled ? "Включён" : "Выключен";
    private bool GetHasError() => Error is not null;

    public bool Matches(string query, bool onlyPinned) => (!onlyPinned || IsPinned) &&
        (Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
         Address.Contains(query, StringComparison.OrdinalIgnoreCase));

    public void SetEnabled(bool value) => IsEnabled = value;
    public void SetPinned(bool value) => IsPinned = value;
    public void SetError(string? value) => Error = value;
    public void SetFeedback(bool value) => FeedbackEnabled = value;
}
