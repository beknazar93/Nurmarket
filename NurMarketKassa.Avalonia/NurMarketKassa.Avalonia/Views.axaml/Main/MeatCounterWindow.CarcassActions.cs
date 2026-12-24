using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-20 (ответ Умара 19.12): «Закрыть тушу» и «Удалить» у выбранной туши в блоке «Туши» вкладки «Отчёт».
/// Кнопки видят только владелец, администратор и сотрудник с правом «Редактор документов закупок» (<see cref="MeatCarcassUi.CanManage"/>); без права кнопок нет. Без связи кнопки неактивны («Нужна связь с сервером»).
/// «Закрыть»: подтверждение; 409 carcass_not_empty — окно «Осталось N кг: части…» и выбор «Списать остаток и закрыть» (повтор с write_off_rest:true) или «Отмена»;
/// 409 stock_mismatch — «сначала проведите ревизию» и кнопка «Открыть ревизию» (если окно умеет её открыть); 403 — «Нет права закрывать туши». «Удалить»: подтверждение, что действие необратимо.
/// После результата список туш перечитывается. Деньги тут не считаются — остаток списывает сервер.
/// </summary>
public sealed partial class MeatCounterWindow
{
    private readonly WrapPanel _actionsRow = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _actionsBox = new() { Spacing = 4, IsVisible = false };
    private Button? _closeCarcassButton;
    private Button? _deleteCarcassButton;
    private TextBlock? _actionsNote;
    private MeatCarcassFigures? _actionCarcass;
    private bool _actionBusy;
    private bool _actionAsking; // 2026-12-20 (проверка Codex): пока открыто подтверждение, второе не открываем

    /// <summary>Заголовок окон «Закрыть тушу» (public — их раскладку проверяют UI-тесты).</summary>
    public static string CloseTitle => Tr.T("Закрыть тушу", "Союшту жабуу", "Close carcass", "Karkası kapat", "Tushani yopish");

    public static string DeleteTitle => Tr.T("Удалить тушу", "Союшту өчүрүү", "Delete carcass", "Karkası sil", "Tushani o'chirish");

    private Button? _createCarcassButton;

    /// <summary>2026-12-21 (ТЗ владельца, раздел 1): «＋ Новая туша» в блоке «Туши» вкладки «Отчёт» — то же окно, что в приёмке (<see cref="CarcassCreateDialog.OpenAsync"/>).
    /// Видна при тех же условиях: модуль включён и есть право создавать туши. После создания отчёт перечитывается — новая туша сразу в списке.</summary>
    private Control BuildCreateCarcass()
    {
        var button = ActionButton(Tr.T("＋ Новая туша", "＋ Жаңы союш", "＋ New carcass", "＋ Yeni karkas", "＋ Yangi tusha"), true);
        button.Name = "CreateCarcassButton";
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 0, 4);
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, "meat-create-carcass");
        button.IsVisible = CarcassCreateDialog.CanCreate();
        button.Click += async (_, _) =>
        {
            if (_actionBusy)
                return;
            _actionBusy = true;
            try
            {
                if (await CarcassCreateDialog.OpenAsync(this).ConfigureAwait(true) is { Ok: true })
                    await LoadAsync().ConfigureAwait(true);
            }
            finally
            {
                _actionBusy = false;
            }
        };
        _createCarcassButton = button;
        return button;
    }

    private Control BuildCarcassActions()
    {
        _closeCarcassButton = ActionButton(CloseTitle, false);
        _closeCarcassButton.Name = "CloseCarcassButton";
        _closeCarcassButton.Margin = new Thickness(0, 0, 8, 8);
        _closeCarcassButton.Click += async (_, _) => await CloseSelectedAsync().ConfigureAwait(true);
        _deleteCarcassButton = ActionButton(DeleteLabel, false);
        _deleteCarcassButton.Name = "DeleteCarcassButton";
        _deleteCarcassButton.Margin = new Thickness(0, 0, 8, 8);
        Avalonia.Automation.AutomationProperties.SetName(_deleteCarcassButton, DeleteTitle);
        _deleteCarcassButton.Click += async (_, _) => await DeleteSelectedAsync().ConfigureAwait(true);
        _actionsRow.Children.Add(_closeCarcassButton);
        _actionsRow.Children.Add(_deleteCarcassButton);
        _actionsNote = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false });
        _actionsNote.Name = "CarcassActionsNote";
        _actionsBox.Children.Add(_actionsRow);
        _actionsBox.Children.Add(_actionsNote);
        return _actionsBox;
    }

    /// <summary>Показать кнопки для выбранной туши: нет права или нет туши — блока нет; закрытую тушу закрывать не нужно; без связи — кнопки неактивны с пояснением.</summary>
    private void UpdateCarcassActions(MeatCarcassFigures? carcass)
    {
        _actionCarcass = carcass;
        var ui = _o.Carcass;
        var show = carcass is not null && ui is not null && ui.CanManage();
        _actionsBox.IsVisible = show;
        if (!show || _closeCarcassButton is null || _deleteCarcassButton is null || _actionsNote is null)
            return;
        var online = ui!.Online();
        _closeCarcassButton.IsVisible = carcass!.IsOpen;
        _closeCarcassButton.IsEnabled = online && !_actionBusy;
        _deleteCarcassButton.IsEnabled = online && !_actionBusy;
        var offlineText = MeatCarcassActions.NoLinkText();
        ToolTip.SetTip(_closeCarcassButton, online ? null : offlineText);
        ToolTip.SetTip(_deleteCarcassButton, online ? null : offlineText);
        _actionsNote.Text = offlineText;
        _actionsNote.IsVisible = !online;
    }

    /// <summary>Текст подтверждения закрытия туши.</summary>
    public static string CloseAskText(string carcassTitle) => Tr.T($"Закрыть тушу {carcassTitle}? Закрытая туша больше не предлагается при продаже. Если мясо ещё осталось, программа спросит, списывать ли остаток.",
        $"{carcassTitle} союшун жабасызбы? Жабылган союш сатууда сунушталбайт. Эт дагы калса, программа калганын чегерүү керекпи деп сурайт.",
        $"Close carcass {carcassTitle}? A closed carcass is no longer offered when selling. If meat is still left, the program will ask whether to write the rest off.",
        $"{carcassTitle} karkası kapatılsın mı? Kapatılan karkas satışta artık önerilmez. Et kaldıysa program kalanın silinip silinmeyeceğini soracak.",
        $"{carcassTitle} tushasi yopilsinmi? Yopilgan tusha sotuvda endi taklif qilinmaydi. Go'sht qolgan bo'lsa, dastur qoldiqni hisobdan chiqarishni so'raydi.");

    /// <summary>Текст подтверждения удаления туши: действие необратимо.</summary>
    public static string DeleteAskText(string carcassTitle) => Tr.T($"Удалить тушу {carcassTitle}? Действие необратимо: туша пропадёт из списка. Если с неё уже продавали, сервер её не удалит — тогда её можно только закрыть.",
        $"{carcassTitle} союшун өчүрөсүзбү? Аракет кайра кайтарылбайт: союш тизмеден жоголот. Андан сатуу болгон болсо, сервер өчүрбөйт — анда жабууга гана болот.",
        $"Delete carcass {carcassTitle}? This cannot be undone: the carcass disappears from the list. If it has already been sold from, the server will not delete it — it can only be closed.",
        $"{carcassTitle} karkası silinsin mi? Bu geri alınamaz: karkas listeden kaybolur. Karkastan satış yapıldıysa sunucu silmez — yalnızca kapatılabilir.",
        $"{carcassTitle} tushasi o'chirilsinmi? Bu amalni qaytarib bo'lmaydi: tusha ro'yxatdan yo'qoladi. Undan sotuv bo'lgan bo'lsa, server o'chirmaydi — faqat yopish mumkin.");

    public static string DeleteLabel => Tr.T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish");

    public static string WriteOffAndCloseLabel => Tr.T("Списать остаток и закрыть", "Калганын чегерип жабуу", "Write off the rest and close", "Kalanı silip kapat", "Qoldiqni hisobdan chiqarib yopish");

    public static string OpenRevisionLabel => Tr.T("Открыть ревизию", "Ревизияны ачуу", "Open stock count", "Sayımı aç", "Reviziyani ochish");

    private Task<bool> AskAsync(string title, string message, string confirm, string? cancel, bool danger) =>
        _o.Carcass?.Ask is { } ask
            ? ask(this, title, message, confirm, cancel, danger)
            : PosConfirmDialog.ShowModalAsync(this, title, message, confirm, cancel, danger ? PosConfirmAccent.Danger : PosConfirmAccent.Primary);

    private Task TellAsync(string title, string message) =>
        _o.Carcass?.Tell is { } tell ? tell(this, title, message) : PosAlertDialog.ShowAsync(this, title, message, PosAlertKind.Error);

    private async Task CloseSelectedAsync()
    {
        var ui = _o.Carcass;
        var carcass = _actionCarcass;
        if (ui is null || carcass is null || _actionBusy || !ui.CanManage() || !ui.Online())
            return;
        var ask = CloseAskText(carcass.Title);
        if (_actionAsking)
            return;
        _actionAsking = true;
        bool confirmed;
        try { confirmed = await AskAsync(CloseTitle, ask, CloseTitle, null, false).ConfigureAwait(true); }
        finally { _actionAsking = false; }
        if (!confirmed)
            return;
        await RunActionAsync(async ct =>
        {
            var writeOff = false;
            while (true)
            {
                var outcome = await ui.Close(carcass.Id, writeOff, ct).ConfigureAwait(true);
                if (outcome.Result == MeatCarcassResult.NotEmpty && !writeOff)
                {
                    // 2026-12-20: мясо осталось — показываем «Осталось N кг: части» и повторяем с write_off_rest:true только по явному согласию
                    var yes = await AskAsync(CloseTitle, outcome.Message, WriteOffAndCloseLabel, null, true).ConfigureAwait(true);
                    if (!yes)
                        return false;
                    writeOff = true;
                    continue;
                }
                return await ReportOutcomeAsync(outcome, CloseTitle, ui).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);
    }

    private async Task DeleteSelectedAsync()
    {
        var ui = _o.Carcass;
        var carcass = _actionCarcass;
        if (ui is null || carcass is null || _actionBusy || !ui.CanManage() || !ui.Online())
            return;
        var ask = DeleteAskText(carcass.Title);
        if (_actionAsking)
            return;
        _actionAsking = true;
        bool confirmed;
        try { confirmed = await AskAsync(DeleteTitle, ask, DeleteLabel, null, true).ConfigureAwait(true); }
        finally { _actionAsking = false; }
        if (!confirmed)
            return;
        await RunActionAsync(async ct =>
        {
            var outcome = await ui.Delete(carcass.Id, ct).ConfigureAwait(true);
            return await ReportOutcomeAsync(outcome, DeleteTitle, ui).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    /// <summary>Разобрать ответ сервера для человека. Возвращает, надо ли перечитать список (сделано, или туши уже нет, или исход неизвестен).</summary>
    private async Task<bool> ReportOutcomeAsync(MeatCarcassOutcome outcome, string title, MeatCarcassUi ui)
    {
        switch (outcome.Result)
        {
            case MeatCarcassResult.Done:
                return true;
            case MeatCarcassResult.StockMismatch when ui.OpenRevision is { } openRevision:
                // 2026-12-20: остаток на складе меньше остатка туши — сначала ревизия; кнопка ведёт на «Склад → Ревизия»
                if (await AskAsync(title, outcome.Message, OpenRevisionLabel, null, false).ConfigureAwait(true) && !openRevision())
                    await TellAsync(title, Tr.T("Не удалось открыть ревизию. Откройте её в разделе «Склад».", "Ревизияны ачуу мүмкүн болгон жок. Аны «Кампа» бөлүмүнөн ачыңыз.",
                        "Could not open the stock count. Open it in the “Warehouse” section.", "Sayım açılamadı. Onu «Depo» bölümünden açın.", "Reviziyani ochib bo'lmadi. Uni «Ombor» bo'limidan oching.")).ConfigureAwait(true);
                return false;
            default:
                await TellAsync(title, outcome.Message).ConfigureAwait(true);
                return outcome.Result is MeatCarcassResult.NotFound or MeatCarcassResult.NoAnswer;
        }
    }

    /// <summary>Выполнить действие над тушей: пока идёт запрос кнопки неактивны; после — перечитать список туш (для чека и для отчёта). Ошибка — в журнал и сообщение, окно не падает.</summary>
    private async Task RunActionAsync(Func<CancellationToken, Task<bool>> action)
    {
        _actionBusy = true;
        UpdateCarcassActions(_actionCarcass);
        var refresh = false;
        try
        {
            refresh = await action(_closing.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: действие над тушей не удалось: {ex.Message}", "WARNING");
            await TellAsync(CloseTitle, MeatCarcassActions.NoAnswerText()).ConfigureAwait(true);
        }
        finally
        {
            _actionBusy = false;
            UpdateCarcassActions(_actionCarcass);
        }
        if (!refresh)
            return;
        _selectedCarcass = null;
        if (_o.Carcass?.RefreshList is { } refreshList)
        {
            try
            {
                await refreshList().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"«Мясной отдел»: список туш для чека не обновился: {ex.Message}", "WARNING");
            }
        }
        await LoadAsync().ConfigureAwait(true);
    }
}
