using System.Windows;
using Avalonia.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-11-05 (волна 2-А, функция 1): предупреждение о просрочке при продаже. Отдельный сервис — в окне кассы одна точка вызова
// (MainWindow.AddProductFromCatalogAsync, куда сходятся и сканер, и плитки). Режим — ShopAutomationSettings.ExpiryMode:
// off — молчит, warn — «Товар просрочен (дата). Продать всё равно?», block — продать можно только после PIN владельца (проверка на сервере, как «старый чек»).
// Сроки берутся из справочника сервера (ProductExpiryIndex); пока он не загружен — решение «можно», загрузка идёт в фоне (кассу не задерживаем).

public static class ExpiredSaleGuard
{
    /// <summary>2026-11-05 (С13): последняя проверка PIN не состоялась из-за связи или сервера (а не потому, что PIN неверный).</summary>
    internal static bool LastPinCheckUnavailable { get; private set; }

    /// <summary>2026-12-23 (ответ бэкенда #0019a): токен последней принятой проверки PIN (для X-Confirm-Token повтора продажи в минус). Не в журнал.</summary>
    internal static string? LastPinToken { get; private set; }

    // 2026-11-05 (ревью волн 0–3, С5): решение «продать» по товару помним 3 минуты — шесть одинаковых йогуртов не требуют шести окон и шести PIN.
    private static readonly Dictionary<string, DateTime> Allowed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan AllowedFor = TimeSpan.FromMinutes(3);

    private static bool IsRemembered(string productId)
    {
        lock (Allowed)
            return Allowed.TryGetValue(productId, out var until) && until > DateTime.UtcNow;
    }

    private static void Remember(string productId)
    {
        lock (Allowed)
        {
            var now = DateTime.UtcNow;
            foreach (var old in Allowed.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                Allowed.Remove(old);
            Allowed[productId] = now + AllowedFor;
        }
    }

    /// <summary>true — товар можно добавить в чек. Ничего не бросает: любая ошибка = «можно» (касса не должна встать из-за проверки сроков).</summary>
    public static async Task<bool> ConfirmAsync(Window? owner, string productId, string title)
    {
        try
        {
            // 2026-11-19 (склад К-5): компания включила политику сервера (expired_sale_policy warn/block) — она главнее местного режима. Без признака и настроек склада — только прежняя проверка ниже.
            if (ServerStock.CachedPolicies is { } server && server.ExpiredSalePolicy != StockPolicies.Allow && !string.IsNullOrWhiteSpace(productId)
                && await ConfirmByServerPolicyAsync(owner, productId, title, server.ExpiredSalePolicy).ConfigureAwait(true) is { } decided)
                return decided;
            var mode = ExpiryModes.Normalize(ShopAutomationSettings.Current.ExpiryMode);
            if (mode == ExpiryModes.Off || string.IsNullOrWhiteSpace(productId))
                return true;
            if (IsRemembered(productId))
                return true;
            _ = ProductExpiryIndex.RefreshAsync(false); // обновится в фоне (не чаще раза в 5 минут); эта продажа решается по тому, что уже есть
            if (!ProductExpiryIndex.Marks.TryGetValue(productId, out var mark))
                return true;
            var decision = ExpiryRules.Decide(mode, mark, DateTime.Today);
            if (decision == ExpirySaleDecision.Allow)
                return true;

            var needPin = decision == ExpirySaleDecision.NeedOwnerPin;
            var text = ExpiryRules.SaleWarningText(title, mark, needPin);
            var sell = await PosDialogs.ConfirmYesNoModalAsync(owner, text,
                Tr.T("Товар просрочен", "Товардын мөөнөтү өткөн", "Product expired", "Ürünün süresi geçmiş", "Mahsulot muddati o'tgan"),
                confirmText: needPin ? Tr.T("Ввести PIN", "PIN киргизүү", "Enter PIN", "PIN gir", "PIN kiritish") : Tr.T("Продать всё равно", "Баары бир сатуу", "Sell anyway", "Yine de sat", "Baribir sotish"),
                cancelText: Tr.T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash"), danger: true,
                enterCancels: true).ConfigureAwait(true); // 2026-11-06 (Н16): Enter = «Убрать», продать — только мышью/касанием
            if (!sell)
            {
                PosLogger.Log($"Просрочка: «{title}» (срок {mark.Date:dd.MM.yyyy}) не добавлен в чек — кассир убрал.", "INFO");
                return false;
            }
            if (!needPin)
            {
                PosLogger.Log($"Просрочка: «{title}» (срок {mark.Date:dd.MM.yyyy}) продан по подтверждению кассира.", "INFO");
                Remember(productId);
                return true;
            }
            var ok = await AskOwnerPinAsync().ConfigureAwait(true);
            PosLogger.Log($"Просрочка: «{title}» (срок {mark.Date:dd.MM.yyyy}) — PIN владельца {(ok ? "принят" : "не принят")}.", ok ? "INFO" : "WARNING");
            if (ok)
                Remember(productId);
            return ok;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Просрочка: проверка не выполнена ({ex.GetType().Name}: {ex.Message}) — товар добавлен.", "WARNING");
            return true;
        }
    }

    /// <summary>2026-11-19 (склад К-5): решение по политике сервера. null — просрочки нет / срока не знаем: решает прежний местный режим. warn — «Продать всё равно / Отмена»; block — только сообщение, продать нельзя.</summary>
    private static async Task<bool?> ConfirmByServerPolicyAsync(Window? owner, string productId, string title, string policy)
    {
        if (IsRemembered(productId))
            return true;
        _ = ProductExpiryIndex.RefreshAsync(false);
        if (!ProductExpiryIndex.Marks.TryGetValue(productId, out var mark))
            return null;
        var caption = Tr.T("Товар просрочен", "Товардын мөөнөтү өткөн", "Product expired", "Ürünün süresi geçmiş", "Mahsulot muddati o'tgan");
        switch (ServerStock.ExpiredSale(policy, mark.Expired || mark.Date.Date < DateTime.Today))
        {
            case StockSaleDecision.Block:
                PosLogger.Log($"Просрочка: «{title}» (срок {mark.Date:dd.MM.yyyy}) — продажа запрещена политикой склада (block).", "INFO");
                await PosMessageBox.ShowModalAsync(owner, ServerStock.ExpiredBlockedText(title, mark.Date), caption, MessageBoxButton.OK, MessageBoxImage.Warning).ConfigureAwait(true);
                return false;
            case StockSaleDecision.Warn:
                var sell = await PosDialogs.ConfirmYesNoModalAsync(owner, ServerStock.ExpiredSaleText(title, mark.Date), caption,
                    confirmText: Tr.T("Продать всё равно", "Баары бир сатуу", "Sell anyway", "Yine de sat", "Baribir sotish"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), danger: true, enterCancels: true).ConfigureAwait(true);
                PosLogger.Log($"Просрочка: «{title}» (срок {mark.Date:dd.MM.yyyy}) — политика склада warn, кассир {(sell ? "продал" : "отменил")}.", "INFO");
                if (sell)
                    Remember(productId);
                return sell;
            default:
                return null;
        }
    }

    /// <summary>PIN владельца (та же проверка на сервере, что для «проведения старого чека»). PIN нигде не сохраняется.</summary>
    // 2026-11-05 (волна 2-Б, функция 12): internal — тот же вопрос PIN использует ActionGuard (права кассира по действиям).
    // 2026-12-05 (просьба владельца): onSeniorBadge передаёт только удаление из чека — тогда в этом же окне годится и бейдж администратора/владельца.
    // 2026-12-23 (аудит №3 кассы, п. 8, У-2/У-3): PIN проверяется сервером ПРЯМО В ОКНЕ PIN («Проверяю PIN…», ошибка красным там же, неверный — повтор там же, до 3 попыток).
    // Раньше окно закрывалось до ответа сервера (кассир не видел, принят ли PIN), а «нет связи»/блокировка показывались отдельным окном, за которым шло второе сообщение.
    // reason — строка «зачем PIN» над приглашением (например, пополнение при продаже).
    // 2026-12-26 (логи сервера: 400 pin_not_set): notSetText — текст вместо общего «PIN не задан», если сервер так ответил (продажа в минус говорит, что делать владельцу).
    internal static async Task<bool> AskOwnerPinAsync(Action<string>? onSeniorBadge = null, string? reason = null, string? notSetText = null)
    {
        LastPinCheckUnavailable = false;
        LastPinToken = null;
        var prompts = App.GetRequiredService<IUserPrompts>();
        var sync = App.GetRequiredService<SyncService>();
        var info = (string.IsNullOrWhiteSpace(reason) ? "" : reason.Trim() + "\n") + Tr.T("Введите PIN владельца или администратора (не пароль от входа).", "Ээсинин же администратордун PIN кодун киргизиңиз (кирүү сырсөзү эмес).",
            "Enter the owner's or administrator's PIN (not the login password).", "Sahibin veya yöneticinin PIN'ini girin (giriş şifresi değil).",
            "Egasi yoki administrator PIN kodini kiriting (kirish paroli emas).");
        // 2026-12-23 (аудит №5 кассы, У-2): сервер принимает PIN любого активного владельца или администратора компании — подписи окна «владельца или администратора».
        // 2026-12-23 (ответ бэкенда #0019a): если на кассе вошёл сам владелец/админ, сервер принимает только ЕГО PIN — окно говорит об этом.
        if (EmployeeAccessGate.CurrentUserIsOwnerOrAdmin())
            info += "\n" + Tr.T("Вы вошли как владелец/администратор — подходит только ваш PIN.", "Сиз ээси/администратор катары кирдиңиз — сиздин PIN гана туура келет.",
                "You are signed in as the owner/administrator — only your PIN is accepted.", "Sahip/yönetici olarak giriş yaptınız — yalnızca sizin PIN'iniz geçerli.",
                "Siz egasi/administrator sifatida kirdingiz — faqat sizning PIN kodingiz mos keladi.");
        var title = Tr.T("PIN владельца или администратора", "Ээсинин же администратордун PIN коду", "Owner or administrator PIN", "Sahip veya yönetici PIN'i", "Egasi yoki administrator PIN kodi");
        var answer = await prompts.ConfirmWithServerCodeAsync(title, info, async code =>
        {
            var verified = await sync.VerifyOwnerPinForLateAsync(code).ConfigureAwait(true);
            // 2026-11-06 (аудит №5, Л5-06): «нет связи» — только Unavailable; ошибка/отказ сервера (4xx, нет прав) = Error = отказ, обхода нет.
            LastPinCheckUnavailable = verified.Status == LatePinStatus.Unavailable;
            if (verified.Status == LatePinStatus.Ok)
                LastPinToken = verified.Token;
            // 2026-12-26 (логи сервера): pin_not_set — повторять бесполезно при любом коде, окно выключает ввод (Final).
            if (verified.PinNotSet)
                return new CodeCheckReply(false, notSetText ?? verified.Message, false, Final: true);
            return verified.Status == LatePinStatus.Ok
                ? CodeCheckReply.Accepted
                : new CodeCheckReply(false, verified.Message, verified.Status == LatePinStatus.Wrong);
        }, allowBadge: onSeniorBadge is not null).ConfigureAwait(true);
        if (answer is { Granted: true, BadgeApprover: { } senior })
        {
            onSeniorBadge?.Invoke(senior); // бейдж уже проверен по серверу — PIN не нужен
            return true;
        }
        if (answer.Granted)
            LastPinCheckUnavailable = false;
        return answer.Granted;
    }
}
