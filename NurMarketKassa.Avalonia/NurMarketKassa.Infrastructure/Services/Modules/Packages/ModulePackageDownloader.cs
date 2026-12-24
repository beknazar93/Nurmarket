using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace NurMarketKassa.Services.Packages;

public enum ModuleDownloadStatus { Ok, NoConnection, NotSignedIn, NoRight, NotFound, TooLarge, SizeMismatch, HashMismatch, Failed, Cancelled }

public sealed record ModuleDownloadResult(ModuleDownloadStatus Status, string? Path = null);

/// <summary>Отправка запроса пакета: возвращает ответ с непрочитанным телом (null — нет входа/адрес не разрешён).</summary>
public delegate Task<HttpResponseMessage?> ModulePackageSender(HttpRequestMessage request, CancellationToken ct);

/// <summary>2026-12-23 (ТЗ «Докачка модулей», раздел 4.3): фоновое скачивание пакета с низким приоритетом.
/// Докачка: HTTP Range во временный файл <c>*.part</c> (сервер отдал 200 вместо 206 — пишем с начала); до 3 повторов с паузой; пока открыто окно оплаты
/// (<see cref="PauseProbe"/>) — ждём, ничего не читаем. В конце — размер и sha256 из каталога; подпись проверяет установщик (ModuleStore).</summary>
public sealed class ModulePackageDownloader
{
    private readonly ModulePackageSender _send;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public ModulePackageDownloader(ModulePackageSender send, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _send = send;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
    }

    /// <summary>true — сейчас качать нельзя (открыто окно оплаты). Вызывается из фонового потока.</summary>
    public Func<bool>? PauseProbe { get; set; }

    public static readonly TimeSpan[] RetryPauses = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60)];

    /// <param name="progress">Скачано байт (из size).</param>
    public async Task<ModuleDownloadResult> DownloadAsync(ModuleCatalogEntry entry, Uri uri, string downloadsDir, IProgress<long>? progress, CancellationToken ct)
    {
        if (entry.Size <= 0 || entry.Size > ModulePackageFormat.MaxPackageBytes)
            return new(ModuleDownloadStatus.TooLarge);
        Directory.CreateDirectory(downloadsDir);
        var part = Path.Combine(downloadsDir, $"{entry.PackageId}-{entry.Version}-{entry.Sha256[..12]}.part");
        var last = ModuleDownloadStatus.Failed;
        for (var attempt = 0; attempt <= RetryPauses.Length; attempt++)
        {
            if (attempt > 0)
                await _delay(RetryPauses[attempt - 1], ct).ConfigureAwait(false);
            last = await OneAttemptAsync(entry, uri, part, progress, ct).ConfigureAwait(false);
            if (last == ModuleDownloadStatus.Ok)
                break;
            if (last is ModuleDownloadStatus.NotSignedIn or ModuleDownloadStatus.NoRight or ModuleDownloadStatus.NotFound or ModuleDownloadStatus.TooLarge or ModuleDownloadStatus.Cancelled)
                return new(last); // повтор не поможет
        }
        if (last != ModuleDownloadStatus.Ok)
            return new(last);

        // Целиком: размер и sha256 из каталога.
        var fi = new FileInfo(part);
        if (fi.Length != entry.Size)
        {
            TryDelete(part);
            return new(ModuleDownloadStatus.SizeMismatch);
        }
        string hash;
        await using (var fs = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
        if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(part);
            PosLogger.Log($"Модули: sha256 пакета «{entry.PackageId}» {entry.Version} не совпал с каталогом — удалён.", "WARNING");
            return new(ModuleDownloadStatus.HashMismatch);
        }
        var zip = Path.ChangeExtension(part, ".zip");
        File.Move(part, zip, overwrite: true);
        return new(ModuleDownloadStatus.Ok, zip);
    }

    private async Task<ModuleDownloadStatus> OneAttemptAsync(ModuleCatalogEntry entry, Uri uri, string part, IProgress<long>? progress, CancellationToken ct)
    {
        try
        {
            await WaitWhilePausedAsync(ct).ConfigureAwait(false);
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > entry.Size)
            {
                TryDelete(part);
                have = 0;
            }
            if (have == entry.Size)
                return ModuleDownloadStatus.Ok;

            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (have > 0)
                req.Headers.Range = new RangeHeaderValue(have, null);
            using var resp = await _send(req, ct).ConfigureAwait(false);
            if (resp is null)
                return ModuleDownloadStatus.NotSignedIn;
            switch (resp.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    return ModuleDownloadStatus.NotSignedIn;
                case HttpStatusCode.PaymentRequired:
                case HttpStatusCode.Forbidden:
                    return ModuleDownloadStatus.NoRight;
                case HttpStatusCode.NotFound:
                case HttpStatusCode.Gone:
                    return ModuleDownloadStatus.NotFound;
                case HttpStatusCode.RequestedRangeNotSatisfiable:
                    TryDelete(part); // кусок не от этого файла — следующая попытка с нуля
                    return ModuleDownloadStatus.Failed;
            }
            if (!resp.IsSuccessStatusCode)
                return ModuleDownloadStatus.Failed;

            var append = resp.StatusCode == HttpStatusCode.PartialContent && have > 0 && resp.Content.Headers.ContentRange?.From == have;
            if (!append)
                have = 0;
            if (resp.Content.Headers.ContentLength is { } len && have + len > entry.Size)
                return ModuleDownloadStatus.TooLarge;

            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
            var buffer = new byte[64 * 1024];
            var total = have;
            progress?.Report(total);
            int n;
            while ((n = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += n;
                if (total > entry.Size)
                    return ModuleDownloadStatus.TooLarge;
                await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                progress?.Report(total);
                if (PauseProbe?.Invoke() == true)
                {
                    await file.FlushAsync(ct).ConfigureAwait(false);
                    await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                }
            }
            return total == entry.Size ? ModuleDownloadStatus.Ok : ModuleDownloadStatus.NoConnection;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ModuleDownloadStatus.Cancelled;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            // Обрыв связи: что успели скачать — остаётся в *.part для докачки.
            return ModuleDownloadStatus.NoConnection;
        }
    }

    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        // Окно оплаты открыто — ждём (не дольше 30 минут подряд, потом продолжаем потихоньку).
        for (var i = 0; i < 1800 && PauseProbe?.Invoke() == true; i++)
            await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
