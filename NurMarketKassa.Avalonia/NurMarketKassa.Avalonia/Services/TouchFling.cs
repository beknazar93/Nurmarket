namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-10 (Android, Sunmi T2 Mini «без тормозов», замеры скорости): прокрутка пальцем, начатая на кнопке-плитке (каталог, строки чека), идёт через
/// TouchGuard.DragMove и забирает движение у жеста Avalonia — а с ним и инерцию: «тяжёлая» прокрутка, 3–4 кадра на взмах. Здесь — чистая математика инерции
/// (без Avalonia, проверяется тестами): замеры скорости пальца по последним движениям и затухание скорости по экспоненте, как у плавной прокрутки Android.</summary>
internal static class TouchFling
{
    /// <summary>Скорость пальца в момент отпускания, не меньше которой начинается инерция, точек (dp) в секунду. Медленный «доводящий» сдвиг инерции не даёт.</summary>
    public const double StartVelocity = 150;

    /// <summary>Скорость, ниже которой инерция заканчивается, точек в секунду.</summary>
    public const double StopVelocity = 25;

    /// <summary>2026-12-10 (аудит Android, п. 1.1): скорость выбега, ниже которой касание — уже нажатие, а не «остановка списка», точек в секунду.
    /// Выше — список заметно едет, касание его останавливает и не нажимает (защита от ложных нажатий). 100 точек/с при постоянной времени 0,35 с — последние ≈ 0,5 с выбега
    /// (раньше глотались все ≈ 1,9 с).
    /// 2026-12-11 (аудит Android 11.12, п. 1.1): 100 → 300 точек/с — кассир видит товар уже на 150–300 точек/с («список почти стоит») и жмёт; при 100 касание
    /// только останавливало список ещё ≈ 0,4 с. Теперь глотается ≈ 1,0 с выбега от взмаха 6000 (последние ≈ 0,9 с — уже нажатие).</summary>
    public const double TapThroughVelocity = 300;

    /// <summary>Глотать ли касание, остановившее выбег со скоростью <paramref name="velocity"/> (точек/с, любой знак).</summary>
    public static bool StopsTouch(double velocity) => Math.Abs(velocity) >= TapThroughVelocity;

    /// <summary>Потолок начальной скорости (быстрый взмах не должен унести список на десятки экранов).</summary>
    public const double MaxVelocity = 6000;

    /// <summary>Постоянная времени затухания, секунд: пройденный путь ≈ скорость × это число (взмах 2000 точек/с — около 700 точек).</summary>
    public const double TimeConstant = 0.35;

    /// <summary>Палец стоял дольше этого перед отпусканием — взмаха не было (сдвиг закончился, палец «довёл» список и держал).</summary>
    public const double StaleSeconds = 0.08;

    /// <summary>Окно замера скорости: берутся движения последних 100 мс.</summary>
    public const double WindowSeconds = 0.1;

    /// <summary>Один кадр инерции: возвращает сдвиг за dt секунд и скорость после него (точное решение v' = -v/τ, не зависит от частоты кадров).</summary>
    public static (double Delta, double Velocity) Step(double velocity, double dt)
    {
        if (dt <= 0)
            return (0, velocity);
        var k = Math.Exp(-dt / TimeConstant);
        return (velocity * TimeConstant * (1 - k), velocity * k);
    }

    /// <summary>Запоминает последние положения прокручиваемой области (смещение вдоль оси) во время движения пальца.</summary>
    public sealed class Tracker
    {
        private readonly List<(double T, double Value)> _samples = new(8);

        public void Reset() => _samples.Clear();

        /// <param name="seconds">Любые монотонные часы, секунды.</param>
        public void Add(double seconds, double value)
        {
            _samples.Add((seconds, value));
            while (_samples.Count > 1 && seconds - _samples[0].T > WindowSeconds)
                _samples.RemoveAt(0);
        }

        /// <summary>Скорость смещения (точек в секунду, со знаком) на момент отпускания <paramref name="nowSeconds"/>; null — взмаха не было (палец стоял, мало движений, слишком медленно).</summary>
        public double? ReleaseVelocity(double nowSeconds)
        {
            if (_samples.Count < 2)
                return null;
            var last = _samples[^1];
            if (nowSeconds - last.T > StaleSeconds)
                return null;
            var first = _samples[0];
            var span = last.T - first.T;
            if (span < 0.01)
                return null;
            var v = (last.Value - first.Value) / span;
            if (Math.Abs(v) < StartVelocity)
                return null;
            return Math.Clamp(v, -MaxVelocity, MaxVelocity);
        }
    }
}
