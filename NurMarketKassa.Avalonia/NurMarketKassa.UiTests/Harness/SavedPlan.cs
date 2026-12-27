using NurMarketKassa.Services;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-12-27: тариф «как при прошлом входе» (без связи) в UI-тестах. С 26.12 (аудит «Старта», Б1, 59533276) сохранённый тариф в <see cref="TariffGate"/> действует,
/// только если <see cref="UserPreferences.LastKnownPlanCompanyKey"/> совпадает с <see cref="UserPreferences.LastDataAccountKey"/> (тариф этой компании). Тесты, ставившие
/// одно <see cref="UserPreferences.LastKnownPlanName"/>, после этого молча шли как «Стандарт». Ставим, как пишет TariffGate.RememberPlan: имя, код и ключ компании
/// (так же поправлены unit-тесты в 55364d5d). <see cref="Keep"/> — вернуть прежние имя, код, ключ тарифа и ключ данных ПК (тесты не наследуют чужое состояние).</summary>
public static class SavedPlan
{
    /// <summary>Ключ данных ПК, если тест его не задал.</summary>
    public const string DefaultAccount = "c:ui-saved-plan";

    /// <summary>Сохранённый тариф этой компании: <paramref name="name"/> = null — тарифа нет. Вызывать ПОСЛЕ смены LastDataAccountKey (например, TariffBuilderFixture.Apply).</summary>
    public static void Set(string? name)
    {
        var p = UserPreferences.Instance;
        p.LastKnownPlanName = name;
        if (string.IsNullOrWhiteSpace(name))
        {
            p.LastKnownPlanCode = null;
            p.LastKnownPlanCompanyKey = null;
            return;
        }
        if (string.IsNullOrWhiteSpace(p.LastDataAccountKey))
            p.LastDataAccountKey = DefaultAccount;
        p.LastKnownPlanCode = TariffGate.PlanCodeByName(name);
        p.LastKnownPlanCompanyKey = p.LastDataAccountKey;
    }

    /// <summary>Запомнить имя, код, ключ тарифа и ключ данных ПК; Dispose возвращает их.</summary>
    public static IDisposable Keep()
    {
        var p = UserPreferences.Instance;
        var saved = (p.LastKnownPlanName, p.LastKnownPlanCode, p.LastKnownPlanCompanyKey, p.LastDataAccountKey);
        return new Restore(() =>
        {
            p.LastKnownPlanName = saved.LastKnownPlanName;
            p.LastKnownPlanCode = saved.LastKnownPlanCode;
            p.LastKnownPlanCompanyKey = saved.LastKnownPlanCompanyKey;
            p.LastDataAccountKey = saved.LastDataAccountKey;
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
