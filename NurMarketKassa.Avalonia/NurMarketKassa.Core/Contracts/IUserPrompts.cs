namespace NurMarketKassa.Core.Contracts;

public interface IUserPrompts
{
    Task<bool> ConfirmAsync(string message);

    /// <summary>2026-10-22 (модалки, пакет 0): вопрос со своими глаголами на кнопках («Удалить чек» / «Отмена»);
    /// null — умолчания окна («Продолжить» / «Отмена»), <paramref name="danger"/> — красная главная кнопка.
    /// Реализация по умолчанию (для заглушек и тестовых подсказок) — обычный <see cref="ConfirmAsync(string)"/>.</summary>
    Task<bool> ConfirmAsync(string message, string? confirmText, string? cancelText = null, bool danger = false) =>
        ConfirmAsync(message);
    /// <summary>2026-12-20 (фото с кассы клиента: окно «PLU 26 раньше был у …» с одной кнопкой «Добавить» добавляло НОВЫЙ товар): выбор из двух действий и «Отмена».
    /// 0 — <paramref name="firstText"/>, 1 — <paramref name="secondText"/>, -1 — «Отмена» (Esc, ✕, Enter — тоже «Отмена»: ничего не добавляется по ошибке).
    /// Реализация по умолчанию (заглушки, тестовые подсказки) — обычный вопрос с первой кнопкой: «да» = 0, «нет» = -1.</summary>
    async Task<int> ChooseAsync(string message, string firstText, string secondText, string? cancelText = null) =>
        await ConfirmAsync(message, firstText, cancelText).ConfigureAwait(true) ? 0 : -1;

    void ShowToast(string message, bool isWarning = false);
    void ShowWarning(string message);

    /// <summary>2026-12-04 (живая проверка 1.18.2): предупреждение, которое НИЧЕГО не ждёт и не останавливает (плашка в углу): отсчёт до автозакрытия смены стоял,
    /// пока не нажмут «ОК» в окне, и само это окно считалось «открытым окном». <paramref name="keep"/> = true — плашка не гаснет, пока её не нажмут.
    /// Реализация по умолчанию (для заглушек) — обычное предупреждение.</summary>
    void ShowNotice(string message, bool keep = false) => ShowToast(message, isWarning: true);

    /// <summary>2026-12-05: убрать плашку <see cref="ShowNotice"/> с этим текстом (повод прошёл). Где плашек нет — ничего.</summary>
    void DismissNotice(string message) { }
    void ShowError(string message);

    /// <summary>Запрашивает пароль кассы (Company.cashier_password) для подтверждения
    /// операции; возвращает true только если введённый пароль совпал. Диалог сам
    /// показывает ошибку и даёт повторить ввод при несовпадении, false — если кассир
    /// закрыл окно (Отмена).</summary>
    Task<bool> ConfirmWithPasswordAsync(string title, string message, string expectedPassword);

    /// <summary>2026-09-08: как ConfirmWithPasswordAsync, но проверка — произвольная функция, а
    /// не сравнение с одним заранее известным паролем. Нужен для личных кодов доступа сотрудников
    /// (EmployeeAccessGate), где верных значений несколько.</summary>
    Task<bool> ConfirmWithCodeAsync(string title, string message, Func<string, bool> validator);

    /// <summary>2026-12-05: то же окно кода при удалении из чека, но касса принимает в нём и скан бейджа администратора или владельца.
    /// Реализация по умолчанию (заглушки, Android) — только код.</summary>
    async Task<RemovalConfirmation> ConfirmRemovalWithCodeAsync(string title, string message, Func<string, bool> validator) =>
        new(await ConfirmWithCodeAsync(title, message, validator).ConfigureAwait(true), null);

    /// <summary>2026-12-23 (аудит №3 кассы, п. 8): окно кода, код проверяет сервер ПРЯМО В ОКНЕ: «Проверяю PIN…», ошибка красным там же, неверный код — повтор в том же окне.
    /// <paramref name="allowBadge"/> — окно принимает и бейдж старшего (удаление из чека). Реализация по умолчанию (заглушки) — прежний порядок: код, затем одна проверка и одно сообщение.</summary>
    async Task<RemovalConfirmation> ConfirmWithServerCodeAsync(string title, string message, Func<string, Task<CodeCheckReply>> check, bool allowBadge = false)
    {
        string? entered = null;
        var granted = await ConfirmWithCodeAsync(title, message, code => { entered = code?.Trim(); return !string.IsNullOrEmpty(entered); }).ConfigureAwait(true);
        if (!granted || string.IsNullOrEmpty(entered))
            return new(false, null);
        var reply = await check(entered).ConfigureAwait(true);
        if (!reply.Ok && !string.IsNullOrEmpty(reply.Error))
            ShowError(reply.Error);
        return new(reply.Ok, null);
    }
}

/// <summary>2026-12-23: ответ проверки кода на сервере для окна кода. <paramref name="Wrong"/> — код неверный (повтор в окне), иначе причина (нет связи, блокировка) — текстом в окне.
/// 2026-12-26 (логи сервера: 400 pin_not_set): <paramref name="Final"/> — повтор бесполезен при любом коде (PIN не задан): ввод выключается, остаётся «Отмена».</summary>
public readonly record struct CodeCheckReply(bool Ok, string? Error, bool Wrong, bool Final = false)
{
    public static CodeCheckReply Accepted => new(true, null, false);
}

/// <summary>2026-12-05: ответ окна подтверждения удаления: разрешено ли и имя старшего, если подтвердили бейджем (иначе null).</summary>
public readonly record struct RemovalConfirmation(bool Granted, string? BadgeApprover);
