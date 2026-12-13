using Android.Content;
using Android.OS;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-11 (аудит Android 11.12, п. 3.1 и топ-3): запасная печать встроенным принтером Sunmi БЕЗ Bluetooth —
/// через службу принтера woyou.aidlservice.jiuiv5 (IWoyouService.sendRAWData(byte[], ICallback)): те же байты ESC/POS, что ушли бы
/// в виртуальный Bluetooth «InnerPrinter». Привязка к службе — общая с LCD покупателя (<see cref="AndroidSunmiLcd.AcquireBinder"/>).
///
/// Код вызова sendRAWData — 11 (FIRST_CALL_TRANSACTION + 10 по официальному IWoyouService.aidl Sunmi: updateFirmware, getFirmwareStatus,
/// getServiceVersion, printerInit, printerSelfChecking, getPrinterSerialNo, getPrinterVersion, getPrinterModal, getPrintedLength, lineWrap,
/// sendRAWData), при первой печати сверяется с самой службой (поле TRANSACTION_sendRAWData класса IWoyouService$Stub), как у LCD.
///
/// Длинный чек (150 позиций ≈ 15 КБ и метр ленты): шлём кусками по 4 КБ и ждём ответа службы (ICallback.onRunResult) на каждый кусок,
/// прежде чем слать следующий, — очередь службы не переполняется, а последний ответ означает, что принтер забрал весь чек. Старая служба,
/// которая не отвечает на ICallback, — дальше без ожидания ответа, но с паузой по скорости печати (≈ 1 мс на байт).
/// Ошибка ПОСЛЕ начала отправки — PrinterStalledException (SendRawBytes не повторяет — иначе дубль половины чека).
/// НЕ ПРОВЕРЕНО на настоящем T2 mini.</summary>
internal static class AndroidSunmiPrinterService
{
    private const string Descriptor = "woyou.aidlservice.jiuiv5.IWoyouService";
    private const string CallbackDescriptor = "woyou.aidlservice.jiuiv5.ICallback";
    private const int DefaultSendRawCode = 11;
    internal const int ChunkBytes = 4 * 1024;

    private static int _sendRawCode = DefaultSendRawCode;
    private static bool _codeResolved;
    private static bool _callbacksSilent; // служба ни разу не ответила на ICallback — дальше по паузам
    private static readonly object Gate = new();

    /// <summary>Аппарат Sunmi с портом LCD (значит, служба принтера Sunmi ожидается).</summary>
    public static bool IsCandidate => AndroidSunmiLcd.Current is not null;

    /// <summary>Служба принтера Sunmi отвечает (для проверки порта в настройках).</summary>
    public static bool IsAvailable()
    {
        try { return AndroidSunmiLcd.Current?.AcquireBinder() is { IsBinderAlive: true }; }
        catch { return false; }
    }

    /// <summary>Печать через службу Sunmi. false — службы нет (ничего не отправлено, можно сообщить прежнюю ошибку Bluetooth);
    /// исключение — отправка началась и оборвалась.</summary>
    public static bool TryWrite(byte[] payload, TimeSpan timeout)
    {
        var lcd = AndroidSunmiLcd.Current;
        var binder = lcd?.AcquireBinder();
        if (lcd is null || binder is not { IsBinderAlive: true })
            return false;

        lock (Gate)
        {
            if (!_codeResolved)
            {
                _sendRawCode = ResolveCode(lcd.Context, "sendRAWData", DefaultSendRawCode);
                _codeResolved = true;
            }

            var limit = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(30);
            var deadline = DateTime.UtcNow + limit;
            var offset = 0;
            var started = System.Diagnostics.Stopwatch.StartNew();
            PosLogger.Log($"Принтер Sunmi: печать через службу принтера (без Bluetooth), {payload.Length} байт.", "PRINTER");
            while (offset < payload.Length)
            {
                var length = Math.Min(ChunkBytes, payload.Length - offset);
                var chunk = new byte[length];
                Buffer.BlockCopy(payload, offset, chunk, 0, length);
                // не Dispose: поздний ответ службы пришёл бы в освобождённый объект (сборщик мусора уберёт сам)
                var callback = new Callback();
                try
                {
                    Transact(binder, _sendRawCode, d =>
                    {
                        d.WriteByteArray(chunk);
                        d.WriteStrongBinder(callback);
                    });
                }
                catch (Exception ex) when (offset == 0)
                {
                    // первый кусок не принят службой — ничего не напечатано: вызывающий сообщит прежнюю ошибку
                    PosLogger.Log($"Принтер Sunmi: служба не приняла печать — {ex.Message}", "PRINTER");
                    return false;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Принтер Sunmi: отправка оборвалась на {offset} из {payload.Length} байт — {ex.Message}; повтор не делаю.", "PRINTER");
                    throw new PrinterPortService.PrinterStalledException(InterruptedText(), ex);
                }
                offset += length;

                // ждём, пока служба заберёт кусок: по скорости печати (1 мс/байт) с запасом, но не дальше общего срока
                var left = deadline - DateTime.UtcNow;
                var perChunk = TimeSpan.FromMilliseconds(Math.Clamp(length * 3L, 3_000, 20_000));
                if (left < perChunk)
                    perChunk = left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(500);
                if (!_callbacksSilent)
                {
                    var answered = callback.Done.Wait(perChunk);
                    if (callback.Error is { } error)
                    {
                        PosLogger.Log($"Принтер Sunmi: служба сообщила об ошибке ({error}) на {offset} из {payload.Length} байт; повтор не делаю.", "PRINTER");
                        throw new PrinterPortService.PrinterStalledException(ErrorText(error));
                    }
                    if (!answered)
                    {
                        if (offset == length)
                        {
                            // служба не отвечает на ICallback вовсе (старая прошивка) — дальше паузами по скорости печати
                            _callbacksSilent = true;
                            PosLogger.Log("Принтер Sunmi: служба не отвечает на ICallback — печать с паузами по скорости принтера.", "PRINTER");
                        }
                        else
                        {
                            PosLogger.Log($"Принтер Sunmi: нет ответа службы за {perChunk.TotalSeconds:0} с на {offset} из {payload.Length} байт (нет бумаги или открыта крышка?).", "PRINTER");
                            throw new PrinterPortService.PrinterStalledException(InterruptedText());
                        }
                    }
                }
                else if (offset < payload.Length)
                {
                    Thread.Sleep((int)Math.Min(length, Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds)));
                }

                if (DateTime.UtcNow > deadline && offset < payload.Length)
                {
                    PosLogger.Log($"Принтер Sunmi: время печати истекло на {offset} из {payload.Length} байт.", "PRINTER");
                    throw new PrinterPortService.PrinterStalledException(InterruptedText());
                }
            }
            PosLogger.Log($"Принтер Sunmi: чек передан службе целиком за {started.Elapsed.TotalSeconds:0.0} с.", "PRINTER");
            return true;
        }
    }

    /// <summary>Сколько кусков уйдёт в службу (для тестов и журнала).</summary>
    internal static int ChunkCount(int payloadLength) => payloadLength <= 0 ? 0 : (payloadLength + ChunkBytes - 1) / ChunkBytes;

    private static int ResolveCode(Context context, string method, int fallback)
    {
        try
        {
            // 2026-12-13 (аудит 13.12, А-5): общий с LCD загрузчик классов службы — код службы больше не грузится второй раз
            var loader = AndroidSunmiLcd.Current?.ServiceClassLoader();
            if (loader is null)
            {
                using var pkg = context.CreatePackageContext("woyou.aidlservice.jiuiv5", PackageContextFlags.IncludeCode | PackageContextFlags.IgnoreSecurity);
                loader = pkg.ClassLoader;
            }
            var stub = Java.Lang.Class.ForName(Descriptor + "$Stub", true, loader);
            var field = stub.GetDeclaredField("TRANSACTION_" + method);
            field.Accessible = true;
            var code = field.GetInt(null);
            if (code != fallback)
                PosLogger.Log($"Принтер Sunmi: код {method} взят из службы — {code} (в архиве Sunmi {fallback}).", "PRINTER");
            return code;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Принтер Sunmi: код {method} из службы не прочитан ({ex.GetType().Name}) — берётся {fallback} из архива Sunmi.", "PRINTER");
            return fallback;
        }
    }

    private static void Transact(IBinder binder, int code, Action<Parcel> write)
    {
        var data = Parcel.Obtain();
        var reply = Parcel.Obtain();
        try
        {
            data!.WriteInterfaceToken(Descriptor);
            write(data);
            binder.Transact(code, data, reply, TransactionFlags.None);
            reply!.ReadException();
        }
        finally
        {
            data?.Recycle();
            reply?.Recycle();
        }
    }

    /// <summary>ICallback службы Sunmi (oneway): onRunResult(boolean)=1, onReturnString(String)=2, onRaiseException(int, String)=3,
    /// onPrintResult(int, String)=4.</summary>
    private sealed class Callback : Binder
    {
        public readonly ManualResetEventSlim Done = new(false);
        public string? Error;

        public Callback() => AttachInterface(null, CallbackDescriptor);

        protected override bool OnTransact(int code, Parcel data, Parcel? reply, int flags)
        {
            if (code is < 1 or > 4)
                return base.OnTransact(code, data, reply, flags);
            try
            {
                data.EnforceInterface(CallbackDescriptor);
                switch (code)
                {
                    case 1:
                        if (data.ReadInt() == 0)
                            Error = "onRunResult=false";
                        break;
                    case 3:
                        var raiseCode = data.ReadInt();
                        Error = $"{raiseCode}: {data.ReadString()}";
                        break;
                    case 4:
                        var printCode = data.ReadInt();
                        if (printCode != 0)
                            Error = $"{printCode}: {data.ReadString()}";
                        break;
                }
                reply?.WriteNoException();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Принтер Sunmi: ответ службы не разобран — {ex.Message}", "PRINTER");
            }
            finally
            {
                Done.Set();
            }
            return true;
        }
    }

    private static string InterruptedText() => Tr.T(
        "Встроенный принтер перестал принимать чек — проверьте бумагу и крышку. Посмотрите, что напечаталось, и только потом печатайте заново.",
        "Камтылган принтер чекти кабыл албай калды — кагазды жана капкакты текшериңиз. Эмне басылганын карап, андан кийин гана кайра басыңыз.",
        "The built-in printer stopped accepting the receipt — check the paper and the cover. See what was printed before printing again.",
        "Dahili yazıcı fişi almayı bıraktı — kağıdı ve kapağı kontrol edin. Ne basıldığına bakın, sonra yeniden yazdırın.",
        "Ichki printer chekni qabul qilishni to'xtatdi — qog'oz va qopqoqni tekshiring. Nima chop etilganini ko'ring, keyin qayta chop eting.");

    private static string ErrorText(string error) => Tr.T(
        $"Встроенный принтер сообщил об ошибке ({error}): нет бумаги, открыта крышка или перегрев. Посмотрите, что напечаталось, и только потом печатайте заново.",
        $"Камтылган принтер ката билдирди ({error}): кагаз жок, капкак ачык же ысып кетти. Эмне басылганын карап, андан кийин гана кайра басыңыз.",
        $"The built-in printer reported an error ({error}): out of paper, cover open or overheated. See what was printed before printing again.",
        $"Dahili yazıcı hata bildirdi ({error}): kağıt yok, kapak açık veya aşırı ısınma. Ne basıldığına bakın, sonra yeniden yazdırın.",
        $"Ichki printer xato haqida xabar berdi ({error}): qog'oz yo'q, qopqoq ochiq yoki qizib ketgan. Nima chop etilganini ko'ring, keyin qayta chop eting.");
}
