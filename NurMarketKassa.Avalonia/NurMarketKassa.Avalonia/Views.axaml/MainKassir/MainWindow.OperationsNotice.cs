using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow
{
    private bool _operationsNoticeHooked;
    private Action? _operationsNoticeHandler;

    /// <summary>2026-12-11 (решение владельца): платные пункты меню на «Старте», «Мини», «Своё» (Пополнение, ABC, Зарплата, Табель) видны с замком; нажатие — окно «подключите» (PaidToolGate).
    /// true — пункт открыт (куплен или тариф его включает), можно открывать раздел.</summary>
    internal bool EnsurePaidMenuTool(PaidTool tool)
    {
        if (PaidTools.IsOpen(tool))
            return true;
        _viewModel.CloseSideMenu();
        return PaidToolGate.Ensure(tool, this);
    }

    /// <summary>2026-12-11 (решение владельца): на «Старте», «Мини» и «Своё» раздел «Операции» платный; 2026-12-12: слепой пересчёт, ревизия вслепую и контроль удалений, уже включённые у клиента, продолжают работать,
    /// автозакрытие 23:59 и автотабель не действуют (настройки сохранены). Один раз на компанию и компьютер плашку на 5 языках видит владелец или администратор (2026-12-12; кассиру не показываем). Список модулей мог прийти позже входа — проверяем и при его обновлении.</summary>
    private void ShowOperationsLockedNoticeIfDue()
    {
        TryShowOperationsNotice();
        if (_operationsNoticeHooked)
            return;
        _operationsNoticeHooked = true;
        // 2026-12-12 (аудит 12.12): подписка на статическое событие снимается при закрытии окна (после смены компании окно иначе остаётся в памяти, а плашка могла открыться у мёртвого окна) — как MainWindow.axaml.cs ~141.
        _operationsNoticeHandler = () => Dispatcher.UIThread.Post(TryShowOperationsNotice);
        FuncModules.Changed += _operationsNoticeHandler;
        Closed += (_, _) =>
        {
            if (_operationsNoticeHandler is { } handler)
                FuncModules.Changed -= handler;
            _operationsNoticeHandler = null;
        };
    }

    private void TryShowOperationsNotice()
    {
        try
        {
            if (!OperationsGate.NoticeDueForCurrentUser()) // 2026-12-12 (аудит 12.12): только владельцу или администратору — кассир ничего подключить не может
                return;
            OperationsGate.MarkNoticeShown();
            PosLogger.Log("Операции: раздел платный и не подключён, уже включённые слепой пересчёт, ревизия вслепую и контроль удалений работают, остальное не действует — показана плашка владельцу или администратору.", "TARIFF");
            Dispatcher.UIThread.Post(() => _ = PosAlertDialog.ShowAsync(this, OperationsGate.NoticeTitle, OperationsGate.NoticeText, PosAlertKind.Info), DispatcherPriority.Background);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Операции: плашка не показана: {ex.Message}", "WARNING");
        }
    }

    private bool _graceNoticeHooked;
    private Action? _graceNoticeHandler;

    /// <summary>2026-12-13 (решение владельца 13.12): действующим клиентам «Старта» закрываемые функции остаются ещё 30 дней. Владелец или администратор (не кассир) видит плашку: какие функции и до какой даты,
    /// кнопка «В Маркетплейс»; после обновления, за 7 дней и за 1 день — каждая стадия один раз. Без цен. Список модулей мог прийти позже входа — проверяем и при его обновлении.</summary>
    private void ShowGraceNoticeIfDue()
    {
        TryShowGraceNotice();
        if (_graceNoticeHooked)
            return;
        _graceNoticeHooked = true;
        _graceNoticeHandler = () => Dispatcher.UIThread.Post(TryShowGraceNotice);
        FuncModules.Changed += _graceNoticeHandler;
        Closed += (_, _) =>
        {
            if (_graceNoticeHandler is { } handler)
                FuncModules.Changed -= handler;
            _graceNoticeHandler = null;
        };
    }

    private void TryShowGraceNotice()
    {
        try
        {
            if (StartSchemeGrandfather.NoticeStageDueForCurrentUser() is not { } stage)
                return;
            var tile = PaidTools.TileOf(StartSchemeGrandfather.GraceKeptTools()[0]);
            var title = StartSchemeGrandfather.NoticeTitle;
            var text = StartSchemeGrandfather.NoticeText();
            StartSchemeGrandfather.MarkNoticeShown(stage);
            PosLogger.Log($"Схема «Старт»: действующему клиенту функции остаются до {StartSchemeGrandfather.GraceUntil:yyyy-MM-dd} — показана плашка владельцу или администратору ({stage}).", "TARIFF");
            Dispatcher.UIThread.Post(() =>
            {
                if (PosConfirmDialog.Show(this, title, text, StartSchemeGrandfather.NoticeConnectText, StartSchemeGrandfather.NoticeCloseText))
                    PaidToolGate.OpenMarketplace(tile);
            }, DispatcherPriority.Background);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Схема «Старт»: плашка о сроке функций не показана: {ex.Message}", "WARNING");
        }
    }

    private bool _customerDisplayNoticeHooked;
    private Action? _customerDisplayNoticeHandler;

    /// <summary>2026-12-11: пункт «Проверить экран покупателя» в меню «⋯» — только при купленном модуле «Касса Плюс».</summary>
    private void ApplyHeaderMoreItems()
    {
        if (HeaderMoreButton.Flyout is not MenuFlyout menu)
            return;
        foreach (var item in menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, "header-customer-display")))
            item.IsVisible = CustomerDisplayGate.Available;
    }

    /// <summary>2026-12-11 (схема «Старт»): экран покупателя платный; 2026-12-12 (решение владельца 11.12): у кого он уже настроен, он продолжает работать, а новый — после покупки. Один раз на компанию и компьютер владелец или администратор видит плашку на 5 языках.
    /// Список модулей мог прийти позже входа — проверяем и при его обновлении.</summary>
    private void ShowCustomerDisplayLockedNoticeIfDue()
    {
        TryShowCustomerDisplayNotice();
        if (_customerDisplayNoticeHooked)
            return;
        _customerDisplayNoticeHooked = true;
        _customerDisplayNoticeHandler = () => Dispatcher.UIThread.Post(TryShowCustomerDisplayNotice); // 2026-12-12: отписка при закрытии окна (аудит 12.12)
        FuncModules.Changed += _customerDisplayNoticeHandler;
        Closed += (_, _) =>
        {
            if (_customerDisplayNoticeHandler is { } handler)
                FuncModules.Changed -= handler;
            _customerDisplayNoticeHandler = null;
        };
    }

    private void TryShowCustomerDisplayNotice()
    {
        try
        {
            if (!CustomerDisplayGate.NoticeDueForCurrentUser()) // 2026-12-12 (аудит 12.12): только владельцу или администратору
                return;
            CustomerDisplayGate.MarkNoticeShown();
            // 2026-12-13 (аудит 13.12): плашку видит владелец или администратор, а не кассир — текст журнала приведён к этому.
            PosLogger.Log("Экран покупателя: платный и не подключён, сохранённые настройки не действуют — показана плашка владельцу или администратору.", "TARIFF");
            Dispatcher.UIThread.Post(() => _ = PosAlertDialog.ShowAsync(this, CustomerDisplayGate.NoticeTitle, CustomerDisplayGate.NoticeText, PosAlertKind.Info), DispatcherPriority.Background);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Экран покупателя: плашка не показана: {ex.Message}", "WARNING");
        }
    }
}
