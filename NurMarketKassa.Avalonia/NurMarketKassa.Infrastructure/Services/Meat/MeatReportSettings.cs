namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4): что окну «Мясной отдел» нужно от настроек модуля — «мясные» категории и кнопки суммы/веса. Само хранилище (<c>MeatCounterSettings</c>, файл на компанию) ведёт кассовая часть модуля;
/// окно владельца работает через этот узкий интерфейс, чтобы не зависеть от формата файла и чтобы проверять окно на подставных настройках.</summary>
public interface IMeatSettingsStore
{
    /// <summary>Категории, отмеченные владельцем как «мясные». Пусто — владелец ещё не выбирал (по категориям мы молча не гадаем).</summary>
    IReadOnlyList<string> MeatCategories { get; }

    /// <summary>Кнопки суммы (сом) окна взвешивания в режиме «По сумме».</summary>
    IReadOnlyList<decimal> SumPresets { get; }

    /// <summary>Кнопки веса (кг) окна взвешивания в режиме «По весу».</summary>
    IReadOnlyList<decimal> WeightPresets { get; }

    /// <summary>Записать выбор. Ошибка записи — исключение: окно покажет «не сохранилось» и оставит введённое.</summary>
    void Save(IReadOnlyList<string> meatCategories, IReadOnlyList<decimal> sumPresets, IReadOnlyList<decimal> weightPresets);

    /// <summary>2026-12-20: полоса «Окупаемость» в кассе скрыта владельцем (<c>MeatCounterSettings.PaybackHidden</c>).</summary>
    bool PaybackHidden { get; }

    /// <summary>2026-12-20: спрятать/показать полосу «Окупаемость». Ошибка записи — исключение, как у <see cref="Save"/>.</summary>
    void SetPaybackHidden(bool hidden);
}

/// <summary>Настройки в памяти — для проверок окна (в программе используются настоящие, из файла компании).</summary>
public sealed class MemoryMeatSettings : IMeatSettingsStore
{
    public IReadOnlyList<string> MeatCategories { get; private set; } = [];

    public IReadOnlyList<decimal> SumPresets { get; private set; } = MeatPresetsText.DefaultSums;

    public IReadOnlyList<decimal> WeightPresets { get; private set; } = MeatPresetsText.DefaultWeights;

    public int Saves { get; private set; }

    public bool PaybackHidden { get; private set; }

    public void SetPaybackHidden(bool hidden) => PaybackHidden = hidden;

    public void Save(IReadOnlyList<string> meatCategories, IReadOnlyList<decimal> sumPresets, IReadOnlyList<decimal> weightPresets)
    {
        MeatCategories = meatCategories.ToList();
        SumPresets = sumPresets.ToList();
        WeightPresets = weightPresets.ToList();
        Saves++;
    }
}
