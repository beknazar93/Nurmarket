using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Fiscal;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-14 (П0-1, ответ Умара 13.11 вечер): в «Истории чеков» под панелью действий — карточка «Фискальный чек (ККМ)»: статус «Пробит / Не пробит / Ошибка», ФД, ФМ, РН, ссылка QR,
/// у пробитого чека — замок «изменить нельзя — оформите возврат». Поля fiscal_* берутся из карточки чека сервера (<c>pos/sales/{id}/</c>), которая уже загружена для состава чека.
/// Карточка видна, только если сервер знает фискализацию и режим не «выключено» (FiscalSettings); иначе окно как раньше. В других местах (Продажи владельца) — тот же контрол.</summary>
public partial class ReceiptHistoryWindow
{
    private FiscalRequisitesCard? _fiscalCard;
    // 2026-12-04 (владелец): «Копия фискального чека» — отдельная кнопка в ряду документов, только у чека, пробитого в eKassa; прежняя «Печать» не менялась.
    private Button? _fiscalCopyButton;
    private IReadOnlyList<EkassaReceiptCopy.Doc> _fiscalDocs = Array.Empty<EkassaReceiptCopy.Doc>();

    /// <summary>Вызывается один раз из конструктора: кнопка копии — третьей в ряду «Товарный чек (A4) · Накладная» (отдельным рядом на 1024×600
    /// от чека оставалась полоска), карточка реквизитов — в конец панели.</summary>
    private void InitFiscal(Panel actions)
    {
        _fiscalCopyButton = new Button
        {
            Name = "FiscalCopyButton",
            IsVisible = false,
            MinHeight = 44,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 12.5,
            Padding = new Avalonia.Thickness(6, 4),
        };
        _fiscalCopyButton.Classes.Add("sec-outline");
        _fiscalCopyButton.Click += async (_, _) =>
        {
            if (_fiscalDocs.Count == 1)
                await PrintFiscalCopyAsync(_fiscalDocs[0]).ConfigureAwait(true);
        };
        if (DocReceiptButton.Parent is Grid docsRow)
        {
            DocReceiptButton.VerticalAlignment = DocWaybillButton.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch; // ряд одной высоты
            docsRow.ColumnDefinitions = DocsColumns(false);
            Grid.SetColumn(_fiscalCopyButton, 4);
            docsRow.Children.Add(_fiscalCopyButton);
        }
        _fiscalCard = new FiscalRequisitesCard();
        actions.Children.Add(_fiscalCard);
    }

    /// <summary>Колонки ряда документов; без копии — нулевой ширины (ряд выглядит как раньше).</summary>
    private static ColumnDefinitions DocsColumns(bool copy) => new(copy ? "*,8,*,8,*" : "*,8,*,0,0");

    private void HideFiscalCard()
    {
        _fiscalCard?.Clear();
        ShowFiscalCopy(Array.Empty<EkassaReceiptCopy.Doc>());
    }

    /// <summary>Карточка чека загружена — показать реквизиты (у чека из офлайн-очереди полей нет: «Не пробит», пока он не дошёл до сервера).</summary>
    private void ShowFiscalCard(JsonElement detail)
    {
        _fiscalCard?.Show(FiscalRequisites.Parse(detail), FiscalDocKind.Sale);
        ShowFiscalCopy(_selected is { Entry.IsLocal: false } ? EkassaReceiptCopy.Available(detail) : Array.Empty<EkassaReceiptCopy.Doc>());
    }

    /// <summary>Один пробитый документ — кнопка печатает сразу; есть фискальные возвраты — кнопка открывает выбор «продажа / возврат».</summary>
    private void ShowFiscalCopy(IReadOnlyList<EkassaReceiptCopy.Doc> docs)
    {
        _fiscalDocs = docs;
        if (_fiscalCopyButton is not { } button)
            return;
        var title = Tr.T("Копия фискального чека", "Фискалдык чектин көчүрмөсү", "Fiscal receipt copy", "Mali fiş kopyası", "Fiskal chek nusxasi");
        button.IsVisible = docs.Count > 0;
        if (button.Parent is Grid row)
            row.ColumnDefinitions = DocsColumns(docs.Count > 0);
        button.Content = new TextBlock { Text = docs.Count > 1 ? title + " ▾" : title, TextWrapping = Avalonia.Media.TextWrapping.Wrap, TextAlignment = Avalonia.Media.TextAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        button.Flyout = null;
        if (docs.Count < 2)
            return;
        var panel = new StackPanel { Spacing = 6, Width = 300 };
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.TopEdgeAlignedRight };
        foreach (var doc in docs)
        {
            var name = doc.ReturnId is null
                ? Tr.T("Чек продажи", "Сатуу чеги", "Sale receipt", "Satış fişi", "Sotuv cheki")
                : Tr.T("Чек возврата", "Кайтаруу чеги", "Return receipt", "İade fişi", "Qaytarish cheki") + (doc.Fd > 0 ? " · ФД " + doc.Fd : "");
            var item = new Button
            {
                Content = new TextBlock { Text = name, TextWrapping = Avalonia.Media.TextWrapping.Wrap, TextAlignment = Avalonia.Media.TextAlignment.Center },
                MinHeight = 44,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            item.Classes.Add("sec-outline");
            Avalonia.Automation.AutomationProperties.SetName(item, name);
            item.Click += async (_, _) =>
            {
                flyout.Hide();
                await PrintFiscalCopyAsync(doc).ConfigureAwait(true);
            };
            panel.Children.Add(item);
        }
        button.Flyout = flyout;
    }

    private async Task PrintFiscalCopyAsync(EkassaReceiptCopy.Doc doc)
    {
        if (_printing || _selected is not { Entry.IsLocal: false } row)
            return;

        _printing = true;
        ShowAction(Tr.T("Получаю фискальный чек с сервера…", "Фискалдык чек серверден алынууда…", "Getting the fiscal receipt from the server…", "Mali fiş sunucudan alınıyor…", "Fiskal chek serverdan olinmoqda…"), ok: true);
        try
        {
            var (text, problem) = await EkassaReceiptCopy.LoadAsync(row.Entry.Id, doc).ConfigureAwait(true);
            if (text is null)
            {
                ShowAction(problem ?? "", ok: false);
                return;
            }
            var error = await ReceiptHistoryService.PrintAsync(text).ConfigureAwait(true);
            ShowAction(error ?? Tr.T("Копия фискального чека напечатана.", "Фискалдык чектин көчүрмөсү басылып чыкты.", "The fiscal receipt copy has been printed.",
                "Mali fiş kopyası yazdırıldı.", "Fiskal chek nusxasi chop etildi."), ok: error is null);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: копия фискального чека не напечатана: {ex}", "PRINTER");
            ShowAction(Tr.T("Не удалось напечатать чек: ", "Чекти басып чыгаруу мүмкүн болгон жок: ", "Could not print the receipt: ", "Fiş yazdırılamadı: ", "Chekni chop etib bo'lmadi: ") + ServerOutageMonitor.PrintFailureText(ex), ok: false);
        }
        finally
        {
            _printing = false;
        }
    }
}
