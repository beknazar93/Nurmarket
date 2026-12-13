using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services.Hardware;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12: карточки PLU для весов CAS (окно «Весы», BuildCasRecords → MakeCasRecord) несут отдел из настройки «Отдел на весах», а не префикс штрихкода
/// (раньше префикс 20 уходил отделом — весы CAS искали товар в своём отделе 1 и писали «данных нет»). Ни окна, ни весов: проверяется сборка записи и строка файла CL-Works.</summary>
public sealed class CasDepartmentRecordsUiTests
{
    [Theory]
    [InlineData(1, 25)]
    [InlineData(20, 20)]
    [InlineData(3, 29)]
    [InlineData(99, 20)]
    public void Record_CarriesDepartmentSetting_NotBarcodePrefix(int department, int prefix)
    {
        var s = new CasScaleSettings { BarcodePrefix = prefix, Department = department, PricePoint = 2, BarcodeNumber = 4, LabelNumber = 5 }.Normalize();
        var record = ScalesPluWindow.MakeCasRecord(s, 7, 123, "Яблоки красные", true, 120m);

        record.Department.Should().Be(department);
        record.PluNumber.Should().Be(7);
        record.ItemCode.Should().Be(123);
        record.UnitPriceUnits.Should().Be(12000);
        record.BarcodeNumber.Should().Be(4);
        record.LabelNumber.Should().Be(5);
        CasProtocol.Validate(record).Should().Be(CasPluProblem.None);
        CasProtocol.BuildPluStruct(record)[0].Should().Be((byte)department);
        CasCsvWriter.BuildLine(record, 2).Should().StartWith(department + ",7,1,123,");
    }

    [Fact]
    public void NewSettingsWithoutSavedConfig_WriteToDepartmentOne()
    {
        var record = ScalesPluWindow.MakeCasRecord(CasScaleSettings.Parse(null), 1, 1, "Сыр", true, 650m);
        record.Department.Should().Be(1);
    }

    [Fact]
    public void OldSavedSettings_KeepWritingToPrefixDepartment()
    {
        var s = CasScaleSettings.Parse("{\"Ip\":\"192.168.1.80\",\"BarcodePrefix\":25}");
        ScalesPluWindow.MakeCasRecord(s, 1, 1, "Сыр", true, 650m).Department.Should().Be(25);
    }
}
