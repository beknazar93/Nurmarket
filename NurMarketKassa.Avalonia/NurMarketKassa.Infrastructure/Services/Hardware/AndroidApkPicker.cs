namespace NurMarketKassa.Services.Hardware;

/// <summary>2026-12-11 (аудит Android 11.12, п. 5.1 и топ-2): выбор APK из выпуска GitHub по архитектуре аппарата и проверка места
/// перед загрузкой обновления. Чистые функции (тесты), Android вызывает их из AndroidApkUpdateService.
///
/// Раньше обновлятор брал ПЕРВЫЙ .apk выпуска: если выпуск разложен по архитектурам (…-arm64-v8a.apk, …-armeabi-v7a.apk, …-x86_64.apk),
/// 32-битный Sunmi T2 Mini (Android 7.1, armeabi-v7a) мог получить 64-битный APK — установка не прошла бы. Теперь: первый APK с
/// архитектурой из списка аппарата (Build.SupportedAbis — в порядке предпочтения), иначе универсальный (без архитектуры в имени),
/// иначе — ничего (чужая архитектура хуже, чем «обновления нет»: Android откажет в установке).</summary>
public static class AndroidApkPicker
{
    /// <summary>Метки архитектур в имени файла: каноническое имя ABI → варианты написания.</summary>
    private static readonly (string Abi, string[] Tokens)[] Known =
    {
        ("arm64-v8a", new[] { "arm64-v8a", "arm64_v8a", "arm64" }),
        ("armeabi-v7a", new[] { "armeabi-v7a", "armeabi_v7a", "armv7", "armeabi" }),
        ("x86_64", new[] { "x86_64", "x86-64", "x64" }),
        ("x86", new[] { "x86" }),
    };

    /// <summary>Архитектура, указанная в имени APK; null — универсальный APK (архитектуры в имени нет).</summary>
    public static string? AbiOf(string fileName)
    {
        var name = (fileName ?? "").ToLowerInvariant();
        foreach (var (abi, tokens) in Known)
            foreach (var token in tokens)
            {
                var at = name.IndexOf(token, StringComparison.Ordinal);
                while (at >= 0)
                {
                    var before = at == 0 ? '-' : name[at - 1];
                    var afterIndex = at + token.Length;
                    var after = afterIndex >= name.Length ? '.' : name[afterIndex];
                    // метка — отдельным словом: «x86» не должен совпасть внутри «x86_64», «arm64» — внутри «arm64-v8a» (тот проверен раньше)
                    if (!char.IsLetterOrDigit(before) && after is '.' or '-' or '_' && !(abi == "x86" && name.AsSpan(afterIndex).StartsWith("_64")))
                        return abi;
                    at = name.IndexOf(token, at + 1, StringComparison.Ordinal);
                }
            }
        return null;
    }

    /// <summary>Индекс подходящего APK в списке имён: архитектуры аппарата по порядку предпочтения, затем универсальный; -1 — ничего не подходит.</summary>
    public static int Pick(IReadOnlyList<string> apkNames, IReadOnlyList<string>? deviceAbis)
    {
        ArgumentNullException.ThrowIfNull(apkNames);
        var abis = AbiOfEach(apkNames);
        foreach (var deviceAbi in deviceAbis ?? Array.Empty<string>())
        {
            var wanted = (deviceAbi ?? "").Trim().ToLowerInvariant();
            for (var i = 0; i < abis.Length; i++)
                if (abis[i] == wanted)
                    return i;
        }
        for (var i = 0; i < abis.Length; i++)
            if (abis[i] is null)
                return i;
        return -1;
    }

    private static string?[] AbiOfEach(IReadOnlyList<string> names)
    {
        var result = new string?[names.Count];
        for (var i = 0; i < names.Count; i++)
            result[i] = AbiOf(names[i]);
        return result;
    }

    /// <summary>Сколько свободного места нужно для обновления: сам APK + столько же на распаковку при установке + 50 МБ запаса.
    /// Размер неизвестен — берём 300 МБ (полный AOT, одна архитектура ≈ 160–200 МБ).</summary>
    public static long RequiredFreeBytes(long apkSize)
    {
        const long mb = 1024L * 1024;
        var size = apkSize > 0 ? apkSize : 300 * mb;
        return size * 2 + 50 * mb;
    }

    /// <summary>Места хватает (свободно неизвестно — не мешаем загрузке).</summary>
    public static bool HasRoom(long freeBytes, long apkSize) => freeBytes < 0 || freeBytes >= RequiredFreeBytes(apkSize);
}
