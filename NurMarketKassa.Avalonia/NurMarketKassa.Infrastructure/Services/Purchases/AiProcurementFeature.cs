namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-19 (ТЗ «ИИ-закупщик», этап 1): доступ к модулю Маркетплейса <c>ai_procurement</c> (окно «ИИ-закупщик», черновики по поставщикам, сравнение цен). Платный, цена только серверная.
/// «Включён», когда сервер так ответил (users/company/modules/ или users/func-modules/); сервер модуль не знает — выключен, карточка Маркетплейса пишет «Цена уточняется».
/// Без модуля «Рекомендуемый заказ» и «Заказ по минимуму» работают как раньше. Результат кешируется на несколько секунд (как <see cref="AiCashControlFeature"/>).
/// Для проверки, пока сервер модуль не завёл: переменная среды NURMARKET_AI_PROCUREMENT=1 (только у того, кто запускает программу сам).
/// </summary>
public static class AiProcurementFeature
{
    private static readonly object Gate = new();
    private static long _checkedAt;
    private static bool _cached;
    private static bool _hooked;

    /// <summary>Только для тестов: принудительно включить/выключить (null — по реестру модулей).</summary>
    public static bool? ForTests { get; set; }

    private static long NowMs => Environment.TickCount64;

    public static bool IsAvailable
    {
        get
        {
            if (ForTests is { } forced)
                return forced;
            lock (Gate)
            {
                if (!_hooked)
                {
                    _hooked = true;
                    TariffGate.PacksChanged += () => { lock (Gate) _checkedAt = 0; }; // подключили/выключили модуль — следующее обращение перечитает
                }
                var now = NowMs;
                if (_checkedAt != 0 && now - _checkedAt < 5000)
                    return _cached;
                _cached = Compute();
                _checkedAt = Math.Max(1, now);
                return _cached;
            }
        }
    }

    private static bool Compute()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("NURMARKET_AI_PROCUREMENT") == "1")
                return true;
            return CompanyModules.IsOn(ModuleIds.AiProcurement, false) || FuncModuleAccess.IsOn(ModuleIds.AiProcurement);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-закупщик: состояние модуля не прочитано ({ex.GetType().Name}) — считаем выключенным.", "WARNING");
            return false;
        }
    }

    /// <summary>Тесты: сбросить кеш и принудительное значение.</summary>
    public static void ResetForTests()
    {
        lock (Gate)
        {
            _checkedAt = 0;
            _cached = false;
        }
        ForTests = null;
    }
}
