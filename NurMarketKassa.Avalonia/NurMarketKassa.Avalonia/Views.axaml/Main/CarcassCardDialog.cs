using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса», п. 4): карточка туши. Сверху — «Туша №N», статус, куплено / разделено / отходы; таблица категорий (вес, продано, остаток, выручка); владельцу и администратору —
/// деньги: сумма закупки, выручка, себестоимость проданного, дополнительные расходы (разделка, доставка…: сумма и комментарий — добавляются здесь и пишутся в журнал туш), текущая прибыль
/// (выручка − себестоимость проданного − расходы) и чистая прибыль «по факту» (выручка − закупка туши − расходы; итог, когда туша распродана). Кассир видит только вес и остатки.</summary>
public sealed class CarcassCardDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => CarcassUi.T(ru, ky, en, tr, uz);

    private readonly string _id;
    private readonly Func<CancellationToken, Task<CarcassStat?>> _reload;
    private readonly string _incompleteNote;
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly TextBox _amount = CarcassUi.Box(T("Сумма, сом", "Сумма, сом", "Amount, som", "Tutar, som", "Summa, so'm"), "carcass-expense-amount", right: true);
    private readonly TextBox _comment = CarcassUi.Box(T("Комментарий", "Комментарий", "Comment", "Yorum", "Izoh"), "carcass-expense-comment", right: false);
    private readonly TextBlock _error = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly CarcassInfoFields _info = new("carcass-card"); // 2026-12-18: вид, название, дата поступления (правит владелец / администратор)
    private ModalShell? _shell;
    private CarcassStat _stat;
    private readonly Button _save = SectionCards.Secondary(T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"));
    private bool _busy;

    public CarcassStat Stat => _stat;
    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";

    public CarcassCardDialog(string id, Func<CancellationToken, Task<CarcassStat?>> reload, CarcassStat stat, string incompleteNote)
    {
        _id = id;
        _reload = reload;
        _stat = stat;
        _incompleteNote = incompleteNote;
        Title = stat.Doc.Title;
        SectionCards.AsModal(this, 820);
        _comment.MaxLength = 200;
        _amount.MaxLength = 14;
        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => { if (!_busy) Close(); };
        var errorBox = SectionCards.ErrorBox(this, _error);
        errorBox.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetAutomationId(_error, "carcass-card-error");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_body);
        panel.Children.Add(errorBox);
        _shell = SectionCards.Shell(Title, null, panel, SectionCards.Buttons(close));
        Content = _shell;
        _info.Set(stat.Doc.Kind, stat.Doc.KindText, stat.Doc.Name, stat.Doc.ArrivedAt ?? stat.Doc.At);
        _save.Margin = new Thickness(0, 26, 0, 8);
        _save.MinHeight = 44;
        AutomationProperties.SetAutomationId(_save, "carcass-info-save");
        _save.Click += async (_, _) => await SaveInfoAsync().ConfigureAwait(true);
        _info.Panel.Children.Add(_save);
        Closing += (_, e) =>
        {
            if (_busy)
                e.Cancel = true;
        };
        Render();
    }

    private static TextBlock Cell(string text, bool header = false, bool right = false, bool bold = false)
    {
        var t = CarcassUi.Text(header ? 12 : 13, bold: bold, brush: header ? "BrushTextSoft" : "BrushText");
        t.Text = text;
        t.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextWrapping = right || header ? TextWrapping.NoWrap : TextWrapping.Wrap;
        t.Margin = new Thickness(0, header ? 0 : 5, 12, header ? 4 : 5);
        if (right && !header)
            t.Classes.Add("num");
        return t;
    }

    private void Render()
    {
        _body.Children.Clear();
        var stat = _stat;
        var doc = stat.Doc;
        var money = CarcassesWindow.CanSeeMoney;

        var head = new WrapPanel { Orientation = Orientation.Horizontal };
        var statusPill = SectionCards.Pill(this, CarcassTexts.Status(stat.SoldOut), stat.SoldOut ? "BrushPanelSoft" : "BrushAccentSoft", stat.SoldOut ? "BrushTextSoft" : "BrushText");
        AutomationProperties.SetAutomationId(statusPill, "carcass-card-status");
        head.Children.Add(statusPill);
        var meta = CarcassUi.Text(12.5, brush: "BrushTextSoft");
        meta.Margin = new Thickness(10, 0, 0, 0);
        meta.VerticalAlignment = VerticalAlignment.Center;
        meta.Text = CarcassTexts.ArrivedText(doc) + (string.IsNullOrWhiteSpace(doc.SupplierName) ? "" : " · " + doc.SupplierName) + (string.IsNullOrWhiteSpace(doc.ReceiptNumber) ? "" : " · " + doc.ReceiptNumber);
        head.Children.Add(meta);
        _body.Children.Add(head);
        if (money)
        {
            // 2026-12-18 (ТЗ владельца): вид животного, название и дата поступления правятся здесь; «Сохранить» пишет в журнал и обновляет заголовок
            _body.Children.Add(_info.Panel);
        }
        if (_incompleteNote.Length > 0)
        {
            var note = CarcassUi.Text(13);
            note.Text = _incompleteNote;
            note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushDangerOnSoft"));
            AutomationProperties.SetAutomationId(note, "carcass-card-incomplete");
            _body.Children.Add(note);
        }

        var balance = CarcassUi.Text(14, bold: true);
        balance.Text = CarcassTexts.Balance(doc.Gross, stat.Divided, stat.Waste, CarcassCalc.WastePercent(doc.Gross, stat.Waste));
        AutomationProperties.SetAutomationId(balance, "carcass-card-balance");
        _body.Children.Add(balance);
        var soldLine = CarcassUi.Text();
        soldLine.Text = T($"Продано {MoneyText.Weight(stat.SoldKg)} кг · остаток {MoneyText.Weight(stat.RemainingKg)} кг", $"Сатылды {MoneyText.Weight(stat.SoldKg)} кг · калдык {MoneyText.Weight(stat.RemainingKg)} кг",
            $"Sold {MoneyText.Weight(stat.SoldKg)} kg · remaining {MoneyText.Weight(stat.RemainingKg)} kg", $"Satılan {MoneyText.Weight(stat.SoldKg)} kg · kalan {MoneyText.Weight(stat.RemainingKg)} kg", $"Sotildi {MoneyText.Weight(stat.SoldKg)} kg · qoldiq {MoneyText.Weight(stat.RemainingKg)} kg");
        AutomationProperties.SetAutomationId(soldLine, "carcass-card-sold");
        _body.Children.Add(soldLine);
        if (stat.Untracked)
        {
            var warn = CarcassUi.Text(13);
            warn.Text = T("У штучной категории не задан вес штуки — продано и остаток по ней не считаются.", "Даана категориянын даанасынын салмагы коюлган эмес — ал боюнча сатылган жана калдык эсептелбейт.",
                "A piece category has no piece weight — its sold and remaining are not counted.", "Adetli kategoride adet ağırlığı yok — satılan ve kalan hesaplanmaz.", "Donali kategoriyada dona vazni berilmagan — uning bo'yicha sotilgan va qoldiq hisoblanmaydi.");
            warn.Bind(TextBlock.ForegroundProperty, warn.GetResourceObservable("BrushDangerOnSoft"));
            _body.Children.Add(warn);
        }

        // ---- категории
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var i = 0; i < (money ? 4 : 3); i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        void Put(Control c, int row, int col)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, col);
            grid.Children.Add(c);
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Put(Cell(T("Категория", "Категория", "Category", "Kategori", "Kategoriya"), header: true), 0, 0);
        Put(Cell(T("Вес, кг", "Салмак, кг", "Weight, kg", "Ağırlık, kg", "Vazn, kg"), header: true, right: true), 0, 1);
        Put(Cell(T("Продано, кг", "Сатылды, кг", "Sold, kg", "Satılan, kg", "Sotildi, kg"), header: true, right: true), 0, 2);
        Put(Cell(T("Остаток, кг", "Калдык, кг", "Remaining, kg", "Kalan, kg", "Qoldiq, kg"), header: true, right: true), 0, 3);
        if (money)
            Put(Cell(T("Выручка, сом", "Түшүм, сом", "Revenue, som", "Gelir, som", "Tushum, so'm"), header: true, right: true), 0, 4);
        var r = 0;
        foreach (var line in stat.Lines)
        {
            r++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = line.Line.Name + (CarcassCalc.IsWeightUnit(line.Line.Unit) ? "" : $" ({MoneyText.Weight(line.Line.Qty)} {UnitCatalog.Display(line.Line.Unit)} × {MoneyText.Weight(line.Line.PieceWeight)} {T("кг", "кг", "kg", "kg", "kg")})");
            Put(Cell(name), r, 0);
            Put(Cell(MoneyText.Weight(line.Line.Weight), right: true), r, 1);
            Put(Cell(MoneyText.Weight(line.SoldKg), right: true), r, 2);
            Put(Cell(MoneyText.Weight(line.RemainingKg), right: true, bold: true), r, 3);
            if (money)
                Put(Cell(MoneyText.Amount(line.Revenue), right: true), r, 4);
        }
        var table = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 0, 3), Child = grid };
        table.Bind(Border.BackgroundProperty, table.GetResourceObservable("BrushPanelSoft"));
        AutomationProperties.SetAutomationId(table, "carcass-card-table");
        _body.Children.Add(table);

        if (!money)
        {
            var hide = CarcassUi.Text(12.5, brush: "BrushTextSoft");
            hide.Text = T("Закупку, выручку и прибыль видят владелец и администратор.", "Сатып алууну, түшүмдү жана пайданы ээси жана администратор көрөт.", "Purchase, revenue and profit are visible to the owner and administrators.",
                "Alış, gelir ve kârı sahip ve yöneticiler görür.", "Xarid, tushum va foydani egasi va administrator ko'radi.");
            _body.Children.Add(hide);
            return;
        }

        // ---- деньги
        void Money(string label, decimal value, string id, bool bold = false)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var l = CarcassUi.Text(13.5, bold: bold);
            l.Text = label;
            var v = CarcassUi.Text(13.5, bold: true);
            v.Text = MoneyText.Som(value);
            v.Margin = new Thickness(12, 0, 0, 0);
            v.Classes.Add("num");
            AutomationProperties.SetAutomationId(v, id);
            Grid.SetColumn(v, 1);
            line.Children.Add(l);
            line.Children.Add(v);
            _body.Children.Add(line);
        }
        var moneyTitle = CarcassUi.Text(13, bold: true, brush: "BrushTextSoft");
        moneyTitle.Text = T("Деньги", "Акча", "Money", "Para", "Pul");
        moneyTitle.Margin = new Thickness(0, 6, 0, 0);
        _body.Children.Add(moneyTitle);
        Money(T($"Сумма закупки туши ({MoneyText.Weight(doc.Gross)} кг × {MoneyText.Amount(doc.PricePerKg)})", $"Союштун сатып алуу суммасы ({MoneyText.Weight(doc.Gross)} кг × {MoneyText.Amount(doc.PricePerKg)})",
            $"Carcass purchase total ({MoneyText.Weight(doc.Gross)} kg × {MoneyText.Amount(doc.PricePerKg)})", $"Karkas alış tutarı ({MoneyText.Weight(doc.Gross)} kg × {MoneyText.Amount(doc.PricePerKg)})", $"Tusha xarid summasi ({MoneyText.Weight(doc.Gross)} kg × {MoneyText.Amount(doc.PricePerKg)})"), stat.Purchase, "carcass-money-purchase");
        Money(T("Выручка по продажам категорий", "Категориялар боюнча сатуудан түшүм", "Revenue from the categories' sales", "Kategori satışlarından gelir", "Kategoriyalar sotuvidan tushum"), stat.Revenue, "carcass-money-revenue");
        Money(T("Себестоимость проданного", "Сатылгандын өздүк баасы", "Cost of what was sold", "Satılanın maliyeti", "Sotilganning tannarxi"), stat.Cogs, "carcass-money-cogs");
        Money(T("Дополнительные расходы", "Кошумча чыгымдар", "Additional expenses", "Ek giderler", "Qo'shimcha xarajatlar"), stat.Expenses, "carcass-money-expenses");
        Money(T("Текущая прибыль (выручка − себестоимость проданного − расходы)", "Учурдагы пайда (түшүм − сатылгандын өздүк баасы − чыгымдар)", "Current profit (revenue − cost of sold − expenses)", "Mevcut kâr (gelir − satılanın maliyeti − giderler)", "Joriy foyda (tushum − sotilgan tannarxi − xarajatlar)"),
            stat.CurrentProfit, "carcass-money-current", bold: true);
        Money(stat.SoldOut
                ? T("Чистая прибыль (выручка − закупка туши − расходы)", "Таза пайда (түшүм − союштун баасы − чыгымдар)", "Net profit (revenue − carcass purchase − expenses)", "Net kâr (gelir − karkas alışı − giderler)", "Sof foyda (tushum − tusha xaridi − xarajatlar)")
                : T("Чистая прибыль по факту — пока туша не распродана, это ещё не итог (выручка − закупка туши − расходы)", "Иш жүзүндөгү таза пайда — союш сатылып бүтмөйүнчө бул али жыйынтык эмес (түшүм − союштун баасы − чыгымдар)",
                    "Net profit as it stands — not final until the carcass is sold out (revenue − carcass purchase − expenses)", "Şu anki net kâr — karkas satılana dek nihai değil (gelir − karkas alışı − giderler)", "Hozirgi sof foyda — tusha sotilib bo'lmaguncha yakuniy emas (tushum − tusha xaridi − xarajatlar)"),
            stat.NetProfit, "carcass-money-net", bold: true);
        // 2026-12-13 (аудит Т-4): выручка идёт по ценам продажи строк, скидка на весь чек в неё не входит; продажи прежнего остатка того же товара засчитываются туше
        var moneyNote = CarcassUi.Text(12.5, brush: "BrushTextSoft");
        moneyNote.Text = T("Выручка считается по ценам продажи без учёта скидок чека и может включать продажи прежнего остатка этих товаров.",
            "Түшүм сатуу баасы боюнча эсептелет, чектин арзандатуулары эске алынбайт; ал бул товарлардын мурунку калдыгынын сатуусун да камтышы мүмкүн.",
            "Revenue is counted at selling prices without receipt discounts and may include sales of the earlier stock of these products.",
            "Gelir, fiş indirimleri hesaba katılmadan satış fiyatlarıyla hesaplanır ve bu ürünlerin eski stok satışlarını da içerebilir.",
            "Tushum sotuv narxlari bo'yicha, chek chegirmalarisiz hisoblanadi va bu tovarlarning avvalgi qoldig'i sotuvini ham o'z ichiga olishi mumkin.");
        AutomationProperties.SetAutomationId(moneyNote, "carcass-money-note");
        _body.Children.Add(moneyNote);

        // ---- дополнительные расходы
        var expTitle = CarcassUi.Text(13, bold: true, brush: "BrushTextSoft");
        expTitle.Text = T("Дополнительные расходы туши (разделка, доставка…)", "Союштун кошумча чыгымдары (бөлүү, жеткирүү…)", "Additional carcass expenses (cutting, delivery…)", "Karkasın ek giderleri (parçalama, teslimat…)", "Tushaning qo'shimcha xarajatlari (bo'lish, yetkazish…)");
        expTitle.Margin = new Thickness(0, 6, 0, 0);
        _body.Children.Add(expTitle);
        foreach (var expense in stat.Doc.Expenses.OrderBy(x => x.At))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var text = CarcassUi.Text(13);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Text = expense.At.ToString("dd.MM.yyyy") + (string.IsNullOrWhiteSpace(expense.Comment) ? "" : " · " + expense.Comment);
            var amount = CarcassUi.Text(13, bold: true);
            amount.Text = MoneyText.Som(expense.Amount);
            amount.Margin = new Thickness(12, 0, 0, 0);
            amount.VerticalAlignment = VerticalAlignment.Center;
            var remove = SectionCards.Ghost(T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"));
            AutomationProperties.SetName(remove, T("Удалить расход: ", "Чыгымды өчүрүү: ", "Delete the expense: ", "Gideri sil: ", "Xarajatni o'chirish: ") + amount.Text);
            var expenseId = expense.Id;
            remove.Click += async (_, _) => await ChangeAsync(() => CarcassJournal.RemoveExpense(_id, expenseId)).ConfigureAwait(true);
            Grid.SetColumn(amount, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(text);
            row.Children.Add(amount);
            row.Children.Add(remove);
            _body.Children.Add(row);
        }
        if (stat.Doc.Expenses.Count == 0)
        {
            var none = CarcassUi.Text(13, brush: "BrushTextSoft");
            none.Text = T("Расходов пока нет.", "Чыгымдар азырынча жок.", "No expenses yet.", "Henüz gider yok.", "Hozircha xarajat yo'q.");
            _body.Children.Add(none);
        }
        (_amount.Parent as Panel)?.Children.Remove(_amount); // поля переиспользуются между перерисовками — снимаем со старой подписи
        (_comment.Parent as Panel)?.Children.Remove(_comment);
        var add = new WrapPanel { Orientation = Orientation.Horizontal };
        add.Children.Add(CarcassUi.Labeled(T("Сумма, сом", "Сумма, сом", "Amount, som", "Tutar, som", "Summa, so'm"), _amount, 180));
        add.Children.Add(CarcassUi.Labeled(T("Комментарий (разделка, доставка…)", "Комментарий (бөлүү, жеткирүү…)", "Comment (cutting, delivery…)", "Yorum (parçalama, teslimat…)", "Izoh (bo'lish, yetkazish…)"), _comment, 320));
        var addButton = SectionCards.Primary(T("Добавить расход", "Чыгым кошуу", "Add expense", "Gider ekle", "Xarajat qo'shish"));
        addButton.Margin = new Thickness(0, 26, 0, 8);
        addButton.MinHeight = 44;
        AutomationProperties.SetAutomationId(addButton, "carcass-expense-add");
        addButton.Click += async (_, _) => await AddExpenseAsync().ConfigureAwait(true);
        add.Children.Add(addButton);
        _body.Children.Add(add);
    }

    private async Task SaveInfoAsync()
    {
        if (!CarcassesWindow.CanSeeMoney)
            return; // правят владелец и администратор
        var info = _info.Read();
        SectionCards.ShowError(_error, null);
        await ChangeAsync(() => CarcassJournal.UpdateInfo(_id, info.Kind, info.KindText, info.Name, info.Arrived)).ConfigureAwait(true);
    }

    private async Task AddExpenseAsync()
    {
        if (!CarcassesWindow.CanSeeMoney)
            return; // расходы пишут владелец и администратор
        if (!CarcassYield.TryParseNumber(_amount.Text, out var amount) || amount <= 0)
        {
            SectionCards.ShowError(_error, T("Введите сумму расхода больше нуля", "Чыгымдын суммасын нөлдөн чоң жазыңыз", "Enter an expense amount above zero", "Sıfırdan büyük bir gider tutarı girin", "Noldan katta xarajat summasini kiriting"), _amount);
            return;
        }
        var comment = _comment.Text ?? "";
        SectionCards.ShowError(_error, null);
        await ChangeAsync(() =>
        {
            var ok = CarcassJournal.AddExpense(_id, amount, comment);
            if (ok)
            {
                _amount.Text = "";
                _comment.Text = "";
            }
            return ok;
        }).ConfigureAwait(true);
    }

    private async Task ChangeAsync(Func<bool> change)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (!change())
            {
                SectionCards.ShowError(_error, T("Не удалось записать в журнал туш — проверьте, что файл не занят, и повторите.", "Союштар журналына жазуу мүмкүн болгон жок — файл бош экенин текшерип, кайра аракет кылыңыз.",
                    "Could not write to the carcass journal — check that the file is not busy and try again.", "Karkas defterine yazılamadı — dosyanın meşgul olmadığını kontrol edip tekrar deneyin.", "Tushalar jurnaliga yozib bo'lmadi — fayl band emasligini tekshirib, qayta urinib ko'ring."));
                return;
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            if (await _reload(cts.Token).ConfigureAwait(true) is { } fresh)
                _stat = fresh;
            Title = _stat.Doc.Title; // 2026-12-18: вид и название могли измениться — заголовок окна и рамки обновляются
            if (_shell is not null)
                _shell.Title = Title;
            Render();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Туши: карточка не обновилась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            SectionCards.ShowError(_error, ServerOutageMonitor.UserText(ex));
        }
        finally
        {
            _busy = false;
        }
    }
}
