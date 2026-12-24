using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// Пользовательские подсказки. Любой вызов безопасен с фонового потока.
/// </summary>
public sealed class AvaloniaUserPrompts : IUserPrompts
{
#if NURANDROID
    // 2026-10-04, Android-касса: подтверждения ждём асинхронно (без вложенного цикла, которого у
    // Avalonia на Android нет), сообщения показываем без ожидания. Окна и тексты — как в Windows
    // (PosMessageBox: «Подтвердить оплату?» — отдельное окно оплаты, остальное — «Да / Нет»).
    public Task<bool> ConfirmAsync(string message) => ConfirmAsync(message, null);

    // 2026-10-22 (модалки, пакет 0): кнопки — глаголы: по умолчанию «Продолжить» / «Отмена» (было «Да» / «Нет»),
    // свои — confirmText/cancelText, danger — красная главная.
    public Task<bool> ConfirmAsync(string message, string? confirmText, string? cancelText = null, bool danger = false) =>
        RunOnUiTaskAsync(async () =>
            string.Equals(message, "Подтвердить оплату?", StringComparison.Ordinal)
                ? await PaymentConfirmationDialog.ShowModalAsync(null).ConfigureAwait(true)
                : await PosConfirmDialog.ShowModalAsync(
                    null,
                    Tr.T("Подтверждение", "Ырастоо", "Confirmation", "Onay", "Tasdiqlash"),
                    message,
                    confirmText: confirmText,
                    cancelText: cancelText,
                    accent: danger ? PosConfirmAccent.Danger : PosConfirmAccent.Primary).ConfigureAwait(true));

    public void ShowToast(string message, bool isWarning = false) =>
        RunOnUi(() => _ = PosAlertDialog.ShowAsync(null,
            isWarning ? Tr.T("Внимание", "Көңүл буруңуз", "Warning", "Uyarı", "Diqqat") : Tr.T("Сообщение", "Билдирүү", "Message", "Mesaj", "Xabar"),
            message, isWarning ? PosAlertKind.Warning : PosAlertKind.Info));

    public void ShowWarning(string message) =>
        RunOnUi(() => _ = PosAlertDialog.ShowAsync(null, Tr.T("Внимание", "Көңүл буруңуз", "Warning", "Uyarı", "Diqqat"), message, PosAlertKind.Warning));

    // 2026-12-20: выбор из двух действий и «Отмена» (окно «старая этикетка весов»). Enter — «Отмена».
    public Task<int> ChooseAsync(string message, string firstText, string secondText, string? cancelText = null) =>
        RunOnUiTaskAsync(async () =>
        {
            var dialog = new PosConfirmDialog(Tr.T("Подтверждение", "Ырастоо", "Confirmation", "Onay", "Tasdiqlash"), message, firstText, cancelText, enterCancels: true);
            dialog.AddSecondChoice(secondText);
            var ok = await PosDialogHost.ShowModalAsync(dialog, null).ConfigureAwait(true) == true;
            return ok ? dialog.Choice : -1;
        });

    // 2026-12-04: на Android сообщения и так без ожидания; отдельных плашек-окон там нет.
    public void ShowNotice(string message, bool keep = false) => ShowWarning(message);

    public void ShowError(string message) =>
        RunOnUi(() => _ = PosAlertDialog.ShowAsync(null, Tr.T("Ошибка", "Ката", "Error", "Hata", "Xato"), message, PosAlertKind.Error));

    public Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword) =>
        RunOnUiTaskAsync(async () =>
            await PosDialogHost.ShowAsync(new PasswordPromptDialog(title, message, expectedPassword), null).ConfigureAwait(true) == true);

    public Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator) =>
        RunOnUiTaskAsync(async () =>
            await PosDialogHost.ShowAsync(new PasswordPromptDialog(title, message, validator), null).ConfigureAwait(true) == true);

    // 2026-12-23 (аудит №3 кассы, п. 8): код проверяет сервер прямо в окне («Проверяю PIN…», ошибка там же). Бейдж на Android окнам не доставляется — только код.
    public Task<RemovalConfirmation> ConfirmWithServerCodeAsync(string title, string message, Func<string, Task<CodeCheckReply>> check, bool allowBadge = false) =>
        RunOnUiTaskAsync(async () =>
        {
            var dialog = new PasswordPromptDialog(title, message, _ => false);
            dialog.UseServerCheck(check);
            return new RemovalConfirmation(await PosDialogHost.ShowAsync(dialog, null).ConfigureAwait(true) == true, null);
        });

    private static async Task<T> RunOnUiTaskAsync<T>(Func<Task<T>> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return await func().ConfigureAwait(true);

        return await Dispatcher.UIThread.InvokeAsync(func);
    }
#else
    public Task<bool> ConfirmAsync(string message) => ConfirmAsync(message, null);

    // 2026-10-22 (модалки, пакет 0): кнопки — глаголы: по умолчанию «Продолжить» / «Отмена» (было «Да» / «Нет»),
    // свои — confirmText/cancelText, danger — красная главная. Через PosMessageBox, как и раньше («Подтвердить оплату?»
    // по-прежнему открывает окно оплаты).
    public async Task<bool> ConfirmAsync(string message, string? confirmText, string? cancelText = null, bool danger = false)
    {
        // 2026-11-02 (аудит №2, Д3-01): окно подтверждения открывается следующим проходом цикла — не внутри обработчика нажатия (UIA Invoke).
        if (Dispatcher.UIThread.CheckAccess())
            await Task.Yield();
        return await RunOnUiAsync(() =>
            PosMessageBox.Show(null, message, Tr.T("Подтверждение", "Ырастоо", "Confirmation", "Onay", "Tasdiqlash"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.OK, confirmText, cancelText, danger)
            == MessageBoxResult.Yes).ConfigureAwait(true);
    }

    // 2026-12-20: выбор из двух действий и «Отмена» (окно «старая этикетка весов»): обе кнопки названы товаром, Enter и Esc — «Отмена».
    public async Task<int> ChooseAsync(string message, string firstText, string secondText, string? cancelText = null)
    {
        if (Dispatcher.UIThread.CheckAccess())
            await Task.Yield();
        return await RunOnUiAsync(() =>
        {
            var dialog = new PosConfirmDialog(Tr.T("Подтверждение", "Ырастоо", "Confirmation", "Onay", "Tasdiqlash"), message, firstText, cancelText, enterCancels: true);
            dialog.AddSecondChoice(secondText);
            return PosDialogHost.Show(dialog, null) == true ? dialog.Choice : -1;
        }).ConfigureAwait(true);
    }

    // 2026-11-01 (контрольный аудит, Д-10): ShowToast открывал модальное окно с кнопкой «ОК» (41 вызов — лишний клик на каждое сообщение).
    // 2026-11-02 (приёмка 1.17.73, п. 1): плашка гасла через 3–14 с, а среди сообщений — ошибки Склада, «Смена закрыта офлайн… не отправлено N»,
    // отказы сервера: важное для кассира не должно исчезать. Правило: isWarning = false (успех/сообщение: «Товар добавлен», «Сохранено»,
    // «Чек напечатан») — плашка в углу (SuccessToast); isWarning = true (ошибка, предупреждение, причина, числа, что делать дальше) — окно
    // «Внимание», как до Д-10. Короткие «недоступно в этом режиме» вызываются без isWarning (плашка). На Android — прежний диалог (ветка выше).
    public void ShowToast(string message, bool isWarning = false)
    {
        if (isWarning)
            ShowWarning(message);
        else
            SuccessToast.Show(message, ToastKind.Info);
    }

    public void ShowWarning(string message) =>
        RunOnUi(() =>
            PosMessageBox.Show(message, Tr.T("Внимание", "Көңүл буруңуз", "Warning", "Uyarı", "Diqqat"), MessageBoxButton.OK, MessageBoxImage.Warning));

    // 2026-12-04: предупреждение по времени (конец смены, конец рабочего дня, автовыход) — плашка: окно «ОК» останавливало такты таймеров.
    public void ShowNotice(string message, bool keep = false) =>
        SuccessToast.Show(message, ToastKind.Warning, keep ? null : TimeSpan.FromSeconds(30), sticky: keep);

    public void DismissNotice(string message) => SuccessToast.Dismiss(message); // 2026-12-05

    public void ShowError(string message) =>
        RunOnUi(() =>
            PosMessageBox.Show(message, Tr.T("Ошибка", "Ката", "Error", "Hata", "Xato"), MessageBoxButton.OK, MessageBoxImage.Error));

    public async Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword)
    {
        return await RunOnUiAsync(() =>
            PasswordPromptDialog.Show(null, title, message, expectedPassword)).ConfigureAwait(true);
    }

    public async Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator)
    {
        return await RunOnUiAsync(() =>
            PasswordPromptDialog.Show(null, title, message, validator)).ConfigureAwait(true);
    }

    // 2026-12-05 (просьба владельца): то же окно кода при удалении из чека принимает и скан бейджа старшего. На Android бейдж окнам не доставляется
    // (CashierBadgeInputGuard только гасит его) — там остаётся реализация по умолчанию, только код.
    public async Task<RemovalConfirmation> ConfirmRemovalWithCodeAsync(string title, string message, Func<string, bool> validator)
    {
        return await RunOnUiAsync(() =>
        {
            var dialog = new PasswordPromptDialog(title, message, validator);
            if (NurMarketKassa.Services.OperationsGate.RemovalBadgeApproval) // 2026-12-11
                dialog.AllowSeniorBadge(RemovalBadgeFactory());
            var granted = PosDialogHost.Show(dialog, null) == true;
            return new RemovalConfirmation(granted, granted ? dialog.BadgeApprover : null);
        }).ConfigureAwait(true);
    }

    // 2026-12-23 (аудит №3 кассы, п. 8): код проверяет сервер прямо в окне («Проверяю PIN…», ошибка красным там же, одно сообщение); allowBadge — как у удаления из чека.
    public async Task<RemovalConfirmation> ConfirmWithServerCodeAsync(string title, string message, Func<string, Task<CodeCheckReply>> check, bool allowBadge = false)
    {
        return await RunOnUiAsync(() =>
        {
            var dialog = new PasswordPromptDialog(title, message, _ => false);
            dialog.UseServerCheck(check);
            if (allowBadge && NurMarketKassa.Services.OperationsGate.RemovalBadgeApproval)
                dialog.AllowSeniorBadge(RemovalBadgeFactory());
            var granted = PosDialogHost.Show(dialog, null) == true;
            return new RemovalConfirmation(granted, granted ? dialog.BadgeApprover : null);
        }).ConfigureAwait(true);
    }

    /// <summary>Проверка бейджа по серверу; тесты подставляют свою.</summary>
    internal static Func<NurMarketKassa.Services.RemovalBadgeApproval> RemovalBadgeFactory { get; set; } =
        () => NurMarketKassa.Services.RemovalBadgeApproval.Create(App.GetRequiredService<NurMarketKassa.Services.NurMarketApiClient>());
#endif

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private static async Task<T> RunOnUiAsync<T>(Func<T> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return func();

        return await Dispatcher.UIThread.InvokeAsync(func);
    }
}
