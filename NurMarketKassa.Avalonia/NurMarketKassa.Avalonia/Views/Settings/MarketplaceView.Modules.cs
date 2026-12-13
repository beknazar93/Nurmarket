using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

// 2026-11-21 (ответ Умара 20.11, В.16 / В.23): «Включить» и «Выключить» модули компании на сервере (PUT users/company/modules/, DELETE users/company/tariff/modules/{code}/).
// Часть класса MarketplaceView. Карточки собирает LocalMarketplaceCatalogSource (MarketplaceModules); команды — «module-on:id» и «module-off:id».
public partial class MarketplaceView
{
    private bool _moduleBusy;

    /// <summary>Включить / выключить модуль на сервере. Успех — витрина и меню пересобираются (CompanyModules.Changed). Сервер модули не отдаёт (старый сервер, нет связи, реестра ещё не было) — по-старому: Смета и Прокат
    /// включаются местным признаком, Ремонт и Trade-in — ключом; остальные модули без сервера не включить. Уже есть ответ сервера — местный признак не ставим: иначе работа в обход цены и отключение на сайте не действовали бы.</summary>
    private async Task SetModuleAsync(string id, bool enable)
    {
        if (_moduleBusy)
            return;
        _moduleBusy = true;
        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            // 2026-11-26 («Выход мяса при приходе»): сервер этот модуль пока не знает — включается и выключается только местным признаком, без запроса (бесплатно).
            // 2026-11-28: то же для «PLU весовых товаров в каталоге» (plu_catalog): местный признак, без запроса.
            // 2026-12-07: и «Сумма кассы наверху» (header_cash).
            if (id is ModuleIds.CarcassYield or ModuleIds.PluCatalog or ModuleIds.HeaderCash && CompanyModules.Snapshot?.Knows(id) != true)
            {
                if (enable)
                    SetLocalModuleFlag(id);
                else
                    ClearLocalModuleFlag(id);
                return;
            }
            // 2026-12-12 (ответ Умара 12.12): модуль сферы с payment_required подключается после оплаты — сначала подтверждение с суммой с сервера (как у модулей-функций), потом запрос
            if (enable && CompanyModules.IsPaymentRequired(id))
            {
                var name = CompanyModules.Snapshot?.Info(id)?.Name ?? id;
                if (await PayModuleOnlineAsync(owner, id, name).ConfigureAwait(true))
                    return; // 2026-12-13: оплата по QR прямо в программе (окно расчёта само показывает сумму и предупреждение сервера); не вышло — прежний путь ниже
                if (!await ModuleConfirm(owner, MarketplaceFuncModules.PayConfirmTitle, MarketplaceFuncModules.PayConfirmText(name, PublicModules.PriceOf(id)), MarketplaceFuncModules.PayAndConnectLabel).ConfigureAwait(true))
                    return;
            }
            var knownBefore = CompanyModules.IsKnown;
            var result = enable ? await CompanyModules.EnableAsync(id).ConfigureAwait(true) : await CompanyModules.DisableAsync(id).ConfigureAwait(true);
            if (result.Status == ModuleChangeStatus.Ok)
            {
                if (!enable)
                    ClearLocalModuleFlag(id); // убрали на сервере — прежний местный признак тоже снимаем, иначе модуль остался бы включённым
            }
            else if (!knownBefore && result.Status is ModuleChangeStatus.Unsupported or ModuleChangeStatus.NoConnection)
            {
                if (!enable)
                    ClearLocalModuleFlag(id);
                else if (id is ModuleIds.Estimate or ModuleIds.Rental)
                    SetLocalModuleFlag(id);
                else if (id is ModuleIds.Repair or ModuleIds.TradeIn && !TariffGate.AllIncludedInPlan) // 2026-12-03: на «Стандарте» ключ не спрашиваем
                {
                    UnlockServiceDesk(id); // по-старому: ключ
                    return;
                }
                else
                    AddonRequestAlert(owner, Tr.T("Модуль", "Модуль", "Module", "Modül", "Modul"), CompanyModules.Describe(id is ModuleIds.Repair or ModuleIds.TradeIn ? result : new ModuleChangeResult(ModuleChangeStatus.Unsupported)) ?? "", PosAlertKind.Info);
            }
            else if (result.Status == ModuleChangeStatus.PaymentRequired && result.Payment is { HasPay: true } && await PayModuleOnlineAsync(owner, id, CompanyModules.Snapshot?.Info(id)?.Name ?? id).ConfigureAwait(true))
            {
                // 2026-12-13: сервер в ответе 402 прислал pay — оплата по QR в программе прошла (или её ведёт окно)
            }
            else
            {
                ShowModuleFailure(owner, result.Status == ModuleChangeStatus.PaymentRequired ? CompanyModules.Snapshot?.Info(id)?.Name ?? id : Tr.T("Модуль", "Модуль", "Module", "Modül", "Modul"), result, PosAlertKind.Error);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Маркетплейс: модуль «{id}» ({(enable ? "включить" : "выключить")}) не изменён: {ex.Message}", "WARNING");
        }
        finally
        {
            _moduleBusy = false;
            TariffGate.RaisePacksChanged(); // меню кассы и программы владельца перечитывают пункты
            ScheduleStoreReload();
        }
    }

    /// <summary>«Попробовать 7 дней»: POST users/company/features/trial/ {code}. Успех — модуль включён на пробу (карточка «Проба до …»); 409 trial_used / already_active — понятный текст.</summary>
    private async Task StartModuleTrialAsync(string id)
    {
        if (_moduleBusy)
            return;
        _moduleBusy = true;
        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            if (FuncModuleIds.IsFunc(id) && !MayChangeFuncModules()) // 2026-12-07
            {
                AddonRequestAlert(owner, FuncModuleTitle(id), CompanyModules.Describe(new ModuleChangeResult(ModuleChangeStatus.Forbidden)) ?? "", PosAlertKind.Info);
                return;
            }
            var result = await CompanyModules.StartTrialAsync(id).ConfigureAwait(true);
            if (FuncModuleIds.IsFunc(id))
                await FuncModules.RefreshAsync(force: true).ConfigureAwait(true);
            if (result.Status != ModuleChangeStatus.Ok)
                ShowModuleFailure(owner, FuncModuleIds.IsFunc(id) ? FuncModuleTitle(id) : Tr.T("Модуль", "Модуль", "Module", "Modül", "Modul"), result,
                    result.Status is ModuleChangeStatus.TrialUsed or ModuleChangeStatus.AlreadyActive ? PosAlertKind.Info : PosAlertKind.Error);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Маркетплейс: пробный период модуля «{id}» не включён: {ex.Message}", "WARNING");
        }
        finally
        {
            _moduleBusy = false;
            TariffGate.RaisePacksChanged();
            ScheduleStoreReload();
        }
    }

    // ── 2026-12-07: платные модули-функции (GET users/func-modules/): подключить / отключить ──

    /// <summary>Окно подтверждения. Стенд проверок подменяет его; в программе — PosConfirmDialog (Enter = «Отмена»).</summary>
    public static Func<Window?, string, string, string, Task<bool>> ModuleConfirm = (owner, title, text, button) =>
        PosConfirmDialog.ShowModalAsync(owner, title, text, button, enterCancels: true);

    /// <summary>Модули меняет только владелец или администратор компании (роль из профиля; сервер проверяет это же).</summary>
    private static bool MayChangeFuncModules()
    {
        var user = EmployeeAccessGate.CurrentUserProvider?.Invoke() ?? default;
        return PermissionService.IsOwnerOrAdmin(user);
    }

    private static string FuncModuleTitle(string id) => FuncModules.Snapshot?.Item(id)?.Name ?? FuncModuleIds.BuiltInName(id);

    /// <summary>2026-12-11: итог без успеха. 402 payment_required — окно «Модуль „X“ подключается после оплаты: N сом/мес. Как оплатить: …» (обычное окно с кнопкой «Написать в поддержку», с 12.12); остальное — прежний текст.</summary>
    private static void ShowModuleFailure(Window? owner, string name, ModuleChangeResult result, PosAlertKind kind, string? about = null)
    {
        if (result.Status == ModuleChangeStatus.PaymentRequired)
            // 2026-12-12: обычное окно с кнопкой поддержки, не окно ошибки.
            // 2026-12-13 (аудит 12.12, п. 3): тот же вид, что у окна «нужно подключить» (PaidToolLockedWindow): сначала что даёт модуль (описание с сервера), потом цена и как оплатить.
            PaymentRequiredAlert(owner, name, string.IsNullOrWhiteSpace(about) ? MarketplaceFuncModules.PaymentRequiredText(name, result) : about.Trim() + "\n\n" + MarketplaceFuncModules.PaymentRequiredText(name, result));
        else
            AddonRequestAlert(owner, name, CompanyModules.Describe(result) ?? "", kind);
    }

    /// <summary>Подключить платный модуль. Занятость ставится до окна подтверждения — повторный клик не подключит второй раз. Состояние карточки берётся только из ответа сервера:
    /// ошибка — ничего подключённым не отмечается.</summary>
    public async Task ConnectFuncModuleAsync(string id)
    {
        if (_moduleBusy)
            return;
        _moduleBusy = true;
        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            if (FuncModules.Snapshot?.Item(id) is not { } module || !MarketplaceFuncModules.CanConnect(module))
                return;
            if (!MayChangeFuncModules())
            {
                AddonRequestAlert(owner, module.Name, CompanyModules.Describe(new ModuleChangeResult(ModuleChangeStatus.Forbidden)) ?? "", PosAlertKind.Info);
                return;
            }
            // 2026-12-13: платный модуль — оплата по QR в программе (расчёт, предупреждение сервера, QR, опрос); недоступно или старый сервер — прежнее подтверждение и оплата через поддержку
            if (module.PaymentRequired && await PayModuleOnlineAsync(owner, id, module.Name).ConfigureAwait(true))
                return;
            var title = module.PaymentRequired
                ? MarketplaceFuncModules.PayConfirmTitle // 2026-12-11
                : Tr.T("Подключить модуль?", "Модулду туташтырасызбы?", "Connect the module?", "Modül bağlansın mı?", "Modul ulansinmi?");
            if (!await ModuleConfirm(owner, title, MarketplaceFuncModules.ConfirmText(module), MarketplaceFuncModules.ConnectLabelOf(module)).ConfigureAwait(true))
                return;
            var result = await CompanyModules.EnableAsync(id).ConfigureAwait(true);
            if (result.Status == ModuleChangeStatus.PaymentRequired && result.Payment is { HasPay: true } && await PayModuleOnlineAsync(owner, id, module.Name).ConfigureAwait(true))
            {
                // 2026-12-13: 402 с pay — оплата по QR в программе
            }
            else if (result.Status != ModuleChangeStatus.Ok)
                ShowModuleFailure(owner, module.Name, result, PosAlertKind.Error, module.Description);
            // 2026-12-11: состояние плитки — только из ответа сервера; 402 (оплата) ничего подключённым не отмечает
            await FuncModules.RefreshAsync(force: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Маркетплейс: модуль «{id}» не подключён: {ex.Message}", "WARNING");
        }
        finally
        {
            _moduleBusy = false;
            ScheduleStoreReload();
        }
    }

    /// <summary>Отключить модуль, который владелец подключил сам (source "added").</summary>
    public async Task DisconnectFuncModuleAsync(string id)
    {
        if (_moduleBusy)
            return;
        _moduleBusy = true;
        var owner = TopLevel.GetTopLevel(this) as Window;
        try
        {
            if (FuncModules.Snapshot?.Item(id) is not { Enabled: true, Source: "added" } module)
                return;
            if (!MayChangeFuncModules())
            {
                AddonRequestAlert(owner, module.Name, CompanyModules.Describe(new ModuleChangeResult(ModuleChangeStatus.Forbidden)) ?? "", PosAlertKind.Info);
                return;
            }
            var title = Tr.T("Отключить модуль?", "Модулду өчүрөсүзбү?", "Disconnect the module?", "Modül bağlantısı kesilsin mi?", "Modul uzilsinmi?");
            var text = Tr.T($"Модуль «{module.Name}» перестанет входить в абонентскую плату.", $"«{module.Name}» модулу абоненттик төлөмгө кирбей калат.",
                $"The “{module.Name}” module will no longer be part of the subscription fee.", $"«{module.Name}» modülü artık abonelik ücretine dahil olmayacak.", $"«{module.Name}» moduli endi abonent to'loviga kirmaydi.")
                + MarketplaceFuncModules.DisconnectPaidNote(module); // 2026-12-13: оплаченный модуль — деньги не возвращаются
            if (!await ModuleConfirm(owner, title, text, MarketplaceFuncModules.DisconnectLabel).ConfigureAwait(true))
                return;
            var result = await CompanyModules.DisableAsync(id).ConfigureAwait(true);
            if (result.Status != ModuleChangeStatus.Ok)
                AddonRequestAlert(owner, module.Name, CompanyModules.Describe(result) ?? "", PosAlertKind.Error);
            await FuncModules.RefreshAsync(force: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Маркетплейс: модуль «{id}» не отключён: {ex.Message}", "WARNING");
        }
        finally
        {
            _moduleBusy = false;
            ScheduleStoreReload();
        }
    }

    private static void SetLocalModuleFlag(string id)
    {
        var prefs = UserPreferences.Instance;
        if (id == ModuleIds.Estimate)
            prefs.EstimateEnabled = true;
        else if (id == ModuleIds.Rental)
            prefs.RentalEnabled = true;
        else if (id == ModuleIds.CarcassYield)
            prefs.CarcassYieldEnabled = true; // 2026-11-26
        else if (id == ModuleIds.PluCatalog)
            prefs.PluCatalogEnabled = true; // 2026-11-28
        else if (id == ModuleIds.HeaderCash)
            prefs.HeaderCashEnabled = true; // 2026-12-07
        prefs.SaveToDisk();
    }

    private static void ClearLocalModuleFlag(string id)
    {
        var prefs = UserPreferences.Instance;
        switch (id)
        {
            case ModuleIds.Estimate: prefs.EstimateEnabled = false; break;
            case ModuleIds.Rental: prefs.RentalEnabled = false; break;
            case ModuleIds.CarcassYield: prefs.CarcassYieldEnabled = false; break; // 2026-11-26
            case ModuleIds.PluCatalog: prefs.PluCatalogEnabled = false; break; // 2026-11-28
            case ModuleIds.HeaderCash: prefs.HeaderCashEnabled = false; break; // 2026-12-07
            case ModuleIds.Repair: prefs.RepairUnlocked = false; break; // ключ (платный) снимается вместе с модулем; включить снова можно здесь же, без ключа
            case ModuleIds.TradeIn: prefs.TradeInUnlocked = false; break;
            default: return;
        }
        prefs.SaveToDisk();
    }
}
