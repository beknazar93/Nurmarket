using FluentAssertions;
using NurMarketKassa.Services.Hardware;
using Xunit;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-11 (аудит Android 11.12, п. 5.1 и 3.3): обновлятор Android выбирает APK по архитектуре аппарата и проверяет место до загрузки.</summary>
public class AndroidApkPickerTests
{
    [Theory]
    [InlineData("nurmarket-kassa-1.18.7-arm64-v8a.apk", "arm64-v8a")]
    [InlineData("nurmarket-kassa-1.18.7-armeabi-v7a.apk", "armeabi-v7a")]
    [InlineData("kg.nurmarket.kassa-x86_64-Signed.apk", "x86_64")]
    [InlineData("kassa_x86.apk", "x86")]
    [InlineData("nurmarket-kassa-android-1.18.7.apk", null)]
    [InlineData("kg.nurmarket.kassa-Signed.apk", null)]
    public void AbiOf_reads_architecture_from_file_name(string name, string? abi) =>
        AndroidApkPicker.AbiOf(name).Should().Be(abi);

    [Fact]
    public void Sunmi_T2_Mini_32_bit_gets_armeabi_v7a_not_the_first_apk()
    {
        var names = new[] { "k-arm64-v8a.apk", "k-armeabi-v7a.apk", "k-x86_64.apk" };
        AndroidApkPicker.Pick(names, new[] { "armeabi-v7a", "armeabi" }).Should().Be(1);
    }

    [Fact]
    public void Device_order_of_preference_wins()
    {
        var names = new[] { "k-armeabi-v7a.apk", "k-arm64-v8a.apk" };
        AndroidApkPicker.Pick(names, new[] { "arm64-v8a", "armeabi-v7a", "armeabi" }).Should().Be(1);
    }

    [Fact]
    public void Universal_apk_when_no_architecture_matches_or_single_apk()
    {
        AndroidApkPicker.Pick(new[] { "k-x86_64.apk", "k-universal.apk" }, new[] { "arm64-v8a" }).Should().Be(1);
        AndroidApkPicker.Pick(new[] { "nurmarket-kassa-android-1.18.7.apk" }, new[] { "armeabi-v7a" }).Should().Be(0);
    }

    [Fact]
    public void Foreign_architecture_only_gives_nothing()
    {
        AndroidApkPicker.Pick(new[] { "k-arm64-v8a.apk" }, new[] { "armeabi-v7a" }).Should().Be(-1, "Android отказал бы в установке");
        AndroidApkPicker.Pick(System.Array.Empty<string>(), new[] { "armeabi-v7a" }).Should().Be(-1);
    }

    [Fact]
    public void Free_space_needs_twice_the_apk_plus_reserve()
    {
        const long mb = 1024L * 1024;
        AndroidApkPicker.RequiredFreeBytes(160 * mb).Should().Be(370 * mb);
        AndroidApkPicker.RequiredFreeBytes(0).Should().Be(650 * mb, "размер неизвестен — считаем 300 МБ");
        AndroidApkPicker.HasRoom(300 * mb, 160 * mb).Should().BeFalse();
        AndroidApkPicker.HasRoom(400 * mb, 160 * mb).Should().BeTrue();
        AndroidApkPicker.HasRoom(-1, 160 * mb).Should().BeTrue("свободное место не узнали — загрузке не мешаем");
    }
}
