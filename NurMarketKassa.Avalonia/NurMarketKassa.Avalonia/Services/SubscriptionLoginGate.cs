using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// 2026-11-30 (задача H, владелец): «истёк срок подписки — не выкидывать с ошибкой, а возвращать на экран логин/пароль».
/// Раньше при входе с истёкшим сроком оболочка (касса и программа владельца) показывала окно-«ошибку» («Закрыть / Отложить ошибку /
/// Написать в поддержку»), открывала браузер, возвращала false — и программа закрывалась (Shutdown); сохранённый вход не стирался,
/// поэтому каждый запуск повторял то же самое и до экрана входа не доходил. Теперь оболочка только ПОМЕЧАЕТ причину здесь
/// (<see cref="Block"/>) и возвращает false, а запуск (App) и окно входа (LoginWindow) показывают экран входа с этим текстом.
/// Один механизм для кассы и программы владельца. Данные не трогаются: pos_local.db (очередь продаж, смены, отложенные чеки),
/// pending_shift_closes.json и настройки на месте; сохранённый вход (auth.dat) не стирается — после продления вход проходит без перезапуска.
/// </summary>
public static class SubscriptionLoginGate
{
    private static readonly object Sync = new();
    private static string? _pending;

    /// <summary>Помечает «вход отклонён: подписка истекла» и запоминает текст для экрана входа.</summary>
    public static void Block(SubscriptionStatus status)
    {
        PosLogger.Log(
            $"Subscription expired: end_date={status.EndDate:yyyy-MM-dd}, daysRemaining={status.DaysRemaining} — вход отклонён, показываем экран входа (данные и сохранённый вход не трогаем).",
            "WARNING");
        lock (Sync)
            _pending = Text(status.EndDate);
    }

    /// <summary>Во время работы (монитор срока у кассы и у программы владельца): срок по сохранённой дате истёк — перед выходом сверяемся с сервером,
    /// чтобы не выкинуть человека по старой дате, если подписку уже оплатили. Возвращает статус, если срок истёк и по свежему ответу (или сервер недоступен);
    /// null — не истёк (или даты нет). Сохранённый вход и данные не трогает.</summary>
    public static async Task<SubscriptionStatus?> ExpiredAfterServerCheckAsync(IAuthApiService authApi, CancellationToken ct)
    {
        var status = CompanyInfoService.GetCachedSubscriptionStatus();
        if (status is not { IsExpired: true })
            return null;
        try
        {
            var fresh = await CompanyInfoService.RefreshAsync(authApi, ct).ConfigureAwait(true);
            if (fresh is not null)
                status = fresh;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Subscription expiry: сверка с сервером не удалась ({ex.Message}) — решаем по сохранённой дате.", "WARNING");
        }

        return status.IsExpired ? status : null;
    }

    /// <summary>Вход отклонён из-за истёкшей подписки и причину ещё никто не забрал.</summary>
    public static bool IsRaised
    {
        get { lock (Sync) return _pending is not null; }
    }

    /// <summary>Забирает текст причины (и снимает пометку); null — вход не отклонялся из-за подписки.</summary>
    public static string? TakePending()
    {
        lock (Sync)
        {
            var text = _pending;
            _pending = null;
            return text;
        }
    }

    /// <summary>Сбросить пометку (тесты, успешный вход).</summary>
    public static void Clear()
    {
        lock (Sync)
            _pending = null;
    }

    /// <summary>Текст для экрана входа — на 5 языках; дата — конец оплаченного срока.</summary>
    public static string Text(DateTimeOffset endDate)
    {
        var d = endDate.ToString("dd.MM.yyyy");
        return Tr.T(
            $"Срок подписки истёк {d}. Продлите на nurcrm.kg и войдите снова. Данные и неотправленные продажи сохранены.",
            $"Жазылуунун мөөнөтү {d} бүттү. nurcrm.kg сайтында узартып, кайра кириңиз. Маалыматтар жана жиберилбеген сатуулар сакталды.",
            $"Your subscription expired on {d}. Renew it at nurcrm.kg and sign in again. Your data and unsent sales are saved.",
            $"Abonelik süresi {d} tarihinde doldu. nurcrm.kg adresinden uzatıp yeniden giriş yapın. Verileriniz ve gönderilmemiş satışlar saklandı.",
            $"Obuna muddati {d} sanasida tugadi. nurcrm.kg saytida uzaytirib, qayta kiring. Ma'lumotlar va yuborilmagan sotuvlar saqlangan.");
    }
}
