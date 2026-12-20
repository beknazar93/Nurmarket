using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-04 (видео клиента Umag, В9 «несколько черновиков приёмки»): в шапке «Приёма товара» — кнопка «Черновики ▾»: «Отложить этот приём»
// и список отложенных (открыть / удалить). Кнопки нет, пока откладывать нечего и отложенных нет, — шапка как раньше.
public partial class PurchasesWindow
{
    /// <summary>Отложенный приём, который должна открыть следующая страница приёма (читает ReceiveDraftAskAsync вместо вопроса о черновике).</summary>
    private (string Id, ReceivingDraftFile File)? _receiveOpenHeld;

    private Button ReceiveBuildHeldButton(ReceiveState s)
    {
        var button = UiKit.Ghost(this, "");
        button.Name = "ReceiveHeldButton";
        button.Height = 44;
        button.Margin = new Thickness(0, 0, 10, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.IsVisible = false;
        ToolTip.SetTip(button, T("Отложить этот приём и открыть другой: например, пока считаете накладную, пришла вторая машина.",
            "Бул кабыл алууну кийинкиге калтырып, башкасын ачуу: мисалы, накладнойду санап жатканда экинчи машина келди.",
            "Put this receiving aside and open another one: for example, a second truck arrived while you are counting.",
            "Bu mal kabulü beklemeye alıp başkasını açın: örneğin sayım sırasında ikinci araç geldi.",
            "Bu qabulni keyinga qoldirib, boshqasini oching: masalan, sanab turganingizda ikkinchi mashina keldi."));
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        button.Flyout = flyout;
        flyout.Opening += (_, _) => flyout.Content = ReceiveHeldList(s, flyout.Hide);
        return button;
    }

    /// <summary>Подпись и видимость кнопки: есть что откладывать или есть отложенные. Без своего черновика (второе окно «Закупок») — не показываем.</summary>
    private void ReceiveHeldRefresh(ReceiveState s)
    {
        if (s.Held is not { } button)
            return;
        var on = _receive == s && _receiveDraft is not null;
        var n = on ? s.HeldCount : 0;
        button.IsVisible = on && (n > 0 || ReceiveHasWork);
        var text = T("Черновики", "Долбоорлор", "Drafts", "Taslaklar", "Qoralamalar") + (n > 0 ? $" ({n})" : "") + " ▾";
        if (button.Content as string != text)
        {
            button.Content = text;
            Avalonia.Automation.AutomationProperties.SetName(button, text);
        }
    }

    private void ReceiveHeldReload(ReceiveState s)
    {
        s.HeldCount = ReceivingHeldDrafts.List(ReceivingDraftSlots.Purchases).Count;
        ReceiveHeldRefresh(s);
    }

    private Control ReceiveHeldList(ReceiveState s, Action close)
    {
        var panel = new StackPanel { Spacing = 8, Width = 440 };
        var hold = UiKit.Primary(this, T("Отложить этот приём", "Бул кабыл алууну кийинкиге калтыруу", "Put this receiving aside", "Bu mal kabulü beklemeye al", "Bu qabulni keyinga qoldirish"));
        hold.Name = "ReceiveHoldButton";
        hold.MinHeight = 44;
        hold.Height = double.NaN;
        hold.HorizontalAlignment = HorizontalAlignment.Stretch;
        hold.HorizontalContentAlignment = HorizontalAlignment.Center;
        hold.IsEnabled = ReceiveHasWork;
        Avalonia.Automation.AutomationProperties.SetName(hold, hold.Content as string);
        hold.Click += (_, _) =>
        {
            close();
            ReceiveHold(s);
        };
        panel.Children.Add(hold);

        var held = ReceivingHeldDrafts.List(ReceivingDraftSlots.Purchases);
        s.HeldCount = held.Count;
        if (held.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = T("Отложенных приёмов пока нет.", "Азырынча кийинкиге калтырылган кабыл алуулар жок.", "No receivings put aside yet.", "Henüz bekletilen mal kabul yok.", "Hozircha keyinga qoldirilgan qabullar yo'q."),
                FontSize = 13, TextWrapping = TextWrapping.Wrap,
            };
            Use(empty, TextBlock.ForegroundProperty, "BrushTextSoft");
            panel.Children.Add(empty);
            return panel;
        }
        var list = new StackPanel { Spacing = 4 };
        foreach (var draft in held)
            list.Children.Add(ReceiveHeldRow(s, draft, close));
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return panel;
    }

    private Control ReceiveHeldRow(ReceiveState s, ReceivingHeldDraft draft, Action close)
    {
        var file = draft.File;
        var active = file.Lines.Where(l => l.Quantity > 0).ToList();
        var supplier = string.IsNullOrWhiteSpace(file.SupplierName)
            ? T("Без поставщика", "Жеткирүүчүсүз", "No supplier", "Tedarikçisiz", "Yetkazib beruvchisiz")
            : file.SupplierName!;
        var title = new ThemedText("NurFontBody") { Text = supplier + " · " + ReceivingDraftTexts.Positions(active.Count), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        var details = MoneyText.Som(active.Sum(l => ReceivingPricing.LineTotal(l.Quantity, l.PurchasePrice))) + " · " + file.SavedAt.ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(file.DocNumber))
            details += " · №" + file.DocNumber;
        if (!string.IsNullOrWhiteSpace(file.Comment))
            details += " · " + file.Comment;
        var sub = new TextBlock { Text = details, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        Use(sub, TextBlock.ForegroundProperty, "BrushTextSoft");
        var open = new Button
        {
            Content = new StackPanel { Spacing = 2, Children = { title, sub } }, Tag = "rcv-held-open", MinHeight = 48, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        open.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(open, T("Открыть отложенный приём: ", "Калтырылган кабыл алууну ачуу: ", "Open the put-aside receiving: ", "Bekletilen mal kabulü aç: ", "Qoldirilgan qabulni ochish: ") + title.Text);
        open.Click += (_, _) =>
        {
            close();
            ReceiveHeldOpen(s, draft.Id);
        };
        var delete = new Button
        {
            Content = "✕", Tag = "rcv-held-delete", Width = 44, Height = 44, MinHeight = 44, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        Use(delete, Button.ForegroundProperty, "BrushTextSoft");
        Avalonia.Automation.AutomationProperties.SetName(delete, T("Удалить отложенный приём: ", "Калтырылган кабыл алууну өчүрүү: ", "Delete the put-aside receiving: ", "Bekletilen mal kabulü sil: ", "Qoldirilgan qabulni o'chirish: ") + title.Text);
        delete.Click += async (_, _) =>
        {
            close();
            var info = new ReceivingDraftInfo(ReceivingDraftSlots.Purchases, active.Count, file.StartedAt, file.SavedAt, false);
            if (!await ConfirmAsync(supplier + ". " + ReceivingDraftTexts.DeleteQuestion(info), ReceivingDraftTexts.DeleteText).ConfigureAwait(true) || _receive != s)
                return;
            ReceivingHeldDrafts.Delete(draft.Id);
            PosLogger.Log($"Приёмка (закупки): отложенный приём удалён кассиром, строк {active.Count}.", "STOCK");
            ReceiveHeldReload(s);
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { open, delete } };
        Grid.SetColumn(delete, 1);
        return row;
    }

    /// <summary>Положить открытый приём в «отложенные». false — не получилось (приём остаётся на экране, сообщение показано).</summary>
    private bool ReceiveHoldCurrent(ReceiveState s)
    {
        s.CommitPending?.Invoke();
        if (ReceivingHeldDrafts.Add(ReceivingDraftSlots.Purchases, ReceiveDraftCapture(s)) is not null)
            return true;
        ReceiveMessage(T($"Не удалось отложить приём (можно держать не больше {ReceivingHeldDrafts.MaxCount} отложенных). Приём остался на экране.",
            $"Кабыл алууну калтыруу мүмкүн болгон жок ({ReceivingHeldDrafts.MaxCount} ашык калтырууга болбойт). Кабыл алуу экранда калды.",
            $"Could not put the receiving aside (no more than {ReceivingHeldDrafts.MaxCount} can be kept). It stays on screen.",
            $"Mal kabul beklemeye alınamadı (en fazla {ReceivingHeldDrafts.MaxCount} tane tutulabilir). Ekranda kaldı.",
            $"Qabulni keyinga qoldirib bo'lmadi ({ReceivingHeldDrafts.MaxCount} tadan ortiq saqlab bo'lmaydi). U ekranda qoldi."), warning: true);
        return false;
    }

    /// <summary>Убрать всё со страницы вместе с активным черновиком — перед тем как открыть чистую (то, что было, уже отложено или пустое).</summary>
    private void ReceiveHeldLeavePage(ReceiveState s)
    {
        s.Posting = true; // накладные из файла не «забываем»: их строки лежат в отложенном приёме
        try
        {
            s.Lines.Clear();
        }
        finally
        {
            s.Posting = false;
        }
        s.Invoices.Clear();
        _receiveDraft?.Discard(wait: true);
    }

    private void ReceiveHold(ReceiveState s)
    {
        if (_receive != s || s.Busy || _receiveDraft is null || !ReceiveHasWork)
            return;
        var positions = s.Lines.Count(l => l.Quantity > 0);
        if (!ReceiveHoldCurrent(s))
            return;
        ReceiveHeldLeavePage(s);
        OpenReceive(null);
        ReceiveMessage(T($"Приём отложен ({ReceivingDraftTexts.Positions(positions)}). Открыть его снова — кнопка «Черновики».", $"Кабыл алуу калтырылды ({ReceivingDraftTexts.Positions(positions)}). Кайра ачуу — «Долбоорлор» баскычы.",
            $"Receiving put aside ({ReceivingDraftTexts.Positions(positions)}). Open it again with “Drafts”.", $"Mal kabul beklemeye alındı ({ReceivingDraftTexts.Positions(positions)}). «Taslaklar» ile tekrar açın.",
            $"Qabul keyinga qoldirildi ({ReceivingDraftTexts.Positions(positions)}). Uni «Qoralamalar» tugmasi bilan oching."), notice: true);
        PosLogger.Log($"Приёмка (закупки): приём отложен, строк {positions}.", "STOCK");
    }

    private void ReceiveHeldOpen(ReceiveState s, string id)
    {
        if (_receive != s || s.Busy || _receiveDraft is null)
            return;
        if (ReceivingHeldDrafts.Load(id) is not { } file)
        {
            ReceiveMessage(T("Этот отложенный приём не открылся — файл не прочитан.", "Бул калтырылган кабыл алуу ачылган жок — файл окулбады.", "This put-aside receiving didn't open — the file could not be read.",
                "Bu bekletilen mal kabul açılmadı — dosya okunamadı.", "Bu qoldirilgan qabul ochilmadi — fayl o'qilmadi."), warning: true);
            ReceiveHeldReload(s);
            return;
        }
        // То, что набрано сейчас, не пропадает: само уходит в отложенные.
        if (ReceiveHasWork && !ReceiveHoldCurrent(s))
            return;
        ReceiveHeldLeavePage(s);
        _receiveOpenHeld = (id, file);
        OpenReceive(null);
        _receiveOpenHeld = null; // страница не завела свой черновик — отложенный приём остаётся в списке
    }
}
