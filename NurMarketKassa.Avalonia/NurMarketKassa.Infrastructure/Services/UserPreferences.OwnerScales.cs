using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (этап 4 «касса и программа владельца вместе»): настройки весов действующих клиентов лежат в папке программы владельца этого ПК.
/// Касса читает её user-settings.json ТОЛЬКО на чтение и только той же компании: льготный срок «Весов» и (по кнопке) копия настроек весов с этикетками.</summary>
public sealed partial class UserPreferences
{
    /// <summary>Для тестов: папка данных программы владельца.</summary>
    public static string? OwnerDirOverride { get; set; }

    /// <summary>%APPDATA%\NurMarketOwner. Из кассы в неё ничего не пишется.</summary>
    public static string OwnerDataDir => OwnerDirOverride ?? Path.Combine(AppPaths.Roaming, AppPaths.OwnerFolderName);

    private static readonly object OwnerReadSync = new();
    private static (string Path, DateTime Written, long Length, UserPreferencesDto? Dto) _ownerRead;

    /// <summary>Настройки программы владельца этой же компании; null — файла нет, он не читается или там другая (или неизвестная) компания.</summary>
    private static UserPreferencesDto? OwnerSettingsOfThisCompany()
    {
        var path = Path.Combine(OwnerDataDir, "user-settings.json");
        var info = new FileInfo(path);
        if (!info.Exists)
            return null;
        UserPreferencesDto? dto;
        lock (OwnerReadSync) // проверка весов зовётся часто — файл перечитывается, только когда он изменился
        {
            if (_ownerRead.Path != path || _ownerRead.Written != info.LastWriteTimeUtc || _ownerRead.Length != info.Length)
            {
                UserPreferencesDto? read = null;
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    read = JsonSerializer.Deserialize<UserPreferencesDto>(stream, JsonOpt);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    PosLogger.Log($"Настройки программы владельца не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                }
                _ownerRead = (path, info.LastWriteTimeUtc, info.Length, read);
            }
            dto = _ownerRead.Dto;
        }
        return dto is not null && !string.IsNullOrEmpty(Instance.LastDataAccountKey)
            && string.Equals(dto.LastDataAccountKey, Instance.LastDataAccountKey, StringComparison.OrdinalIgnoreCase)
            ? dto
            : null;
    }

    /// <summary>Программа владельца на этом ПК работала с той же компанией, что и эта программа.</summary>
    public static bool OwnerProgramSameCompany => OwnerSettingsOfThisCompany() is not null;

    /// <summary>Льгота «Весов», решённая программой владельца этой компании; null — не решалась или программы нет.</summary>
    public static DateTime? OwnerProgramScalesGraceUntil => OwnerSettingsOfThisCompany()?.ScalesGraceUntil;

    /// <summary>Переносит из настроек программы владельца то, что относится к весам с этикетками (адреса, порты, пароли, формат этикетки на весах). Только то, что в её файле есть.
    /// Не переносятся: правила чтения штрихкода на кассе (они приходят через облако), весы у кассы (COM), ключи и льгота. На диск не пишет — это делает вызывающий.</summary>
    public static bool ApplyOwnerLabelScaleSettings()
    {
        if (OwnerSettingsOfThisCompany() is not { } f)
            return false;
        var p = Instance;
        static void Text(string? value, Action<string> set)
        {
            if (!string.IsNullOrWhiteSpace(value))
                set(value);
        }
        static void Number(int? value, Action<int> set)
        {
            if (value is { } v)
                set(v);
        }

        Text(f.ScaleBrand, v => p.ScaleBrand = v);
        Text(f.ScaleNetworkIp, v => p.ScaleNetworkIp = v);
        // как при загрузке своих настроек: пара 4001/0000 — прежнее угаданное значение по умолчанию, не настройка
        var untouchedGuess = f.ScaleLanPort == 4001 && string.Equals(f.ScaleLanPassword, "0000", StringComparison.Ordinal);
        if (f.ScaleLanPort is > 0 && !untouchedGuess)
            p.ScaleLanPort = f.ScaleLanPort.Value;
        var password = WindowsDpapiHelper.UnprotectFromBase64(f.ScaleLanPasswordProtected);
        if (string.IsNullOrWhiteSpace(password) && !untouchedGuess)
            password = f.ScaleLanPassword;
        Text(password, v => p.ScaleLanPassword = v);
        if (f.ShtrikhDirectLan is { } direct)
            p.ShtrikhDirectLan = direct;
        Text(f.RongtaDataSource, v => p.RongtaDataSource = v);
        Number(f.RongtaServerPort, v => p.RongtaServerPort = v);
        Text(f.RongtaScaleIp, v => p.RongtaScaleIp = v);
        Number(f.RongtaScalePort, v => p.RongtaScalePort = v);
        Number(f.RongtaLanBarcodePrefix, v => p.RongtaLanBarcodePrefix = v);
        Number(f.RongtaLanShelfLifeDays, v => p.RongtaLanShelfLifeDays = v);
        Number(f.RongtaPricePoint, v => p.RongtaPricePoint = v);
        Number(f.RongtaBarcodeType, v => p.RongtaBarcodeType = v);
        if (f.RongtaServerBarcodeType is { } serverType)
            p.RongtaServerBarcodeType = serverType;
        else if (f.RongtaBarcodeType is not null)
            p.RongtaServerBarcodeType = null; // у владельца структура этикетки не выбиралась (или «Не записывать тип»)
        Number(f.ScaleKeyCount, v => p.ScaleKeyCount = v);
        Text(f.TmScaleIp, v => p.TmScaleIp = v);
        Text(f.TmScaleBarcodeFormat, v => p.TmScaleBarcodeFormat = v);
        Number(f.TmScalePort, v => p.TmScalePort = v);
        Number(f.TmScalePriceDecimals, v => p.TmScalePriceDecimals = v);
        Number(f.TmScalePricePoint, v => p.TmScalePricePoint = v);
        Number(f.TmScaleBarcodePrefix, v => p.TmScaleBarcodePrefix = v);
        Text(f.TmScaleDahuaBarcode, v => p.TmScaleDahuaBarcode = v);
        Text(f.TmScaleSendMode, v => p.TmScaleSendMode = v);
        Number(f.TmScaleShelfLifeDays, v => p.TmScaleShelfLifeDays = v);
        Text(f.ShtrikhPcConfig, v => p.ShtrikhPcConfig = v);
        Text(WindowsDpapiHelper.UnprotectFromBase64(f.ShtrikhPcPasswordProtected), v => p.ShtrikhPcPassword = v);
        Text(f.CasScaleConfig, v => p.CasScaleConfig = v);
        Text(f.MassaKScaleIp, v => p.MassaKScaleIp = v);
        Number(f.MassaKScalePort, v => p.MassaKScalePort = v);
        Number(f.MassaKBarcodePrefix, v => p.MassaKBarcodePrefix = v);
        Number(f.MassaKShelfLifeDays, v => p.MassaKShelfLifeDays = v);
        if (f.MassaKLatinNames is { } latin)
            p.MassaKLatinNames = latin;
        if (f.MassaKVerified == true)
            p.MassaKVerified = true;
        return true;
    }
}
