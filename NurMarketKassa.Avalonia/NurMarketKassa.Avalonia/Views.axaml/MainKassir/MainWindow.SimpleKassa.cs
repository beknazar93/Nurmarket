using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-04 (отзывы клиентов): связь окна кассы с видом «Простая касса» — включение и выключение, пункт меню «⋯»,
/// настройка кнопок, карточка товара из «Изменить товар». Режим по умолчанию выключен: пока его не включали, окно кассы не меняется.</summary>
public partial class MainWindow
{
    private const string SimpleKassaLayoutId = "simple";

    private MenuItem? _simpleKassaMenuItem;

    /// <summary>Вид включён на этом компьютере (на телефонах и планшетах Android его нет — там свой вид).</summary>
    internal static bool SimpleKassaOn => !OperatingSystem.IsAndroid() && UserPreferences.Instance.SimpleKassa?.Enabled == true;

    private SimpleKassaView? SimpleView => AltLayoutHost.IsVisible ? _altLayout as SimpleKassaView : null;

    /// <summary>Включить или выключить «Простую кассу»; выбранный вид кассы (MainLayoutMode) не меняется — после выключения он вернётся.</summary>
    internal void SetSimpleKassa(bool on)
    {
        var settings = UserPreferences.Instance.SimpleKassa;
        if (settings is null && !on)
            return;
        settings ??= UserPreferences.Instance.SimpleKassa = new SimpleKassaSettings();
        if (settings.Enabled != on)
        {
            settings.Enabled = on;
            UserPreferences.Instance.SaveToDisk();
            PosLogger.Log(on ? "Включён вид «Простая касса»." : "Вид «Простая касса» выключен.", "UI");
        }
        _viewModel.CloseSideMenu();
        RefreshLayoutMode();
    }

    /// <summary>Пункт «Простая касса» / «Обычная касса» в меню «⋯» появляется только у тех, кто режим уже включал.</summary>
    private void RefreshSimpleKassaMenuItem()
    {
        if (OperatingSystem.IsAndroid() || UserPreferences.Instance.SimpleKassa is null || HeaderMoreButton.Flyout is not MenuFlyout menu)
        {
            if (_simpleKassaMenuItem is not null)
                _simpleKassaMenuItem.IsVisible = false;
            return;
        }
        if (_simpleKassaMenuItem is null)
        {
            _simpleKassaMenuItem = new MenuItem
            {
                Classes = { "header-menu-item" },
                Icon = new PathIcon { Width = 18, Height = 18 },
            };
            if (this.TryFindResource("IconBolt", out var icon) && icon is Avalonia.Media.Geometry geometry)
                ((PathIcon)_simpleKassaMenuItem.Icon).Data = geometry;
            _simpleKassaMenuItem.Click += SimpleKassaMenu_Click;
            menu.Items.Add(_simpleKassaMenuItem);
        }
        _simpleKassaMenuItem.Header = SimpleKassaOn ? SimpleKassaActions.ExitTitle : SimpleKassaActions.ModeTitle;
        _simpleKassaMenuItem.IsVisible = true;
    }

    private void SimpleKassaMenu_Click(object? sender, RoutedEventArgs e) => SetSimpleKassa(!SimpleKassaOn);

    /// <summary>«Настроить кнопки» из «Доп. функций» — то же право, что у настроек кассы.</summary>
    internal void OpenSimpleKassaSetup()
    {
        if (!Authorize(PosPermissions.ViewSettings))
            return;
        _ = SimpleKassaSetupWindow.OpenAsync(this);
    }

    /// <summary>Карточку товара из кассы открывает только тот, кому доступен «Склад» и разрешено менять товары.</summary>
    internal bool CanOpenProductCard(CartLineItemVm line) =>
        !string.IsNullOrWhiteSpace(line.ProductId)
        && _permissions.HasPermission(PosPermissions.EditProducts)
        && _viewModel.SideMenu.CanViewWarehouse;

    internal async Task OpenProductCardAsync(CartLineItemVm line)
    {
        if (!CanOpenProductCard(line))
            return;
        var productId = line.ProductId!;
        var tile = LocalProductRepository.Instance.TryGetTileById(productId);
        var catalogApi = App.AppHost?.Services.GetService<ICatalogApiService>();
        if (tile is null || catalogApi is null)
        {
            _viewModel.Basket.CartMessage = Tr.T("Карточка этого товара недоступна.", "Бул товардын карточкасы жеткиликсиз.", "The card of this product is not available.",
                "Bu ürünün kartı kullanılamıyor.", "Bu mahsulot kartasi mavjud emas.");
            return;
        }
        try
        {
            var toEdit = tile;
            try
            {
                // свежая карточка с сервера: плитка из памяти хранит не все поля
                var detail = await ServerAnswerWait.ForegroundAsync("products/detail", t => catalogApi.ProductsDetailAsync(productId, t)).ConfigureAwait(true);
                if (detail is { } json && ProductCatalogMapper.TryTile(json, PosApp.Settings?.ApiBaseUrl ?? "") is { } fresh)
                {
                    fresh.ProductImagePath = tile.ProductImagePath;
                    toEdit = fresh;
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"CART: карточка {productId} перед изменением не прочитана ({ex.GetType().Name}: {ex.Message}) — форма из памяти кассы.", "WARNING");
            }

            var dialog = new ProductEditDialog(catalogApi, toEdit);
            if (await dialog.ShowDialog<bool>(this).ConfigureAwait(true) && !dialog.SavePending)
                await ServerAnswerWait.ForegroundAsync("catalog/refresh", t => CatalogCacheService.RefreshProductsAsync([dialog.SavedProductId ?? productId], t)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART: карточка товара {productId} из «Простой кассы» не открылась: {ex}", "WARNING");
            _prompts.ShowWarning(Tr.T("Не удалось открыть карточку товара: ", "Товардын карточкасын ачуу мүмкүн болгон жок: ", "Could not open the product card: ",
                "Ürün kartı açılamadı: ", "Mahsulot kartasini ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
    }
}
