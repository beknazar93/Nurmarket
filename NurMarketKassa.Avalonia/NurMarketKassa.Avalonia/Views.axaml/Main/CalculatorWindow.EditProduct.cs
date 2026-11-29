using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-11-27 (просьба владельца: «в калькуляции сразу редактировать товары при нажатии»): «Проверка цен» — клик или Enter по строке открывает
// ту же карточку товара (ProductEditDialog), что в «Складе → Товары»; после сохранения таблица и итоги склада пересчитываются.
public partial class CalculatorWindow
{
    /// <summary>Пока карточка открывается или открыта, новые нажатия по строкам игнорируются (клик даёт Tapped дважды при двойном щелчке).</summary>
    private bool _editProductBusy;

    /// <summary>Подмена для тестов: открыть редактор товара и вернуть id сохранённого товара (null — не сохранён). По умолчанию — настоящая карточка.</summary>
    public Func<CatalogProductTileVm, Task<string?>>? ProductEditorOverride { get; set; }

    /// <summary>Подмена для тестов: есть ли право «Склад: редактирование». По умолчанию — право из профиля (владелец и администратор — всегда).</summary>
    public Func<bool>? CanEditProductsOverride { get; set; }

    private bool CanEditProducts() =>
        CanEditProductsOverride?.Invoke()
        ?? (App.AppHost?.Services.GetService<IPermissionService>() is not { } permissions || permissions.HasPermission(PosPermissions.EditProducts));

    private void WireAuditEdit()
    {
        AuditGrid.Tapped += AuditGrid_Tapped;
        // Туннель: DataGrid сам разбирает Enter (переход на строку ниже) — ловим раньше него.
        AuditGrid.AddHandler(KeyDownEvent, AuditGrid_KeyDown, RoutingStrategies.Tunnel);
        AuditGrid.LoadingRow += (_, e) =>
        {
            var can = CanEditProducts();
            e.Row.Cursor = can ? new Cursor(StandardCursorType.Hand) : null;
            ToolTip.SetTip(e.Row, can
                ? Tr.T("Нажмите, чтобы изменить товар", "Товарды өзгөртүү үчүн басыңыз", "Click to edit the product", "Ürünü düzenlemek için tıklayın", "Mahsulotni o'zgartirish uchun bosing")
                : Tr.T("Только просмотр: нет права «Склад: редактирование»", "Көрүү гана: «Склад: түзөтүү» укугу жок", "View only: no “Warehouse: edit” permission", "Yalnızca görüntüleme: «Depo: düzenleme» yetkisi yok", "Faqat ko'rish: «Ombor: tahrirlash» huquqi yo'q"));
        };
    }

    private void AuditGrid_Tapped(object? sender, TappedEventArgs e)
    {
        // Только строка товара: заголовки колонок (сортировка) и полосы прокрутки не в счёт.
        var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        if (row?.DataContext is AuditRow audit)
            _ = OpenAuditProductAsync(audit);
    }

    private void AuditGrid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || AuditGrid.SelectedItem is not AuditRow audit)
            return;
        e.Handled = true;
        _ = OpenAuditProductAsync(audit);
    }

    internal async Task OpenAuditProductAsync(AuditRow audit)
    {
        if (_editProductBusy || string.IsNullOrEmpty(audit.ProductId))
            return;
        var product = _products.FirstOrDefault(p => string.Equals(p.Id, audit.ProductId, StringComparison.Ordinal));
        if (product is null)
            return;
        if (!CanEditProducts())
        {
            PosLogger.Log("Калькуляция: правка товара отклонена — у сотрудника нет права «Склад: редактирование» (can_edit_products).", "INFO");
            App.AppHost?.Services.GetService<IUserPrompts>()?.ShowToast(Tr.T("Нет права «Склад: редактирование» — только просмотр.",
                "«Склад: түзөтүү» укугу жок — көрүү гана.", "No “Warehouse: edit” permission — view only.",
                "«Depo: düzenleme» yetkisi yok — yalnızca görüntüleme.", "«Ombor: tahrirlash» huquqi yo'q — faqat ko'rish."));
            return;
        }

        _editProductBusy = true;
        try
        {
            var savedId = ProductEditorOverride is { } editor ? await editor(product).ConfigureAwait(true) : await OpenProductCardAsync(product).ConfigureAwait(true);
            if (savedId is not null)
                ReloadProducts(); // строка и итоги склада — из свежей базы (она уже обновлена точечно)
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Калькуляция: карточка товара {product.Id} не открылась: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }
        finally
        {
            _editProductBusy = false;
        }
    }

    /// <summary>Та же последовательность, что WarehouseWindow.EditProductCoreAsync: свежая карточка с сервера (плитка из кэша не хранит оптовую цену, наценку, доп. штрихкоды —
    /// «Сохранить» стёр бы их), диалог ProductEditDialog, точечное обновление каталога. Возвращает id сохранённого товара или null.</summary>
    private async Task<string?> OpenProductCardAsync(CatalogProductTileVm product)
    {
        var catalogApi = App.AppHost?.Services.GetService<ICatalogApiService>();
        var prompts = App.AppHost?.Services.GetService<IUserPrompts>();
        if (catalogApi is null)
        {
            prompts?.ShowToast(Tr.T("Редактирование товара недоступно в этом режиме.", "Бул режимде товарды түзөтүүгө болбойт.", "Editing products isn't available in this mode.", "Bu modda ürün düzenlenemez.", "Bu rejimda mahsulotni tahrirlab bo'lmaydi."));
            return null;
        }

        var toEdit = product;
        var fromCache = true;
        try
        {
            var productId = product.Id;
            var detail = await ServerAnswerWait.ForegroundAsync("products/detail", t => catalogApi.ProductsDetailAsync(productId, t),
                default, slow => { if (slow) Dispatcher.UIThread.Post(() => prompts?.ShowToast(ModalShell.ServerWaitText(3))); }).ConfigureAwait(true);
            var apiBaseUrl = App.AppHost?.Services.GetService<AppSettings>()?.ApiBaseUrl ?? "";
            if (detail is { } json && ProductCatalogMapper.TryTile(json, apiBaseUrl) is { } fresh)
            {
                fresh.ProductImagePath = product.ProductImagePath;
                toEdit = fresh;
                fromCache = false;
            }
        }
        catch (ServerNotAnsweringException)
        {
            prompts?.ShowToast(ServerAnswerWait.SlowMessage, isWarning: true);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Калькуляция: свежая карточка товара не прочитана: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }

        if (fromCache && !OfflineModeHelper.UseLocalOperations)
        {
            prompts?.ShowToast(Tr.T("Карточка открыта из памяти кассы — сервер не ответил. Сохранятся только поля, которые вы измените.",
                "Карточка кассанын эсинен ачылды — сервер жооп берген жок. Сиз өзгөрткөн талаалар гана сакталат.",
                "The card was opened from the till's memory — the server did not answer. Only the fields you change will be saved.",
                "Kart kasanın belleğinden açıldı — sunucu yanıt vermedi. Yalnızca değiştirdiğiniz alanlar kaydedilir.",
                "Karta kassa xotirasidan ochildi — server javob bermadi. Faqat siz o'zgartirgan maydonlar saqlanadi."), isWarning: true);
        }

        var dialog = new ProductEditDialog(catalogApi, toEdit);
        var saved = await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        if (!saved)
            return null;
        var id = dialog.SavedProductId ?? product.Id;
        // Запись ещё идёт (SavePending) — итог придёт плашкой из диалога, каталог обновит лента (CatalogChanged → ReloadProducts).
        if (!dialog.SavePending)
        {
            SuccessToast.Show(Tr.T("Товар сохранён.", "Товар сакталды.", "Product saved.", "Ürün kaydedildi.", "Mahsulot saqlandi."));
            await CatalogCacheService.RefreshProductsAsync([id]).ConfigureAwait(true);
        }

        return id;
    }
}
