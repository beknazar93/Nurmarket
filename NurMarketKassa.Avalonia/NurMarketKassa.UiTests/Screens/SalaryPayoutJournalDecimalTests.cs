using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (аудит владельца №16, п. 7): журнал выплат зарплаты (salary_payouts.json) — суммы теперь decimal. Старый файл, записанный
/// при double (1234.5, 1234.5599999999999, 1E3), читается; новая запись — то же число JSON, формат файла прежний.</summary>
public sealed class SalaryPayoutJournalDecimalTests
{
    // те же параметры, что у журнала (SalaryPayoutService.JsonOpts)
    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    // SalaryPayoutService — internal в сборке приложения: тип записи журнала берём по имени
    private static readonly Type RecordType = typeof(NurMarketKassa.AvaloniaHost.App).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.SalaryPayoutService+SalaryPayoutRecord", throwOnError: true)!;

    private static decimal AmountOf(object record) => (decimal)RecordType.GetProperty("Amount")!.GetValue(record)!;

    [Fact]
    public void OldDoubleJournal_ReadsAsDecimal()
    {
        const string old = """
            [
              {"Key":"k1","CompanyId":"c","UserId":"u1","Employee":"Айбек","PeriodFrom":"2026-12-01T00:00:00","PeriodTo":"2026-12-15T00:00:00","Amount":1234.5,"Status":"ok"},
              {"Key":"k2","CompanyId":"c","UserId":"u1","Employee":"Айбек","PeriodFrom":"2026-12-01T00:00:00","PeriodTo":"2026-12-15T00:00:00","Amount":1234.5599999999999,"Status":"ok"},
              {"Key":"k3","CompanyId":"c","UserId":"u1","Employee":"Айбек","PeriodFrom":"2026-12-01T00:00:00","PeriodTo":"2026-12-15T00:00:00","Amount":1E3,"Status":"ok"},
              {"Key":"k4","CompanyId":"c","UserId":"u1","Employee":"Айбек","PeriodFrom":"2026-12-01T00:00:00","PeriodTo":"2026-12-15T00:00:00","Amount":15000,"Status":"sending"}
            ]
            """;
        var list = ((System.Collections.IEnumerable)JsonSerializer.Deserialize(old, typeof(List<>).MakeGenericType(RecordType), Opts)!).Cast<object>().ToList();
        list.Select(AmountOf).Should().Equal(1234.5m, 1234.5599999999999m, 1000m, 15000m);
        Math.Round(AmountOf(list[1]), 2, MidpointRounding.AwayFromZero).Should().Be(1234.56m);
    }

    [Fact]
    public void NewRecord_WrittenAsPlainJsonNumber()
    {
        var rec = Activator.CreateInstance(RecordType)!;
        RecordType.GetProperty("Amount")!.SetValue(rec, 1234.50m);
        var json = JsonSerializer.Serialize(rec, RecordType, Opts);
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("Amount").ValueKind.Should().Be(JsonValueKind.Number);
        doc.RootElement.GetProperty("Amount").GetDecimal().Should().Be(1234.5m);
    }
}
