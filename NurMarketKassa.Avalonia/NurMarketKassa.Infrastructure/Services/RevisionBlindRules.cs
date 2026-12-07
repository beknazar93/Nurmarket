namespace NurMarketKassa.Services;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 1 «слепая ревизия»; решение владельца): чистые правила «кто что видит» в ревизии склада — без окон и настроек,
/// чтобы их проверяли тестами. Владелец и администратор («старшие») видят всё всегда. Кассир при включённой настройке «Ревизия вслепую» не видит учётный остаток, разницу
/// и деньги по расхождению, пока старший не подтвердил PIN-ом или бейджем; остатки на вкладке «Склад» у него скрыты, пока идёт ревизия (есть открытый подсчёт или черновик).</summary>
public static class RevisionBlindRules
{
    /// <summary>Считающий «слеп»: настройка включена, а он не старший.</summary>
    public static bool IsBlindFor(bool settingOn, bool isSenior) => settingOn && !isSenior;

    /// <summary>Показывать учёт, разницу, деньги по расхождению, «Факт равен учёту», фильтр «С расхождением»: не слеп, либо старший уже подтвердил (<paramref name="revealed"/>).</summary>
    public static bool ShowBook(bool settingOn, bool isSenior, bool revealed) => !IsBlindFor(settingOn, isSenior) || revealed;

    /// <summary>Скрыть остатки на вкладке «Склад»: слепой кассир и ревизия идёт (открыт подсчёт или есть черновик). Старшему и при выключенной настройке — не скрываем.</summary>
    public static bool HideWarehouseStock(bool settingOn, bool isSenior, bool revisionActive) => IsBlindFor(settingOn, isSenior) && revisionActive;

    /// <summary>Можно ли открыть расхождения: старший — сразу, остальные — только после подтверждения старшего (PIN владельца или бейдж).</summary>
    public static bool MayRevealDifferences(bool isSenior, bool confirmedBySenior) => isSenior || confirmedBySenior;

    /// <summary>Кассиру в слепом режиме в выгрузке черновика колонки учёта/разницы не отдаём — выгрузку открываем только после подтверждения старшего.</summary>
    public static bool MayExportDraft(bool settingOn, bool isSenior, bool revealed) => ShowBook(settingOn, isSenior, revealed);

    /// <summary>Короткая приписка к примечанию акта (5 языков): кто подтвердил показ расхождений и сколько позиций пересчитано после показа. Пусто, если подтверждения не было.</summary>
    public static string NoteSuffix(string? approver, int recountedAfterReveal)
    {
        if (string.IsNullOrWhiteSpace(approver))
            return "";
        var who = approver.Trim();
        if (who.Length > 30)
            who = who[..30];
        var text = Tr.T($"Слепая ревизия, расхождения показал: {who}", $"Сокур ревизия, айырмаларды көрсөттү: {who}", $"Blind stocktake, differences shown by: {who}",
            $"Kör sayım, farkları gösteren: {who}", $"Ko'r inventarizatsiya, farqlarni ko'rsatdi: {who}");
        if (recountedAfterReveal > 0)
            text += "; " + Tr.T($"пересчитано после показа: {recountedAfterReveal}", $"көрсөткөндөн кийин кайра саналды: {recountedAfterReveal}", $"recounted after the reveal: {recountedAfterReveal}",
                $"gösterimden sonra yeniden sayılan: {recountedAfterReveal}", $"ko'rsatilgandan keyin qayta sanaldi: {recountedAfterReveal}");
        return text;
    }
}

/// <summary>2026-12-07 (аудит 07.12, дыра №8): слепая ревизия обходилась — остаток виден на плитках и в списке ГЛАВНОГО экрана кассы. Общее состояние «ревизия идёт» для главного экрана:
/// окно «Склад» сообщает, что подсчёт открыт (<see cref="SetSessionOpen"/>), хранилище черновика — что черновик есть/удалён (<see cref="NoteDraft"/>); каталог кассы по <see cref="Changed"/>
/// скрывает остаток слепому кассиру (<see cref="HideStockOnMainScreen"/>). Старшему и при выключенной настройке — ничего не скрывается.</summary>
public static class RevisionBlindGate
{
    private static int _open;
    private static bool? _draft;

    /// <summary>Состояние «ревизия идёт» изменилось (поток любой).</summary>
    public static event Action? Changed;

    public static void SetSessionOpen(bool open)
    {
        var value = open ? 1 : 0;
        if (Interlocked.Exchange(ref _open, value) != value)
            Raise();
    }

    public static void NoteDraft(bool exists)
    {
        if (_draft == exists)
            return;
        _draft = exists;
        Raise();
    }

    /// <summary>Перечитать (например, после смены настройки «Ревизия вслепую» или входа другого сотрудника).</summary>
    public static void Refresh() => Raise();

    /// <summary>Только для тестов: забыть состояние.</summary>
    public static void ResetForTests()
    {
        Interlocked.Exchange(ref _open, 0);
        _draft = null;
    }

    private static bool DraftExists()
    {
        try
        {
            return _draft ??= RevisionDraftStore.Peek() is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Ревизия: черновик не прочитан при проверке скрытия остатков на главном экране ({ex.Message}).", "WARNING");
            return false;
        }
    }

    /// <summary>Скрыть остатки на главном экране кассы: настройка включена, кассир не старший, подсчёт открыт или остался черновик.</summary>
    public static bool HideStockOnMainScreen(bool settingOn, bool isSenior) =>
        settingOn && RevisionBlindRules.HideWarehouseStock(settingOn, isSenior, Volatile.Read(ref _open) > 0 || DraftExists());

    private static void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Ревизия: обработчик скрытия остатков не отработал ({ex.Message}).", "WARNING"); }
    }
}
