using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (ответ Умара 28.11, «checkout с тем же Idempotency-Key безопасен»): два новых ответа сервера на повтор оплаты pos/checkout/ с прежним ключом.
/// • 409 <c>in_progress</c> + заголовок Retry-After: 1 — первый запрос с этим ключом сервер ещё выполняет. Это не авария и не отказ: повторить ТЕМ ЖЕ ключом через секунду
///   (до <see cref="MaxInProgressRetries"/> раз), только потом — очередь с этим же ключом (досылка повторит так же). Сервер при этом жив, аварию («Автономно») не объявляем.
/// • 409 <c>idempotency_conflict</c> — ключ уже занят запросом с ДРУГИМ телом (сравнивается всё тело, кроме source / device_key / device_name). Повторять то же самое вслепую бессмысленно:
///   ответ будет тот же. Касса не шлёт заново, пишет в журнал (без тела чека), а чек из очереди сверяется по ключу и уходит на проверку человеку.
/// Раньше обе ошибки были просто «409 — временно, повторить»: идемпотентный конфликт повторялся бесконечно и вставал в очереди навсегда.</summary>
public static class CheckoutIdempotency
{
    public const string InProgressCode = "in_progress";
    public const string ConflictCode = "idempotency_conflict";

    /// <summary>Сколько раз подряд повторяем запрос после «ещё выполняется» (с паузой Retry-After), прежде чем отдать чек очереди.</summary>
    public const int MaxInProgressRetries = 3;

    /// <summary>Пауза по умолчанию, если сервер не назвал срок (Retry-After: 1).</summary>
    public static readonly TimeSpan DefaultInProgressWait = TimeSpan.FromSeconds(1);

    /// <summary>Не дольше этого ждём один раз (сервер мог назвать большой срок — оплата не должна висеть).</summary>
    public static readonly TimeSpan MaxInProgressWait = TimeSpan.FromSeconds(5);

    /// <summary>409 «запрос с этим ключом ещё выполняется»: код in_progress в теле (code / error / state / detail); у ответа без тела — не распознаётся (тогда 409 остаётся «временным», как раньше).</summary>
    public static bool IsInProgress(Exception? ex) => ex is ApiException { StatusCode: 409 } api && (ServerErrorCodes.Is(api, InProgressCode) || PayloadMentions(api, InProgressCode));

    /// <summary>409 «ключ уже использован с другим телом запроса».</summary>
    public static bool IsConflict(Exception? ex) => ex is ApiException { StatusCode: 409 } api && (ServerErrorCodes.Is(api, ConflictCode) || PayloadMentions(api, ConflictCode));

    /// <summary>Любой из двух ответов этого раздела (для решения «это не авария сервера»).</summary>
    public static bool IsIdempotency409(Exception? ex) => IsInProgress(ex) || IsConflict(ex);

    /// <summary>Сколько ждать перед повтором после in_progress: заголовок Retry-After, иначе retry_after из тела, иначе секунда; не меньше секунды и не больше <see cref="MaxInProgressWait"/>.</summary>
    public static TimeSpan InProgressWait(Exception? ex)
    {
        var seconds = (ex as ApiException)?.RetryAfterHeaderSeconds ?? ServerErrorCodes.RetryAfterSeconds(ex);
        if (seconds is not { } s || s <= 0)
            return DefaultInProgressWait;
        var wait = TimeSpan.FromSeconds(s);
        return wait > MaxInProgressWait ? MaxInProgressWait : wait;
    }

    private static bool PayloadMentions(ApiException api, string code)
    {
        if (api.Payload is not { ValueKind: JsonValueKind.Object or JsonValueKind.String } payload)
            return false;
        try
        {
            return payload.GetRawText().Contains(code, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Строка для журнала (без тела чека и без ключей доступа): код, ключ повтора и ответ сервера до 300 знаков.</summary>
    public static string DescribeForLog(ApiException api, string? key)
    {
        string raw;
        try
        {
            raw = api.Payload is { } p ? p.GetRawText() : api.Message;
        }
        catch (InvalidOperationException)
        {
            raw = api.Message;
        }
        raw = (raw ?? "").Replace('\r', ' ').Replace('\n', ' ');
        return $"{api.StatusCode} ключ {key ?? "—"}: {(raw.Length > 300 ? raw[..300] + "…" : raw)}";
    }

    /// <summary>Чек из очереди: сервер ответил idempotency_conflict — состав запроса при досылке отличается от первой отправки с этим ключом (досылка добавляет offline / sold_at / cashbox, оплата — print_receipt).
    /// Текст для «Требует проверки»: деньги и чек сохранены, повтор вслепую не идёт.</summary>
    public static string ConflictReviewText() => Tr.T(
        "Требует проверки: сервер не принял повторную отправку чека — с этим ключом он уже получил запрос с другим составом (idempotency_conflict). Чек и деньги сохранены. Проверьте в «Продажах» (на сайте), есть ли этот чек: если есть — нажмите «Проведён на сервере» (не «Закрыть без отправки»), если нет — проведите вручную.",
        "Текшерүү керек: сервер чекти кайра жөнөтүүнү кабыл алган жок — бул ачкыч менен ал мурун башка курамдагы өтүнүч алган (idempotency_conflict). Чек жана акча сакталды. «Сатуулардан» (сайтта) бул чек бар-жогун текшериңиз: бар болсо — «Серверде өткөрүлгөн» баскычын басыңыз («Жөнөтпөй жабуу» эмес), жок болсо — кол менен өткөрүңүз.",
        "Needs review: the server did not accept the re-sent receipt — it already received a request with a different content under this key (idempotency_conflict). The receipt and the money are saved. Check “Sales” (on the website) for this receipt: if it is there, press “Posted on the server” (not “Close without sending”); if not, post it by hand.",
        "Kontrol gerekli: sunucu fişin yeniden gönderimini kabul etmedi — bu anahtarla zaten farklı içerikli bir istek almıştı (idempotency_conflict). Fiş ve para saklandı. «Satışlar»da (sitede) bu fişin olup olmadığına bakın: varsa «Sunucuda işlendi»ye basın («Göndermeden kapat» değil), yoksa elle işleyin.",
        "Tekshirish kerak: server chekni qayta yuborishni qabul qilmadi — bu kalit bilan u avval boshqa tarkibli so'rov olgan (idempotency_conflict). Chek va pul saqlandi. «Sotuvlar»da (saytda) bu chek bor-yo'qligini tekshiring: bo'lsa — «Serverda o'tkazilgan»ni bosing («Yubormasdan yopish» emas), bo'lmasa — qo'lda o'tkazing.");
}
