namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел»): доступ к модулю Маркетплейса <c>meat_counter</c> — наборы («для плова»), кнопки суммы при взвешивании, полоса «Окупаемость» над каталогом, отчёт «Мясо» у владельца. Платный, цена только серверная.
/// «Включён», когда сервер так ответил (users/company/modules/ или users/func-modules/); сервер модуль не знает — выключен, карточка Маркетплейса пишет «Цена уточняется».
/// Выключен — касса и программа владельца ведут себя как раньше, ничего нового не видно. Результат кешируется на несколько секунд (как <see cref="AiProcurementFeature"/>).
/// Для проверки, пока сервер модуль не завёл: переменная среды NURMARKET_MEAT_COUNTER=1 (только у того, кто запускает программу сам).
/// </summary>
public static class MeatCounterFeature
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
            if (Environment.GetEnvironmentVariable("NURMARKET_MEAT_COUNTER") == "1")
                return true;
            return CompanyModules.IsOn(ModuleIds.MeatCounter, false) || FuncModuleAccess.IsOn(ModuleIds.MeatCounter);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Мясной отдел: состояние модуля не прочитано ({ex.GetType().Name}) — считаем выключенным.", "WARNING");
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
