using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса в мясных магазинах»): в раскрывающейся панели «Параметры ▾» приёмки — одна короткая кнопка «Туша» (окно «Туша → разделить на категории», CarcassSplitDialog; в его подвале — «Список туш» с аналитикой, CarcassesWindow).
/// Кнопка видна, только когда включён модуль «Выход мяса» (<see cref="CarcassYieldFeature"/>); включение и выключение в Маркетплейсе действует без перезапуска. На кнопке разделения — номер и число категорий, когда строки уже помечены тушей.
/// Сам приход проводится как обычно (один документ на тушу); запись в журнале туш создаётся при проведении прихода (PurchaseReceivingService → CarcassJournal.OnReceiptPosted).</summary>
public partial class WarehouseWindow
{
    private Button? _rcvCarcassSplitButton;

    private void InitReceivingCarcassSplit()
    {
        if (_rcvCarcassSplitButton is not null || _rcvParamsWrap is not { } wrap)
            return;
        var split = new Button { Name = "ReceivingCarcassSplitButton", MinHeight = 44, Focusable = false, Margin = new Avalonia.Thickness(0, 0, 10, 8), IsVisible = false };
        split.Classes.Add("SecondaryButton");
        Avalonia.Automation.AutomationProperties.SetAutomationId(split, "carcass-split-button");
        ToolTip.SetTip(split, Tr.T("Купили тушу целиком: впишите вес и цену за кг, отметьте категории (вырезка, рёбра, мякоть…) — приход пойдёт одним документом, у каждой категории вес и себестоимость, а продажи и прибыль по туше будут в «Тушах»",
            "Союшту бүтүндөй сатып алдыңыз: салмагын жана 1 кг баасын жазыңыз, категорияларды (бөйрөк эт, кабырга, жумшак эт…) белгилеңиз — кирүү бир документ менен өтөт, ар бир категорияда салмак жана өздүк баа, ал эми союш боюнча сатуулар жана пайда «Союштарда» болот",
            "Bought a whole carcass: enter the weight and the price per kg, tick the categories (tenderloin, ribs, pulp…) — the delivery goes as one document, each category gets its weight and cost, and the carcass sales and profit are in “Carcasses”",
            "Karkası bütün aldınız: ağırlığı ve kilo fiyatını yazın, kategorileri (fileto, kaburga, kuşbaşı…) işaretleyin — giriş tek belge olarak gider, her kategorinin ağırlığı ve maliyeti olur, karkasın satış ve kârı «Karkaslar»da görünür",
            "Butun tusha sotib oldingiz: vazn va 1 kg narxini yozing, kategoriyalarni (file, qovurg'a, go'sht…) belgilang — kirim bitta hujjat bilan o'tadi, har bir kategoriyada vazn va tannarx bo'ladi, tusha bo'yicha sotuv va foyda «Tushalar»da bo'ladi"));
        split.Click += async (_, _) =>
        {
            CommitReceivingEdit();
            if (await CarcassSplitDialog.OpenAsync(this, _viewModel.ReceivingLines.ToList(), _viewModel.HasReceivingSupplier).ConfigureAwait(true))
                RefreshReceivingSummary();
            RefreshReceivingCarcassButtons();
            ReceivingScanBox.Focus();
        };
        _rcvCarcassSplitButton = split;
        // перед подсказкой «Как работает…» — она последняя строка панели
        var at = wrap.Children.IndexOf(ReceivingHintText);
        wrap.Children.Insert(at >= 0 ? at : wrap.Children.Count, split);

        Action changed = () => Dispatcher.UIThread.Post(RefreshReceivingCarcassButtons, DispatcherPriority.Background);
        // 2026-12-13 (аудит Н-5): номер туши сменился при записи (№N занят другой программой) — говорим новый, а не оставляем старый в окне и на кнопке
        Action<int, int> renumbered = (asked, actual) => Dispatcher.UIThread.Post(() =>
        {
            RefreshReceivingCarcassButtons();
            SuccessToast.Show(Tr.T($"Туша записана под номером №{actual}: №{asked} уже занят.", $"Союш №{actual} номери менен жазылды: №{asked} бош эмес.",
                $"The carcass was saved as №{actual}: №{asked} was already taken.", $"Karkas №{actual} numarasıyla kaydedildi: №{asked} dolu.", $"Tusha №{actual} raqami bilan saqlandi: №{asked} band."));
        });
        split.AttachedToVisualTree += (_, _) =>
        {
            CarcassJournal.NumberChanged += renumbered;
            TariffGate.PacksChanged += changed;
            CompanyModules.Changed += changed;
            _viewModel.ReceivingLines.CollectionChanged += OnReceivingLinesForCarcass;
            RefreshReceivingCarcassButtons();
        };
        split.DetachedFromVisualTree += (_, _) =>
        {
            CarcassJournal.NumberChanged -= renumbered;
            TariffGate.PacksChanged -= changed;
            CompanyModules.Changed -= changed;
            _viewModel.ReceivingLines.CollectionChanged -= OnReceivingLinesForCarcass;
        };
        RefreshReceivingCarcassButtons();
    }

    private void OnReceivingLinesForCarcass(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.UIThread.Post(RefreshReceivingCarcassButtons, DispatcherPriority.Background);

    private void RefreshReceivingCarcassButtons()
    {
        if (_rcvCarcassSplitButton is not { } split)
            return;
        var on = CarcassYieldFeature.IsAvailable;
        split.IsVisible = on;
        var tagged = _viewModel.ReceivingLines.Where(l => l.CarcassSplit is not null).ToList();
        // 2026-12-18: в названии кнопки — номер и вид («Туша №3 · Корова»); длинное название туши в узкую панель не кладём (оно в окне разделения и в списке туш)
        var head = tagged.Count == 0 ? "" : CarcassTexts.Title(tagged[0].CarcassSplit!.Number, tagged[0].CarcassSplit!.Kind, tagged[0].CarcassSplit!.KindText, "");
        var text = tagged.Count == 0
            ? Tr.T("Туша", "Союш", "Carcass", "Karkas", "Tusha")
            : Tr.T($"{head} · категорий: {tagged.Count}", $"{head} · категория: {tagged.Count}", $"{head} · categories: {tagged.Count}", $"{head} · kategori: {tagged.Count}", $"{head} · kategoriya: {tagged.Count}");
        split.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(split, text);
    }
}
