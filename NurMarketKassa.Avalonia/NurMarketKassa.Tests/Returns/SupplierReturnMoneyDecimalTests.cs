using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Returns;

/// <summary>2026-12-26 (аудит владельца): деньги правки возврата поставщику — decimal. Итог строк точный (без хвостов double), сравнение «было/стало»
/// без допуска 0,004; double-версии дают те же числа (на сервер уходит то же), тело PATCH не меняется.</summary>
[Collection("UserPreferences")]
public sealed class SupplierReturnMoneyDecimalTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public SupplierReturnMoneyDecimalTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static SupplierReturnEditLine Line(string id, double qty, double price) => new(id, "p" + id, "Товар " + id, "шт", qty, price, 0, "");

    [Fact]
    public void Totals_are_exact_decimal_and_match_double_versions()
    {
        var lines = new[] { Line("1", 1, 0.1), Line("2", 1, 0.2), Line("3", 3, 33.3333) };
        SupplierReturnEdit.TotalMoney(lines).Should().Be(0.30m + 100.00m);
        lines[2].TotalMoney.Should().Be(100.00m, "3 × 33,3333 = 99,9999 → 100,00 до копейки от нуля");
        ReturnLineMath.LineTotalMoney(2.5, 10.005, 0).Should().Be(25.01m);
        // double-версии — то же значение (ничего не поменялось для остального кода и сервера)
        SupplierReturnEdit.Total(lines).Should().Be((double)SupplierReturnEdit.TotalMoney(lines));
        ReturnLineMath.LineTotal(2.5, 10.005, 0).Should().Be(25.01);
    }

    [Fact]
    public void Preview_money_line_only_when_total_really_changed()
    {
        var original = new[] { Line("1", 1, 0.1), Line("2", 1, 0.2) };
        // другой состав, та же сумма до копейки — денежной строки нет
        var same = new[] { Line("1", 2, 0.1), Line("2", 0.5, 0.2) };
        SupplierReturnEdit.Preview(original, same, "cash").Should().NotContain(s => s.StartsWith("Деньги"));
        // разница ровно 1 копейка — уже изменение (раньше допуск 0,004 съедал бы меньшие хвосты, теперь сравнение точное)
        var cent = new[] { Line("1", 1, 0.11), Line("2", 1, 0.2) };
        SupplierReturnEdit.Preview(original, cent, "cash").Should().Contain(s => s.StartsWith("Деньги") && s.Contains("0,01"));
    }
}
