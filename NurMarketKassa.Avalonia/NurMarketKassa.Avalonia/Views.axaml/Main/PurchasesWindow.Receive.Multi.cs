using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-04 (видео клиента Umag, В7 «выбрать несколько товаров поставщика сразу»): в панели «Товары поставщика» — флажки, «Отметить все»
// и «Добавить выбранные (N)». Нажатие по самой строке работает как раньше — добавляет один товар.
public partial class PurchasesWindow
{
    /// <summary>Сколько товаров отмечается без вопроса.</summary>
    private const int ReceiveGoodsAskAbove = 100;

    private static string ReceiveGoodsExtra(CatalogProductTileVm? tile)
    {
        if (tile is null)
            return "";
        var sale = LocalCartService.ParsePrice(tile.PriceLine ?? "");
        return (sale > 0 ? " · " + T("продажа ", "сатуу ", "sale ", "satış ", "sotuv ") + sale.ToString("0.##", Ru) : "")
               + (string.IsNullOrWhiteSpace(tile.Barcode) ? "" : " · " + tile.Barcode);
    }

    /// <summary>Поиск панели и кнопки отметок — в один ряд: высота панели (и таблицы под ней) не меняется.</summary>
    private Control ReceiveGoodsSearchRow(ReceiveState s)
    {
        Button Make(Button b, string name)
        {
            b.Name = name;
            b.MinHeight = 40;
            b.Height = double.NaN;
            b.Padding = new Thickness(12, 4);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }

        s.GoodsCheckAll = Make(UiKit.Ghost(this, ""), "ReceiveGoodsCheckAll");
        s.GoodsCheckAll.Click += async (_, _) => await ReceiveGoodsCheckAllAsync(s).ConfigureAwait(true);
        s.GoodsAddChecked = Make(UiKit.Primary(this, ""), "ReceiveGoodsAddChecked");
        s.GoodsAddChecked.Click += async (_, _) => await ReceiveAddCheckedAsync(s).ConfigureAwait(true);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        row.Children.Add(s.GoodsSearch);
        Grid.SetColumn(s.GoodsCheckAll, 1);
        row.Children.Add(s.GoodsCheckAll);
        Grid.SetColumn(s.GoodsAddChecked, 2);
        row.Children.Add(s.GoodsAddChecked);
        ReceiveGoodsMarked(s);
        return row;
    }

    private CheckBox ReceiveGoodsCheck(ReceiveState s, SupplierGoodsRow r)
    {
        var check = new CheckBox
        {
            IsChecked = s.GoodsChecked.Contains(r.ProductId), Width = 40, MinWidth = 40, MinHeight = 40, Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "rcv-goods-check",
        };
        var name = T("Отметить", "Белгилөө", "Mark", "İşaretle", "Belgilash") + " " + r.Name;
        Avalonia.Automation.AutomationProperties.SetName(check, name);
        check.IsCheckedChanged += (_, _) =>
        {
            if (check.IsChecked == true)
                s.GoodsChecked.Add(r.ProductId);
            else
                s.GoodsChecked.Remove(r.ProductId);
            ReceiveGoodsMarked(s);
        };
        return check;
    }

    /// <summary>Подписи кнопок по числу отметок.</summary>
    private void ReceiveGoodsMarked(ReceiveState s)
    {
        if (s.GoodsAddChecked is null)
            return;
        var n = s.GoodsChecked.Count;
        s.GoodsCheckAll.Content = n > 0
            ? T("Снять отметки", "Белгилерди алуу", "Unmark all", "İşaretleri kaldır", "Belgilarni olish")
            : T("Отметить все", "Баарын белгилөө", "Mark all", "Tümünü işaretle", "Hammasini belgilash");
        s.GoodsAddChecked.Content = T($"Добавить выбранные ({n})", $"Тандалгандарды кошуу ({n})", $"Add selected ({n})", $"Seçilenleri ekle ({n})", $"Tanlanganlarni qo'shish ({n})");
        s.GoodsAddChecked.IsVisible = n > 0;
        s.GoodsAddChecked.IsEnabled = !s.GoodsAdding;
        Avalonia.Automation.AutomationProperties.SetName(s.GoodsCheckAll, s.GoodsCheckAll.Content as string);
        Avalonia.Automation.AutomationProperties.SetName(s.GoodsAddChecked, s.GoodsAddChecked.Content as string);
    }

    /// <summary>«Отметить все» — товары, показанные поиском; «Снять отметки» — все.</summary>
    private async Task ReceiveGoodsCheckAllAsync(ReceiveState s)
    {
        if (s.GoodsChecked.Count > 0)
            s.GoodsChecked.Clear();
        else
        {
            var shown = (s.GoodsList.ItemsSource as IEnumerable<SupplierGoodsRow>)?.ToList() ?? new List<SupplierGoodsRow>();
            if (shown.Count == 0)
                return;
            if (shown.Count > ReceiveGoodsAskAbove
                && (!await ConfirmAsync(T($"Отметить все показанные товары ({shown.Count})?", $"Көрсөтүлгөн товарлардын баарын ({shown.Count}) белгилейсизби?", $"Mark all shown products ({shown.Count})?",
                        $"Gösterilen tüm ürünler ({shown.Count}) işaretlensin mi?", $"Ko'rsatilgan barcha mahsulotlar ({shown.Count}) belgilansinmi?"),
                    T("Отметить", "Белгилөө", "Mark", "İşaretle", "Belgilash")).ConfigureAwait(true) || _receive != s))
                return;
            foreach (var row in shown)
                s.GoodsChecked.Add(row.ProductId);
        }
        ReceiveApplyGoodsFilter(s); // флажки строк — заново из отметок
        ReceiveGoodsMarked(s);
    }

    /// <summary>Все отмеченные — в приём по 1 (уже лежащий в приёме товар получает +1), порядок — как в панели.</summary>
    private async Task ReceiveAddCheckedAsync(ReceiveState s)
    {
        if (s.GoodsAdding || _receive != s)
            return;
        var rows = s.GoodsRows.Where(r => s.GoodsChecked.Contains(r.ProductId)).ToList();
        if (rows.Count == 0)
            return;
        s.GoodsAdding = true;
        ReceiveGoodsMarked(s);
        ReceivingLineVm? first = null;
        var added = 0;
        var failed = new List<string>();
        try
        {
            foreach (var row in rows)
            {
                ReceivingLineVm? line = s.Lines.FirstOrDefault(x => !x.IsBonus && string.Equals(x.ProductId, row.ProductId, StringComparison.OrdinalIgnoreCase));
                var fresh = line is null;
                if (fresh)
                {
                    line = await LineForProductAsync(row.ProductId, row.Name, row.Unit, 1, null).ConfigureAwait(true);
                    if (_receive != s)
                        return;
                    if (line is null)
                    {
                        failed.Add(row.Name);
                        continue; // отметка остаётся — можно нажать ещё раз
                    }
                    if (s.Lines.FirstOrDefault(x => !x.IsBonus && string.Equals(x.ProductId, line.ProductId, StringComparison.OrdinalIgnoreCase)) is { } raced)
                    {
                        line = raced;
                        fresh = false;
                    }
                }
                if (fresh)
                {
                    ReceiveInitLine(s, line!);
                    ReceivingListOrder.Place(s.Lines, line!);
                }
                else
                    line!.Quantity += 1;
                first ??= line;
                added++;
                s.GoodsChecked.Remove(row.ProductId);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Закупки: отмеченные товары поставщика добавлены не все ({ex.Message}).", "WARNING");
        }
        finally
        {
            s.GoodsAdding = false;
            if (_receive == s)
                ReceiveGoodsMarked(s);
        }
        if (_receive != s)
            return;
        s.RepeatGuard.Reset();
        s.AddedFromPanel = false; // дальше — количества добавленных строк, а не поиск панели
        s.SuggestBox.IsVisible = false;
        s.GoodsSearch.Text = "";
        ReceiveApplyGoodsFilter(s);
        ReceiveRender();
        if (failed.Count > 0)
            ReceiveMessage(T("Не удалось прочитать: ", "Окуу мүмкүн болгон жок: ", "Couldn't read: ", "Okunamadı: ", "O'qib bo'lmadi: ") + string.Join(", ", failed.Take(5))
                           + (failed.Count > 5 ? "…" : ""), warning: true);
        else
            ReceiveMessage(T($"Добавлено товаров: {added}. Впишите количество.", $"Кошулган товарлар: {added}. Санын жазыңыз.", $"Products added: {added}. Enter the quantities.",
                $"Eklenen ürün: {added}. Miktarları yazın.", $"Qo'shilgan mahsulotlar: {added}. Miqdorini kiriting."), notice: true);
        PosLogger.Log($"Закупки: добавлено отмеченных товаров поставщика — {added}, не прочитано — {failed.Count}.", "STOCK");
        if (first is not null)
        {
            ReceiveHighlight(s, first);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_receive == s && s.Lines.Contains(first))
                    ReceiveFocusCell(s, first);
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }
}
