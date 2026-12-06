using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Analytics;

/// <summary>06.12.2026 (владелец: «в аналитике оплата долга показать наличными или без наличными оплатили»): блок «Оплаты долгов за период» на вкладке
/// выручки и оплат — в кассе и в программе владельца. Плитки «Наличными / Безналом / Всего», подпись, откуда цифры и чего в них нет, и сами оплаты
/// строками. Только показ (<see cref="DebtRepaymentsReport"/>).</summary>
public sealed class DebtRepaymentsView : UserControl
{
    /// <summary>Строк на экране; больше — подпись «показаны N из M».</summary>
    private const int MaxRows = 200;

    private readonly StackPanel _body = new() { Spacing = 8 };

    public DebtRepaymentsView()
    {
        var title = Text(DebtRepaymentsReport.Title, 14, "BrushText");
        title.FontWeight = FontWeight.SemiBold;
        Content = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { title, _body } };
    }

    public void ShowLoading()
    {
        _body.Children.Clear();
        _body.Children.Add(Text(Tr.T("Загружаем оплаты долгов…", "Карыз төлөмдөрү жүктөлүүдө…", "Loading debt payments…", "Borç ödemeleri yükleniyor…", "Qarz to'lovlari yuklanmoqda…"), 12.5, "BrushTextSoft"));
    }

    public void Show(DebtRepaymentsReport report)
    {
        _body.Children.Clear();
        if (report.Source == DebtRepaySource.None)
        {
            _body.Children.Add(Text(report.SourceText, 12.5, "BrushWarning", "debt-pay-source"));
            return;
        }

        var tiles = new KpiTileGrid { MinTileWidth = 170, Spacing = 8, Margin = new Thickness(4, 0) }; // отступ как у карточек KpiCard — край последней плитки не уходит под полосу прокрутки
        tiles.Children.Add(Tile(DebtRepaymentsReport.CashLabel, report.Cash, "debt-pay-cash"));
        tiles.Children.Add(Tile(DebtRepaymentsReport.NonCashLabel, report.NonCash, "debt-pay-noncash"));
        if (report.Unknown != 0m)
            tiles.Children.Add(Tile(DebtRepaymentsReport.UnknownLabel, report.Unknown, "debt-pay-unknown"));
        tiles.Children.Add(Tile(DebtRepaymentsReport.TotalLabel, report.Total, "debt-pay-total"));
        _body.Children.Add(tiles);

        _body.Children.Add(Text(report.SourceText, 12.5, report.Source == DebtRepaySource.Server ? "BrushTextSoft" : "BrushWarning", "debt-pay-source"));
        if (report.PendingText.Length > 0)
            _body.Children.Add(Text(report.PendingText, 12.5, "BrushWarning", "debt-pay-pending"));
        if (report.ListWarning.Length > 0)
            _body.Children.Add(Text(report.ListWarning, 12.5, "BrushWarning", "debt-pay-list-warning"));

        if (report.Rows is not { } rows)
            return;
        if (rows.Count == 0)
        {
            if (report.Total == 0m)
                _body.Children.Add(Text(Tr.T("За выбранный период оплат долгов нет.", "Тандалган мезгилде карыз төлөмдөрү жок.", "No debt payments in the selected period.",
                    "Seçilen dönemde borç ödemesi yok.", "Tanlangan davrda qarz to'lovlari yo'q."), 12.5, "BrushTextSoft", "debt-pay-empty"));
            return;
        }

        var list = new StackPanel { Spacing = 0 };
        list.Children.Add(Row(
            Tr.T("Дата", "Күнү", "Date", "Tarih", "Sana"),
            report.Source == DebtRepaySource.Server
                ? Tr.T("Клиент / запись", "Кардар / жазуу", "Customer / record", "Müşteri / kayıt", "Mijoz / yozuv")
                : Tr.T("Клиент", "Кардар", "Customer", "Müşteri", "Mijoz"),
            Tr.T("Способ", "Ыкма", "Method", "Yöntem", "Usul"),
            Tr.T("Сумма", "Сумма", "Amount", "Tutar", "Summa"),
            header: true));
        foreach (var row in rows.Take(MaxRows))
        {
            list.Children.Add(Row(
                row.At?.ToString("dd.MM.yy HH:mm", CultureInfo.InvariantCulture) ?? "—",
                row.Client.Length > 0 ? row.Client : "—",
                WayText(row),
                MoneyText.Som(row.Amount),
                header: false));
        }
        var card = new Border { Child = list };
        card.Classes.Add("KpiCard");
        _body.Children.Add(card);
        if (rows.Count > MaxRows)
            _body.Children.Add(Text(Tr.T($"Показаны последние {MaxRows} из {rows.Count}. Суммы выше — по всем.", $"Акыркы {MaxRows} көрсөтүлдү, баары {rows.Count}. Жогорудагы суммалар — баары боюнча.",
                $"Showing the last {MaxRows} of {rows.Count}. Totals above cover all of them.", $"Son {MaxRows} gösteriliyor, toplam {rows.Count}. Yukarıdaki toplamlar tümünü kapsar.",
                $"Oxirgi {MaxRows} ta ko'rsatildi, jami {rows.Count}. Yuqoridagi summalar barchasi bo'yicha."), 12, "BrushTextSoft"));
    }

    private static string WayText(DebtRepayRow row) => row.Way switch
    {
        DebtPayWay.Cash => DebtRepaymentsReport.CashLabel,
        DebtPayWay.NonCash => DebtRepaymentsReport.NonCashLabel,
        _ => row.Method.Length > 0 ? DebtRepaymentsReport.UnknownLabel + " (" + row.Method + ")" : DebtRepaymentsReport.UnknownLabel,
    };

    private static Control Row(string date, string client, string way, string amount, bool header)
    {
        // Клиент занимает остаток и переносится; остальные колонки постоянной ширины — строки не наезжают и на 1024×600.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("112,*,150,130") };
        string[] values = [date, client, way, amount];
        for (var i = 0; i < values.Length; i++)
        {
            var cell = Text(values[i], header ? 12 : 13, header ? "BrushTextSoft" : "BrushText");
            cell.VerticalAlignment = VerticalAlignment.Center;
            if (i == 3)
                cell.TextAlignment = TextAlignment.Right;
            if (header)
                cell.FontWeight = FontWeight.SemiBold;
            if (i > 0)
                cell.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        var line = new Border { Child = grid, Padding = new Thickness(0, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
        line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
        return line;
    }

    private static Control Tile(string label, decimal value, string name)
    {
        var l = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        l.Classes.Add("sec-kpi-label");
        var v = new TextBlock { Text = MoneyText.Som(value), Name = name };
        v.Classes.Add("sec-kpi-value");
        var fit = new Viewbox { Child = v };
        fit.Classes.Add("sec-kpi-fit");
        var border = new Border { Child = new StackPanel { Spacing = 4, Children = { l, fit } } };
        border.Classes.Add("sec-kpi");
        return border;
    }

    private static TextBlock Text(string text, double size, string brush, string? name = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Name = name };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(brush));
        return block;
    }
}
