using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-20 (кусок B плана «Мясо по тушам»): в панели «Параметры ▾» приёмки — кнопка «Новая туша» (окно <see cref="CarcassCreateDialog"/>, создаёт тушу на сервере).
/// Видна, только когда модуль «Учёт мяса по тушам» включён и у пользователя есть право (владелец, админ, can_edit_purchase_documents). Старая кнопка «Туша» (локальная модель) скрыта и не затронута.
/// Приход сам не проводится: сервер записывает приход и расход/долг при создании туши.</summary>
public partial class WarehouseWindow
{
    private Button? _rcvCarcassCreateButton;

    private void InitReceivingCarcassCreate()
    {
        if (_rcvCarcassCreateButton is not null || _rcvParamsWrap is not { } wrap)
            return;
        var create = new Button { Name = "ReceivingCarcassCreateButton", MinHeight = 44, Focusable = false, Margin = new Avalonia.Thickness(0, 0, 10, 8), IsVisible = false };
        create.Classes.Add("SecondaryButton");
        Avalonia.Automation.AutomationProperties.SetAutomationId(create, "carcass-create-button");
        var text = Tr.T("Новая туша", "Жаңы союш", "New carcass", "Yeni karkas", "Yangi tusha");
        create.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(create, text);
        ToolTip.SetTip(create, Tr.T("Купили тушу целиком: поставщик, вид, название, вес и цена за кг, части (вырезка, рёбра, мякоть…) и оплата — туша создаётся на сервере, приход и долг запишет сам сервер",
            "Союшту бүтүндөй сатып алдыңыз: жеткирүүчү, түрү, аталышы, салмагы жана 1 кг баасы, бөлүктөрү (бөйрөк эт, кабырга, жумшак эт…) жана төлөм — союш серверде түзүлөт, кирүүнү жана карызды сервер өзү жазат",
            "Bought a whole carcass: supplier, kind, name, weight and price per kg, parts (tenderloin, ribs, pulp…) and payment — the carcass is created on the server, which records the delivery and debt itself",
            "Karkası bütün aldınız: tedarikçi, tür, ad, ağırlık ve kilo fiyatı, parçalar (fileto, kaburga, kuşbaşı…) ve ödeme — karkas sunucuda oluşturulur, giriş ve borcu sunucu kendisi yazar",
            "Butun tusha sotib oldingiz: yetkazib beruvchi, tur, nom, vazn va 1 kg narxi, qismlar (file, qovurg'a, go'sht…) va to'lov — tusha serverda yaratiladi, kirim va qarzni server o'zi yozadi"));
        create.Click += async (_, _) =>
        {
            CommitReceivingEdit();
            if (await CarcassCreateDialog.OpenAsync(this).ConfigureAwait(true) is { Ok: true } created)
            {
                SuccessToast.Show(MeatCarcassCreate.CreatedText(created.Number));
                ServerCarcasses.RefreshAsync(force: true).FireAndForget("приход: список туш"); // 2026-12-21: через журнал; новая туша сразу в списке выбора при продаже
            }
            ReceivingScanBox.Focus();
        };
        _rcvCarcassCreateButton = create;
        // перед подсказкой «Как работает…» — она последняя строка панели
        var at = wrap.Children.IndexOf(ReceivingHintText);
        wrap.Children.Insert(at >= 0 ? at : wrap.Children.Count, create);

        Action changed = () => Dispatcher.UIThread.Post(RefreshReceivingCarcassCreateButton, DispatcherPriority.Background);
        create.AttachedToVisualTree += (_, _) =>
        {
            TariffGate.PacksChanged += changed;
            CompanyModules.Changed += changed;
            RefreshReceivingCarcassCreateButton();
        };
        create.DetachedFromVisualTree += (_, _) =>
        {
            TariffGate.PacksChanged -= changed;
            CompanyModules.Changed -= changed;
        };
        RefreshReceivingCarcassCreateButton();
    }

    private void RefreshReceivingCarcassCreateButton()
    {
        if (_rcvCarcassCreateButton is { } create)
            create.IsVisible = CarcassCreateDialog.CanCreate();
    }
}
