using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-11-06 (В14): один поддельный NurCRM (WireMock, FakeNurCrmServer из проекта обычных тестов — по ссылке на файл) на весь прогон окон:
/// хост служб кассы (TestHost) создаётся один раз и смотрит на его адрес. Перед каждым сценарием — <see cref="Reset"/> (чистый журнал запросов и стандартные заглушки).</summary>
public static class UiFake
{
    private static readonly Lazy<FakeNurCrmServer> Lazy = new(() => new FakeNurCrmServer());

    public static FakeNurCrmServer Server => Lazy.Value;

    public static string Url => Server.Url;

    /// <summary>Снимает все заглушки и журнал запросов, возвращает стандартные (вход, профиль, товары, оплата, возврат, смена).</summary>
    public static FakeNurCrmServer Reset()
    {
        var s = Server;
        // 2026-11-19: защита «двойного нажатия» (0,7 с) помнит диалоги прошлых сценариев — в полном прогоне они ещё «открыты» и гасили чужие диалоги.
        NurMarketKassa.AvaloniaHost.Views.Dialogs.PosDialogHost.ResetDuplicateGuardForTests();
        NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.ResetForTests();
        // 2026-11-28: сохранённая копия списка поставщиков (работа без связи) от прежнего сценария не должна подменять «сбой сервера» следующего (окна «Поставщики», «Закупки»).
        NurMarketKassa.Services.SuppliersSnapshotStore.ResetForTests();
        // 2026-12-22 (повторный аудит 22.12, п. 10): кэш отчётов сервера и «По категориям» теперь живёт дольше и не сбрасывается любой продажей —
        // сводка прошлого сценария не должна подменять «сбой сервера» следующего
        NurMarketKassa.Services.Api.SalesApiService.InvalidateReportCache();
        NurMarketKassa.Services.CategoryAnalyticsData.InvalidateCache();
        s.Server.Reset();
        s.StubLogin();
        s.StubProfile();
        s.StubProducts();
        s.StubCheckout();
        s.StubReturn();
        s.StubShiftOpen();
        return s;
    }
}
