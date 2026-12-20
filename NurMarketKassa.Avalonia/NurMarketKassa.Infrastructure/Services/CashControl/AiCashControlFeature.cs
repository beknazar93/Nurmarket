namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-18 (ТЗ «ИИ-контроль кассы», этап 1; решение владельца: платный модуль <c>ai_cash_control</c>, цена только с сервера). Доступ к функциям модуля:
/// новые правила 3.1, норма кассира 3.2, сводка и инструменты советника 3.3, действия 3.4, окно «Контроль кассы» 3.5. Базовый контроль (журнал, пороги, Telegram, PIN старшего) от модуля не зависит.
/// Модуль «включён», когда сервер так ответил (users/company/modules/ или users/func-modules/); сервер модуль не знает — выключен, карточка Маркетплейса пишет «Цена уточняется».
/// Результат кешируется на несколько секунд: запись события на кассе не должна каждый раз читать реестр модулей (≤ 5 мс на событие).
/// Для проверки в программе, пока сервер модуль не завёл: переменная среды NURMARKET_AI_CASH_CONTROL=1 (только у того, кто запускает программу сам).
/// </summary>
public static class AiCashControlFeature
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
            if (Environment.GetEnvironmentVariable("NURMARKET_AI_CASH_CONTROL") == "1")
                return true;
            return CompanyModules.IsOn(ModuleIds.AiCashControl, false) || FuncModuleAccess.IsOn(ModuleIds.AiCashControl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: состояние модуля не прочитано ({ex.GetType().Name}) — считаем выключенным.", "WARNING");
            return false;
        }
    }

    /// <summary>Тесты: сбросить кеш.</summary>
    public static void ResetForTests()
    {
        lock (Gate)
        {
            _checkedAt = 0;
            _cached = false;
        }
        ForTests = null;
    }

    /// <summary>Журнал событий пишется: включён базовый контроль ИЛИ подключён модуль («при подключении модуля контроль работает сразу, без мастера» — решение владельца 18.12).</summary>
    public static bool ControlActive(FraudRules r) => r.Enabled || IsAvailable;
}
