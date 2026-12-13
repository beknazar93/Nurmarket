using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13: плитка называется «Мясо: выход и учёт туш» (кнопка «Выход мяса» в приёмке названа по-прежнему). 2026-12-01 (1.18.0, страница «Выход мяса при приходе» в Маркетплейсе): кадры НАСТОЯЩЕГО окна «Склад → Приёмка» (светлая тема, 1280×720) на вымышленном мясном магазине:
/// 1 строка «Говядина (туша), кг» с кнопкой «Выход мяса» (у штучного сока кнопки нет), 2 блок открыт (куплено 300 кг по 400 сом, выход пока 100 %), 3 вписали выход 75 % — в продаже 225 кг,
/// отходы 75 кг, себестоимость 533,33 сом/кг, поставщику 120 000 сом, 4 вместо % вписали вес в продажу 225 кг — выход 75 % посчитан сам, 5 вписали выход 150 % — красная причина (строку не проведут),
/// 6 следующий приход той же говядины — выход 75 % подставлен («запомнился»). Окна для примечания прихода («Брутто 300 кг, выход 75 %, отходы 75 кг») в кассе нет — оно уходит на сервер вместе с приходом, кадра нет.
/// Включается NURMARKET_MP_SHOTS=1 (см. MarketplaceShots), папка module_carcass_yield. Данные вымышленные, память выхода — во временной папке, на диск настоящей кассы ничего не пишется.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceShotsCarcassYieldTests
{
    private const string Folder = "module_carcass_yield";
    private static readonly UiSize Hd = new(MarketplaceShots.Width, MarketplaceShots.Height);

    private static int Idx(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => 1, AppLanguage.Uzbek => 2, _ => 0 };

    private static T ById<T>(Visual root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetAutomationId(c) == id);

    private static void Save(SKBitmap frame, int number, AppLanguage lang) => MarketplaceShots.Save(frame, Folder, number, lang);

    /// <summary>Список карточек — к самому низу: карточка с раскрытым блоком выше окна 1280×720, внизу видны блок, итоговая строка и «К оплате поставщику».</summary>
    private static void ScrollToBottom(Window window)
    {
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(x => x.Name == "ReceivingCardsScroll");
        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        UiShot.Settle(4, 40);
    }

    private static void Shoot(Window window, int number, AppLanguage lang, bool bottom = true)
    {
        if (bottom)
            ScrollToBottom(window);
        // подсказка кнопки (мышь осталась над ней после клика) — не часть кадра
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(window, new Point(2, 2));
        UiShot.Settle(6, 40);
        using var frame = KbShots.Frame(window, Hd);
        Save(frame, number, lang);
    }

    [AvaloniaFact]
    public async Task CarcassYield_Frames()
    {
        if (!MarketplaceShots.Want(Folder))
            return;
        await TestHost.WarmAsync();
        var savedFlag = UserPreferences.Instance.CarcassYieldEnabled;
        var savedAccount = UserPreferences.Instance.LastDataAccountKey;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "mp-carcass-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            UserPreferences.Instance.CarcassYieldEnabled = true;
            UserPreferences.Instance.LastDataAccountKey = null; // без компании модули сервера не читаются — решает местный признак
            CompanyModules.ResetForTests();
            CarcassYieldMemory.DataDirOverride = dir; // память выхода — во временную папку
            CarcassYieldMemory.Reset();

            foreach (var lang in MarketplaceShots.Langs)
            {
                var i = Idx(lang);
                var beefName = new[] { "Говядина (туша)", "Уй эти (союш)", "Mol go'shti (tusha)" }[i];
                var juiceName = new[] { "Сок яблочный 1 л", "Алма ширеси 1 л", "Olma sharbati 1 l" }[i];
                CarcassYieldMemory.Reset();
                File.Delete(Path.Combine(dir, "receiving-carcass-yield.json"));

                UiShot.Setup(UiTheme.Light, lang);
                var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
                using (UiShot.Render(window, Hd)) { }
                try
                {
                    UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
                    UiShot.Settle(10);
                    var vm = (WarehouseViewModel)window.DataContext!;
                    vm.ReceivingLines.Clear();
                    var meat = new ReceivingLineVm { Barcode = "2000000000011", ProductName = beefName, Source = ReceivingSource.Warehouse, Quantity = 300, PurchasePrice = 400, SalePrice = 650, Unit = "кг" };
                    var juice = new ReceivingLineVm { Barcode = "4600000000019", ProductName = juiceName, Source = ReceivingSource.Warehouse, Quantity = 12, PurchasePrice = 64.5, SalePrice = 89, Unit = "шт" };
                    vm.ReceivingLines.Add(meat);
                    vm.ReceivingLines.Add(juice);
                    UiShot.Settle(12);

                    // 1. кнопка «Выход мяса» у весового товара; у штучного сока её нет
                    Shoot(window, 1, lang, bottom: false);

                    // 2. блок открыт: куплено 300 кг по 400 сом, выход пока 100 %
                    vm.ReceivingLines.Remove(juice); // дальше — одна строка: итог прихода читается без чужих сумм
                    UiShot.Settle(8);
                    var card = RcvCards.Card(window, meat);
                    UiDrive.Click(window, ById<Button>(card, "carcass-toggle"));
                    UiShot.Settle(8);
                    Shoot(window, 2, lang);

                    // 3. выход 75 %
                    UiDrive.Type(window, ById<TextBox>(card, "carcass-yield"), "75");
                    UiShot.Settle(8);
                    Shoot(window, 3, lang);

                    // 4. вместо процентов — вес, который идёт в продажу
                    UiDrive.Type(window, ById<TextBox>(card, "carcass-net"), "225");
                    UiShot.Settle(8);
                    Shoot(window, 4, lang);

                    // 5. выход больше 100 % — красная причина
                    UiDrive.Type(window, ById<TextBox>(card, "carcass-yield"), "150");
                    UiShot.Settle(8);
                    Shoot(window, 5, lang);

                    // 6. следующий приход той же говядины: прошлый выход подставлен сам (в приёмке запоминается при проведении — здесь тот же вызов)
                    UiDrive.Type(window, ById<TextBox>(card, "carcass-yield"), "75");
                    UiShot.Settle(6);
                    CarcassYieldMemory.Remember(meat.ProductId, meat.Barcode, meat.CarcassYieldPercent ?? 75m);
                    vm.ReceivingLines.Clear();
                    var next = new ReceivingLineVm { Barcode = "2000000000011", ProductName = beefName, Source = ReceivingSource.Warehouse, Quantity = 250, PurchasePrice = 410, SalePrice = 650, Unit = "кг" };
                    vm.ReceivingLines.Add(next);
                    UiShot.Settle(10);
                    var card2 = RcvCards.Card(window, next);
                    UiDrive.Click(window, ById<Button>(card2, "carcass-toggle"));
                    UiShot.Settle(8);
                    Shoot(window, 6, lang);
                }
                finally
                {
                    window.Close();
                    UiShot.Pump();
                }
            }
        }
        finally
        {
            UserPreferences.Instance.CarcassYieldEnabled = savedFlag;
            UserPreferences.Instance.LastDataAccountKey = savedAccount;
            CompanyModules.ResetForTests();
            CarcassYieldMemory.DataDirOverride = null;
            CarcassYieldMemory.Reset();
            try { Directory.Delete(dir, true); } catch { /* временная папка */ }
        }
    }
}
