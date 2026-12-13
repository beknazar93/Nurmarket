using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Hardware.Display;
using Android.OS;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using Canvas = Android.Graphics.Canvas;

namespace NurMarketKassa.Droid;

/// <summary>2026-12-10, решение владельца: маленький экран покупателя Sunmi T2 mini — LED FSTN 128×40 (лист производителя L1323, Android 7.1 SUNMI OS).
/// Это НЕ Android-дисплей (не Presentation): им управляет служба принтера Sunmi через AIDL woyou.aidlservice.jiuiv5.IWoyouService.
/// Без NuGet и без AIDL-файла в проекте: bindService + Binder.Transact (Parcel по правилам AIDL).
///
/// Коды вызовов (transaction code = FIRST_CALL_TRANSACTION(1) + номер метода в IWoyouService.aidl). Источник — официальный архив Sunmi
/// «AIDL文件/aidl.zip», вариант «desktop+lcd (台式+客显)» (ссылка в README github.com/shangmisunmi/SunmiPrinterDemo): методы по порядку
/// getServiceVersion=3, getPrinterModal=8, sendLCDCommand=34, sendLCDString=35, sendLCDBitmap=36, sendLCDDoubleString=39.
/// Порядок у разных выпусков службы мог меняться, поэтому при подключении коды сверяются с самой службой: у класса
/// IWoyouService$Stub читаются поля TRANSACTION_* (reflection по пакету службы). Нашлись — берутся они (расхождение пишется в журнал);
/// поля sendLCD* нет вовсе — у этой службы экрана нет, команды на аппарат не шлются; класс не прочитался — остаются коды из архива.
///
/// Показ: рисуем Bitmap 128×40 (чёрный текст на белом, шрифт Android — кириллица, кыргызские/турецкие/узбекские буквы) и шлём sendLCDBitmap:
/// встроенный шрифт LCD-службы для кириллицы в документации не обещан. Запасной путь (картинка не ушла, текст чисто латинский) — sendLCDDoubleString.
/// НЕ ПРОВЕРЕНО на настоящем T2 mini.</summary>
internal sealed class AndroidSunmiLcd : ISunmiLcdPort
{
    private const string ServicePackage = "woyou.aidlservice.jiuiv5";
    private const string Descriptor = "woyou.aidlservice.jiuiv5.IWoyouService";
    private const int Width = 128;
    private const int Height = 40;

    // Коды из официального AIDL «desktop+lcd» (см. описание класса); сверяются со службой в ResolveCodes.
    private static readonly string[] MethodNames =
        { "getServiceVersion", "getPrinterModal", "sendLCDCommand", "sendLCDString", "sendLCDBitmap", "sendLCDDoubleString" };
    private readonly Dictionary<string, int> _codes = new()
    {
        ["getServiceVersion"] = 3,
        ["getPrinterModal"] = 8,
        ["sendLCDCommand"] = 34,
        ["sendLCDString"] = 35,
        ["sendLCDBitmap"] = 36,
        ["sendLCDDoubleString"] = 39,
    };

    private readonly Context _context;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _connected = new(false);
    private IBinder? _binder;
    private Connection? _connection;
    private bool _binding;
    private bool _bound; // bindService уже сделан: Android сам вернёт службу после обрыва, второй раз не привязываем
    private long _retryAfterTicks;
    private bool _probed;
    private bool _lcdKnown; // true — в службе есть методы sendLCD*, false — нет (экрана нет)
    private bool _hasBitmapMethod = true;
    private bool _invert;

    public AndroidSunmiLcd(Context context) => _context = context;

    /// <summary>2026-12-11 (аудит Android, п. 3.1): та же служба Sunmi нужна запасной печати встроенным принтером (sendRAWData) —
    /// привязку не дублируем, берём у порта LCD (он ставится только на аппарате Sunmi).</summary>
    internal static AndroidSunmiLcd? Current { get; private set; }

    /// <summary>2026-12-11: Binder службы woyou.aidlservice.jiuiv5 (привязка — до 3 с); null — службы нет или она не ответила.</summary>
    internal IBinder? AcquireBinder() => EnsureBinder();

    internal Context Context => _context;

    /// <summary>Подключает порт к кассе (вызывается из AndroidBootstrap.InstallShell). Не Sunmi — порт не ставится вовсе.</summary>
    public static void Initialize(Context context)
    {
        try
        {
            if (!SunmiLcdPolicy.IsSunmi(Build.Manufacturer))
                return;
            var port = new AndroidSunmiLcd(context.ApplicationContext ?? context);
            Current = port; // 2026-12-11: для запасной печати через службу Sunmi
            SunmiLcdService.Port = port;
            PosLogger.Log($"Android: Sunmi {Build.Model} — маленький экран покупателя (LCD 128×40) через службу принтера.", "CUSTOMER_DISPLAY");
            port.WarmUpInBackground();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: Sunmi LCD не подключён — {ex.Message}", "CUSTOMER_DISPLAY");
        }
    }

    public bool IsSunmiDevice => SunmiLcdPolicy.IsSunmi(Build.Manufacturer);

    // 2026-12-13 (аудит 13.12, А-2): DefaultEnabled зовут на каждое изменение чека с UI-потока, а GetDisplays — системный вызов.
    // Считаем один раз и запоминаем (второй экран за время работы кассы не появляется; гонка безвредна — значение одно и то же).
    private bool? _defaultEnabled;

    public bool DefaultEnabled => _defaultEnabled ??= ComputeDefaultEnabled();

    private bool ComputeDefaultEnabled()
    {
        var secondary = false;
        try
        {
            var displays = _context.GetSystemService(Context.DisplayService) as DisplayManager;
            secondary = (displays?.GetDisplays(DisplayManager.DisplayCategoryPresentation)?.Length ?? 0) > 0;
        }
        catch { /* не удалось спросить дисплеи — считаем, что второго нет */ }
        return SunmiLcdPolicy.DefaultEnabled(Build.Manufacturer, Build.Model, DeviceForm.IsHandheld, secondary);
    }

    /// <summary>2026-12-13 (аудит 13.12, А-4): подключаемся к службе Sunmi сразу при запуске и в фоне. Раньше первое обращение шло с UI-потока
    /// и всегда возвращало «нет» (ждать на главном потоке нельзя), из-за чего печать могла показать «не сопряжён».
    /// Заодно заранее открываем код службы (общий загрузчик классов) — не на первом показе.</summary>
    private void WarmUpInBackground()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (EnsureBinder() is not null)
                    ServiceClassLoader();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Sunmi LCD: предварительное подключение не удалось — {ex.Message}", "CUSTOMER_DISPLAY");
            }
        });
    }

    private readonly object _loaderGate = new();
    private Java.Lang.ClassLoader? _serviceLoader;

    /// <summary>2026-12-13 (аудит 13.12, А-5): загрузчик классов службы Sunmi — один на LCD и на печать (раньше каждый делал свой
    /// CreatePackageContext(IncludeCode) и грузил код службы дважды). Бросает исключение, если пакет службы не открылся.</summary>
    internal Java.Lang.ClassLoader ServiceClassLoader()
    {
        lock (_loaderGate)
        {
            if (_serviceLoader is not null)
                return _serviceLoader;
            using var pkg = _context.CreatePackageContext(ServicePackage, PackageContextFlags.IncludeCode | PackageContextFlags.IgnoreSecurity);
            _serviceLoader = pkg.ClassLoader ?? throw new InvalidOperationException("ClassLoader службы Sunmi недоступен");
            return _serviceLoader;
        }
    }

    // ------------------------------------------------------------------ подключение

    private sealed class Connection : Java.Lang.Object, IServiceConnection
    {
        private readonly AndroidSunmiLcd _owner;
        public Connection(AndroidSunmiLcd owner) => _owner = owner;

        public void OnServiceConnected(ComponentName? name, IBinder? service)
        {
            lock (_owner._gate)
            {
                _owner._binder = service;
                _owner._binding = false;
                _owner._probed = false; // служба могла обновиться — коды сверяем заново
            }
            _owner._connected.Set();
        }

        public void OnServiceDisconnected(ComponentName? name)
        {
            lock (_owner._gate)
            {
                _owner._binder = null;
                _owner._binding = false;
                _owner._connected.Reset();
            }
        }
    }

    private IBinder? EnsureBinder()
    {
        lock (_gate)
        {
            if (_binder is { IsBinderAlive: true } alive)
                return alive;
            _binder = null;
            _connected.Reset();
            if (System.Environment.TickCount64 < _retryAfterTicks)
                return null;
            if (!_binding && !_bound)
            {
                _binding = true;
                var intent = new Intent();
                intent.SetPackage(ServicePackage);
                intent.SetAction(Descriptor);
                _connection ??= new Connection(this);
                bool ok;
                try { ok = _context.BindService(intent, _connection, Bind.AutoCreate); }
                catch (Exception ex)
                {
                    ok = false;
                    PosLogger.Log($"Sunmi LCD: bindService — {ex.Message}", "CUSTOMER_DISPLAY");
                }
                _bound = ok;
                if (!ok)
                {
                    _binding = false;
                    _retryAfterTicks = System.Environment.TickCount64 + 60_000;
                    PosLogger.Log("Sunmi LCD: служба принтера Sunmi (woyou.aidlservice.jiuiv5) не найдена.", "CUSTOMER_DISPLAY");
                    return null;
                }
            }
        }
        // 2026-12-12 (жалоба «Sunmi очень тормозит»): OnServiceConnected приходит в ГЛАВНЫЙ поток. Если нас позвали из него (настройки, проверка порта принтера),
        // ждать нельзя — главный поток заблокирован ожиданием и ответ службы не может прийти: ровно 3 с зависания на каждый вызов. Привязка уже начата — вернёмся без ожидания.
        if (Looper.MyLooper() == Looper.MainLooper)
            return null;
        if (!_connected.Wait(3000))
        {
            lock (_gate)
                _retryAfterTicks = System.Environment.TickCount64 + 15_000;
            PosLogger.Log("Sunmi LCD: служба принтера не ответила за 3 с.", "CUSTOMER_DISPLAY");
            return null;
        }
        lock (_gate)
            return _binder;
    }

    // ------------------------------------------------------------------ сверка кодов и проверка экрана

    private void Probe(IBinder binder)
    {
        _lcdKnown = true;
        _hasBitmapMethod = true;
        var missing = new List<string>();
        try
        {
            var stub = Java.Lang.Class.ForName(Descriptor + "$Stub", true, ServiceClassLoader());
            var changed = new List<string>();
            foreach (var name in MethodNames)
            {
                try
                {
                    var field = stub.GetDeclaredField("TRANSACTION_" + name);
                    field.Accessible = true;
                    var code = field.GetInt(null);
                    if (code != _codes[name])
                    {
                        changed.Add($"{name}: {_codes[name]}→{code}");
                        _codes[name] = code;
                    }
                }
                catch (Java.Lang.NoSuchFieldException)
                {
                    missing.Add(name);
                }
            }
            if (changed.Count > 0)
                PosLogger.Log("Sunmi LCD: коды вызовов взяты из службы (расходятся с архивом Sunmi) — " + string.Join(", ", changed), "CUSTOMER_DISPLAY");
            if (missing.Contains("sendLCDString") && missing.Contains("sendLCDBitmap") && missing.Contains("sendLCDDoubleString"))
            {
                _lcdKnown = false; // служба без методов LCD (ручной аппарат): ничего не шлём
                PosLogger.Log("Sunmi LCD: в службе принтера нет методов sendLCD* — у этого аппарата маленького экрана нет.", "CUSTOMER_DISPLAY");
            }
            _hasBitmapMethod = !missing.Contains("sendLCDBitmap");
        }
        catch (Exception ex)
        {
            // Класс службы не открылся (другая сборка/защита) — работаем по кодам из архива Sunmi, экран определяет настройка.
            PosLogger.Log($"Sunmi LCD: коды из службы не прочитаны ({ex.GetType().Name}: {ex.Message}) — берутся из архива Sunmi.", "CUSTOMER_DISPLAY");
        }

        try
        {
            _invert = File.Exists(System.IO.Path.Combine(AppPaths.KassaRoaming, "sunmi-lcd-invert"));
        }
        catch { _invert = false; }

        if (!_lcdKnown)
            return;
        try
        {
            var version = Transact(binder, _codes["getServiceVersion"], _ => { }, r => r.ReadString());
            var model = Transact(binder, _codes["getPrinterModal"], _ => { }, r => r.ReadString());
            PosLogger.Log($"Sunmi LCD: служба {version}, модель {model}, картинка 128×40: {(_hasBitmapMethod ? "да" : "нет")}{(_invert ? ", инверсия" : "")}.", "CUSTOMER_DISPLAY");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Sunmi LCD: версия службы не прочитана — {ex.Message}", "CUSTOMER_DISPLAY");
        }
        // 1 — инициализация, 2 — разбудить (документация Sunmi, sendLCDCommand)
        Transact<object?>(binder, _codes["sendLCDCommand"], d => d.WriteInt(1), null);
        Transact<object?>(binder, _codes["sendLCDCommand"], d => d.WriteInt(2), null);
    }

    // ------------------------------------------------------------------ показ

    public bool Show(SunmiLcdFrame frame)
    {
        var binder = EnsureBinder();
        if (binder is null)
            return false;
        try
        {
            if (!_probed)
            {
                Probe(binder);
                _probed = true;
            }
            if (!_lcdKnown)
                return false;

            if (_hasBitmapMethod)
            {
                // 2026-12-13 (аудит 13.12, А-6): Bitmap, холст, кисть и буфер точек общие на все кадры — под замком, пока картинка уходит службе
                lock (_renderGate)
                {
                    try
                    {
                        var bitmap = Render(frame);
                        Transact<object?>(binder, _codes["sendLCDBitmap"], d =>
                        {
                            d.WriteInt(1); // Bitmap не null
                            bitmap.WriteToParcel(d, ParcelableWriteFlags.None);
                            d.WriteStrongBinder(null); // ILcdCallback = null
                        }, null);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Sunmi LCD: sendLCDBitmap не прошёл — {ex.Message}", "CUSTOMER_DISPLAY");
                    }
                }
            }

            // запасной путь: две строки текстом — только латиница/цифры, иначе в встроенном шрифте LCD могут быть «квадратики»
            var top = SunmiLcdContent.Fit(frame.Top.ToPlain(SunmiLcdContent.MaxChars));
            var bottom = SunmiLcdContent.Fit(frame.Bottom.ToPlain(SunmiLcdContent.MaxChars));
            if (!IsAscii(top) || !IsAscii(bottom))
                return false;
            Transact<object?>(binder, _codes["sendLCDDoubleString"], d =>
            {
                d.WriteString(top);
                d.WriteString(bottom);
                d.WriteStrongBinder(null);
            }, null);
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Sunmi LCD: показ не удался — {ex.Message}", "CUSTOMER_DISPLAY");
            lock (_gate)
            {
                if (_binder is { IsBinderAlive: false })
                    _binder = null; // служба упала — следующий показ подключится заново
            }
            return false;
        }
    }

    private static bool IsAscii(string text)
    {
        foreach (var ch in text)
            if (ch > 126)
                return false;
        return true;
    }

    private static T? Transact<T>(IBinder binder, int code, Action<Parcel> write, Func<Parcel, T>? read)
    {
        var data = Parcel.Obtain();
        var reply = Parcel.Obtain();
        try
        {
            data!.WriteInterfaceToken(Descriptor);
            write(data);
            binder.Transact(code, data, reply, TransactionFlags.None);
            reply!.ReadException(); // служба вернула исключение — оно будет брошено здесь
            return read is null ? default : read(reply);
        }
        finally
        {
            data?.Recycle();
            reply?.Recycle();
        }
    }

    // ------------------------------------------------------------------ картинка 128×40

    /// <summary>Безопасные поля слева и справа, точек: край стекла LED FSTN и сама служба Sunmi могут срезать крайние столбцы
    /// (2026-12-12, снимок владельца: «Добро пожаловат»). При касании края текст перерисовывается с большим полем (до трёх раз).</summary>
    private const float BaseMargin = 3f;
    private const float MarginStep = 3f;

    // 2026-12-13 (аудит 13.12, А-6): общие на все кадры (раньше каждый кадр создавал Bitmap, Canvas, Paint, два массива int[5120] и массив столбцов).
    private readonly object _renderGate = new();
    private readonly int[] _pixels = new int[Width * Height];
    private static readonly int[] EdgeColumns = { 0, 1, Width - 2, Width - 1 };
    private Bitmap? _bitmap;
    private Canvas? _canvas;
    private Paint? _paint;

    /// <summary>Вызывать под <see cref="_renderGate"/>. Возвращает общий Bitmap — не освобождать.</summary>
    private Bitmap Render(SunmiLcdFrame frame)
    {
        var margin = BaseMargin;
        for (var attempt = 0; ; attempt++)
        {
            var bitmap = Draw(frame, margin);
            if (attempt >= 3 || !TouchesEdge(bitmap))
                return Finish(bitmap);
            margin += MarginStep;
        }
    }

    private Bitmap Draw(SunmiLcdFrame frame, float margin)
    {
        if (_bitmap is null || _canvas is null || _paint is null)
        {
            _bitmap = Bitmap.CreateBitmap(Width, Height, Bitmap.Config.Argb8888!)!;
            _canvas = new Canvas(_bitmap);
            _paint = new Paint(PaintFlags.AntiAlias);
            _paint.Color = Color.Black;
            _paint.SetTypeface(Typeface.Create("sans-serif-condensed", TypefaceStyle.Bold) ?? Typeface.DefaultBold);
        }
        _canvas.DrawColor(Color.White);
        DrawRow(_canvas, _paint, frame.Top, 0, margin);
        DrawRow(_canvas, _paint, frame.Bottom, Height / 2, margin);
        return _bitmap;
    }

    /// <summary>Есть ли тёмные точки в двух крайних столбцах с каждой стороны: значит, текст упёрся в край (мера ширины ошиблась) — надо сузить.</summary>
    private bool TouchesEdge(Bitmap bitmap)
    {
        var pixels = _pixels;
        bitmap.GetPixels(pixels, 0, Width, 0, 0, Width, Height);
        for (var y = 0; y < Height; y++)
            foreach (var x in EdgeColumns)
            {
                var p = pixels[y * Width + x];
                if ((((p >> 16) & 0xFF) + ((p >> 8) & 0xFF) + (p & 0xFF)) / 3 < 150)
                    return true;
            }
        return false;
    }

    private Bitmap Finish(Bitmap bitmap)
    {
        // чистое чёрно-белое: у LED FSTN нет полутонов
        var pixels = _pixels;
        bitmap.GetPixels(pixels, 0, Width, 0, 0, Width, Height);
        var black = _invert ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF000000);
        var white = _invert ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var luma = (((p >> 16) & 0xFF) + ((p >> 8) & 0xFF) + (p & 0xFF)) / 3;
            pixels[i] = luma < 150 ? black : white;
        }
        bitmap.SetPixels(pixels, 0, Width, 0, 0, Width, Height);
        return bitmap;
    }

    private static void DrawRow(Canvas canvas, Paint paint, SunmiLcdRow row, int top, float margin)
    {
        var usable = Width - 2 * margin;
        var rowHeight = Height / 2f;

        // 2026-12-12: размер шрифта подбирается по ширине (16 → 10 точек, SunmiLcdLayout), а не сжатием букв с обрезкой; режем с «…» только в крайнем случае
        paint.TextScaleX = 1f;
        var layout = SunmiLcdLayout.Fit(row, usable, (text, size) =>
        {
            paint.TextSize = size;
            return paint.MeasureText(text);
        });
        paint.TextSize = layout.TextSize;
        var left = layout.Left;
        var right = layout.Right;
        var leftWidth = left.Length == 0 ? 0f : paint.MeasureText(left);
        var rightWidth = right.Length == 0 ? 0f : paint.MeasureText(right);
        var metrics = paint.GetFontMetrics()!;
        var baseline = top + (rowHeight - (metrics.Descent - metrics.Ascent)) / 2f - metrics.Ascent;

        if (right.Length == 0 && row.Center)
            canvas.DrawText(left, margin + Math.Max(0f, (usable - leftWidth) / 2f), baseline, paint);
        else
        {
            if (left.Length > 0)
                canvas.DrawText(left, margin, baseline, paint);
            if (right.Length > 0)
                canvas.DrawText(right, Width - margin - rightWidth, baseline, paint);
        }
    }
}
