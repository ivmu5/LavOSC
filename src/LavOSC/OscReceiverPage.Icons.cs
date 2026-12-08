using Microsoft.Maui.Controls;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    // Segoe MDL2 Assets is already used by the shared Windows chrome.
    // FontImageSource avoids fixed light/dark raster assets.
    private static class ActionGlyph
    {
        internal const string Back = "\uE72B", Close = "\uE711", Add = "\uE710",
            Copy = "\uE8C8", Save = "\uE74E", Refresh = "\uE72C", Info = "\uE946",
            Play = "\uE768", Stop = "\uE71A", Target = "\uE81E", Tools = "\uE90F",
            Modules = "\uE8FD", Clients = "\uE770", Settings = "\uE713",
            Network = "\uE968", Palette = "\uE790", Filter = "\uE71C",
            Collapse = "\uE70E", Unpin = "\uE77A", Check = "\uE73E", Shield = "\uEA18", Warning = "\uE7BA";
    }

    private static string? NavigationGlyph(string title) => title switch
    {
        "Модули" => ActionGlyph.Modules,
        "Клиенты" or "Доступ клиентов" or "Правила доступа" or "Настройки клиента" => ActionGlyph.Clients,
        "Настройки" or "Настройки и OSC" => ActionGlyph.Settings,
        "Оформление" => ActionGlyph.Palette,
        "Приём OSC" or "Управление" => ActionGlyph.Network,
        "vJoy" => ActionGlyph.Tools,
        "Фильтры" => ActionGlyph.Filter,
        "Информация" or "Отчёты" => ActionGlyph.Info,
        "Свернуть раздел" => ActionGlyph.Collapse,
        _ => null
    };

    private static void SetButtonGlyph(Button button, string glyph)
    {
        if (button.ImageSource is FontImageSource existing)
        {
            if (existing.Glyph != glyph) existing.Glyph = glyph;
            return;
        }
        var image = new FontImageSource
        {
            FontFamily = "Segoe MDL2 Assets",
            Glyph = glyph,
            Size = 16
        };
        // Follow the current button foreground, including theme changes and
        // primary actions. Never allocate new icons from the periodic refresh.
        image.SetBinding(FontImageSource.ColorProperty, new Binding(nameof(Button.TextColor), source: button));
        button.ImageSource = image;
        button.ContentLayout = new(Button.ButtonContentLayout.ImagePosition.Left, 6);
    }

    private static void UpdateListenButton(Button button, bool listening)
    {
        string text = listening ? "Остановить приём" : "Начать приём";
        if (button.Text != text) button.Text = text;
        SetButtonGlyph(button, listening ? ActionGlyph.Stop : ActionGlyph.Play);
    }
}
