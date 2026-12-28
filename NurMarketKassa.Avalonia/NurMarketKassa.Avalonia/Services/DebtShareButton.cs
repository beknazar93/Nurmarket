using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-28, владелец: «Поделиться долгом нужно рядом с клиентом» — значок сразу справа от имени клиента (строка «Долгов»,
/// строка списка клиентов и шапка его карточки). Открывает <see cref="DebtShareWindow"/>; телефон не обязателен — текст можно
/// скопировать или отправить через Telegram.</summary>
internal sealed class DebtShareButton : Button
{
    // Значок «поделиться» (Material Icons, Apache 2.0), поле 24×24.
    private const string IconPath =
        "M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11c.54.5 1.25.81 2.04.81 1.66 0 3-1.34 3-3s-1.34-3-3-3-3 1.34-3 3c0 .24.04.47.09.7L8.04 9.81C7.5 9.31 6.79 9 6 9c-1.66 0-3 1.34-3 3s1.34 3 3 3c.79 0 1.5-.31 2.04-.81l7.12 4.16c-.05.21-.08.43-.08.65 0 1.61 1.31 2.92 2.92 2.92 1.61 0 2.92-1.31 2.92-2.92s-1.31-2.92-2.92-2.92z";

    private string _clientId = "";
    private string _name = "";
    private string? _phone;

    protected override Type StyleKeyOverride => typeof(Button);

    public DebtShareButton()
    {
        Width = 40; // цель нажатия 40
        Height = 40;
        MinWidth = 40;
        MinHeight = 40;
        Padding = new Thickness(0);
        Margin = new Thickness(6, 0, 0, 0);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Classes.Add("sec-outline");
        var icon = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(IconPath), Width = 18, Height = 18, Stretch = Stretch.Uniform };
        icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, this.GetObservable(ForegroundProperty));
        Content = icon;
        Describe();
        Click += async (_, e) =>
        {
            e.Handled = true; // строка клиента — сама кнопка: её нажатие не должно открывать карточку
            await OpenAsync().ConfigureAwait(true);
        };
    }

    public void Update(string clientId, string name, string? phone)
    {
        _clientId = clientId ?? "";
        _name = name ?? "";
        _phone = phone;
        IsEnabled = _clientId.Length > 0;
        Describe();
    }

    /// <summary>Строка списка клиентов: кому принадлежит кнопка — по строке (строки переиспользуются виртуализацией).</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ClientRow row)
            Update(row.Id, row.FullName, row.Phone);
    }

    private void Describe()
    {
        var title = Tr.T("Поделиться долгом", "Карызды бөлүшүү", "Share the debt", "Borcu paylaş", "Qarzni ulashish");
        ToolTip.SetTip(this, title);
        Avalonia.Automation.AutomationProperties.SetName(this, title + (_name.Length > 0 ? " — " + _name : ""));
    }

    private async Task OpenAsync()
    {
        if (_clientId.Length == 0 || !TariffGate.CanUseDebts)
            return;
        try
        {
            var window = new DebtShareWindow(_clientId, _name, _phone);
            await PosDialogHost.ShowModalAsync(window, TopLevel.GetTopLevel(this) as Window).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги: окно «Поделиться» не открылось ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }
}

/// <summary>2026-12-28: имя клиента и значок сразу справа от него. Первый ребёнок (имя) переносится в ширине, оставшейся после значка, —
/// в StackPanel он бы не переносился, в Grid со «*» значок уезжал бы к правому краю колонки.</summary>
internal sealed class NameWithIconPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2)
            return base.MeasureOverride(availableSize);
        var name = Children[0];
        var icon = Children[1];
        icon.Measure(Size.Infinity);
        name.Measure(new Size(Math.Max(0, availableSize.Width - icon.DesiredSize.Width), availableSize.Height));
        return new Size(name.DesiredSize.Width + icon.DesiredSize.Width, Math.Max(name.DesiredSize.Height, icon.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2)
            return base.ArrangeOverride(finalSize);
        var name = Children[0];
        var icon = Children[1];
        var width = Math.Min(name.DesiredSize.Width, Math.Max(0, finalSize.Width - icon.DesiredSize.Width));
        name.Arrange(new Rect(0, (finalSize.Height - name.DesiredSize.Height) / 2, width, name.DesiredSize.Height));
        icon.Arrange(new Rect(width, (finalSize.Height - icon.DesiredSize.Height) / 2, icon.DesiredSize.Width, icon.DesiredSize.Height));
        return finalSize;
    }
}
