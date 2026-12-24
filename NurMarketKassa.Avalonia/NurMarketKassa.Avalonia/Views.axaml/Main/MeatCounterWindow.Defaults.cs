using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Настоящие зависимости окна «Мясной отдел» в программе: настройки модуля (<see cref="MeatCounterSettings"/>), право видеть закупку, загрузка отчёта, окно наборов кассовой части (<see cref="MeatSetsEditorDialog"/>).</summary>
public sealed partial class MeatCounterWindow
{
    /// <summary>2026-12-20: настройки модуля из файла компании — тонкая обёртка над <see cref="MeatCounterSettings"/>; ошибка записи — исключение с текстом причины.</summary>
    private sealed class FileSettings : IMeatSettingsStore
    {
        public IReadOnlyList<string> MeatCategories => MeatCounterSettings.Current.MeatCategories;

        public IReadOnlyList<decimal> SumPresets => MeatCounterSettings.AmountPresets;

        public IReadOnlyList<decimal> WeightPresets => MeatCounterSettings.Current.WeightPresets;

        public bool PaybackHidden => MeatCounterSettings.PaybackHidden;

        // 2026-12-20: переключатель полосы «Окупаемость» в «Настройках» окна — пишет тот же признак, что и крестик на самой полосе в кассе.
        public void SetPaybackHidden(bool hidden)
        {
            var problem = MeatCounterSettings.SetPaybackHidden(hidden);
            if (problem is not null)
                throw new IOException(problem);
        }

        public void Save(IReadOnlyList<string> meatCategories, IReadOnlyList<decimal> sumPresets, IReadOnlyList<decimal> weightPresets)
        {
            var problem = MeatCounterSettings.Update(d =>
            {
                d.MeatCategories = meatCategories.ToList();
                d.AmountPresets = sumPresets.ToList();
                d.WeightPresets = weightPresets.ToList();
            });
            if (problem is not null)
                throw new IOException(problem);
        }
    }

    public static MeatCounterOptions DefaultOptions() => new(
        () => MeatCounterFeature.IsAvailable,
        () => WarehouseWindow.RevisionShowPurchase,
        new FileSettings(),
        MeatReportLoader.CatalogSnapshot,
        (r, ct) => MeatReportLoader.LoadAsync(r.Products, r.From, r.To, r.Categories, r.CanSeePurchase, AppMode.IsOwner, ct),
        () => DateTime.Today,
        // 2026-12-20: FireAndForget здесь по образцу кода и намеренно: OpenSets — Action<Window> (на нём построены проверки окон), а MeatSetsEditorDialog.OpenAsync сам ловит все исключения и пишет в журнал;
        // если задача всё же упадёт — FireAndForget запишет «Фоновая задача … упала» в журнал, ничего не теряется. Нажатие кнопки не ждёт закрытия редактора — окно «Мясной отдел» остаётся живым.
        owner => MeatSetsEditorDialog.OpenAsync(owner).FireAndForget("MeatCounterWindow.OpenSets"),
        DefaultCarcassUi(),
        () => MeatSets.Load().Select(s => new MeatSetSummary(s.Name, s.Lines.Count)).ToList(),
        // 2026-12-22 (ТЗ «Туши по описанию владельца», п. 9): «По тушам»; модуль туш выключен или нет связи — вкладка так и пишет. По дням — из allocations чеков периода
        (from, to, ct) => MeatCarcassSource.LoadReportAsync(from, to, ct),
        (from, to, numbers, canSee, progress, ct) => MeatCarcassDaysLoader.LoadAsync(from, to, numbers, canSee, progress, ct));

    /// <summary>2026-12-20 (ответ Умара 19.12): закрыть/удалить тушу — право как у накладных закупок (владелец, админ или can_edit_purchase_documents); связь — как у остальных серверных действий владельца;
    /// после результата перечитывается список туш для чека; «Открыть ревизию» — через окно владельца (раздел «Склад», вкладка «Ревизия»).</summary>
    private static MeatCarcassUi DefaultCarcassUi() => new(
        () => App.AuthApi is { } auth && MeatCarcassActions.CanManage(auth.UserPayload),
        () => !(OfflineModeHelper.SellLocally || ServerOutageMonitor.IsOutage || SessionExpiryMonitor.IsExpired),
        (id, writeOff, ct) => MeatCarcassActions.CloseAsync(id, writeOff, ct),
        (id, ct) => MeatCarcassActions.DeleteAsync(id, ct),
        () => ServerCarcasses.RefreshAsync(force: true),
        () => (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<OwnerShellWindow>().FirstOrDefault()?.OpenWarehouseRevision() == true);

    /// <summary>Открыть окно «Мясной отдел» из меню владельца (пункт виден только при <see cref="MeatCounterFeature.IsAvailable"/>).</summary>
    public static void Open(Window? owner) => Open(owner, DefaultOptions());
}
