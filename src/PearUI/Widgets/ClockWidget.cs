using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using PearUI.Core;

namespace PearUI.Widgets;

/// <summary>
/// The time in large digits, in 12- or 24-hour form (Settings, Clock24Hour, shared with the menu bar). Small adds the weekday;
/// Medium adds the full date. Reading order: the time, then the day.
/// </summary>
internal sealed class ClockWidget : WidgetContent
{
    private readonly TextBlock _day;
    private readonly Run _time = new(), _ampm = new();
    private string _shown;

    public override string Kind => "Clock";

    public ClockWidget(string size) : base(size)
    {
        _day = Label(IsMedium ? 15 : 13, FontWeights.SemiBold, "Brush.SecondaryText");
        _day.VerticalAlignment = VerticalAlignment.Top;

        var time = Label(IsMedium ? 72 : 46, FontWeights.SemiBold, display: true);
        time.TextTrimming = TextTrimming.None;
        _ampm.FontSize = IsMedium ? 22 : 16;
        _ampm.SetResourceReference(TextElement.ForegroundProperty, "Brush.SecondaryText");
        time.Inlines.Add(_time);
        time.Inlines.Add(_ampm);

        var root = new Grid { Margin = new Thickness(Pad) };
        root.Children.Add(_day);
        root.Children.Add(Fit(time));
        Root = root;
    }

    public override void Update(DateTime now)
    {
        var c = CultureInfo.CurrentCulture;
        bool h24 = SettingsStore.Current.Clock24Hour;
        string time = now.ToString(h24 ? "HH:mm" : "h:mm", c);
        string ampm = h24 ? "" : now.ToString("tt", c);
        string date = now.ToString("dddd", c) + ", " + now.ToString(c.DateTimeFormat.MonthDayPattern, c);
        string day = IsMedium ? date : now.ToString("dddd", c);

        string key = time + "|" + ampm + "|" + day;
        if (key == _shown) return;
        _shown = key;

        _time.Text = time;
        _ampm.Text = ampm.Length > 0 ? " " + ampm : "";
        _day.Text = day;
        AccessibleName = Loc.F("Clock widget, {0}, {1}", ampm.Length > 0 ? time + " " + ampm : time, date);
    }
}
