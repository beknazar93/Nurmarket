using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-03 (отзыв клиента: «приёмку сделал, потом в Склад → Номенклатура долго ищешь тот же товар и исправляешь название»): «✎ Изменить товар» в строке приёмки
/// («Склад → Приёмка», «Закупки → Приём товара», «Закупка по накладной», «Накладная прихода»). Открывает ту же карточку, что «Склад → Товары» (ProductEditDialog),
/// с тем же правом «Склад: редактирование»; после сохранения обновляется каталог, а строку приёмки обновляет вызывающее окно.</summary>
public static class ReceivingCardEditor
{
    /// <summary>Итог: карточка до правки, сохранённая карточка и <c>Written</c> — запись подтверждена сервером (false — ещё идёт или автономный режим).</summary>
    public sealed record Result(CatalogProductTileVm Before, CatalogProductTileVm After, bool Written);

    /// <summary>Подмена для тестов: вместо карточки — вернуть сохранённый товар (null — не сохранён).</summary>
    public static Func<CatalogProductTileVm, Task<CatalogProductTileVm?>>? EditorOverride { get; set; }

    /// <summary>Подмена для тестов: есть ли право «Склад: редактирование». По умолчанию — право из профиля (владелец и администратор — всегда).</summary>
    public static Func<bool>? CanEditOverride { get; set; }

    private static bool _busy;

    public static string ButtonText => Tr.T("✎ Изменить товар", "✎ Товарды өзгөртүү", "✎ Edit product", "✎ Ürünü düzenle", "✎ Mahsulotni o'zgartirish");

    public static string Hint => Tr.T("Открыть карточку товара (название, штрихкод, цена, категория, единица). Приёмка не потеряется.",
        "Товардын карточкасын ачуу (аты, штрихкоду, баасы, категориясы, бирдиги). Кабыл алуу жоголбойт.",
        "Open the product card (name, barcode, price, category, unit). The receiving is kept.",
        "Ürün kartını aç (ad, barkod, fiyat, kategori, birim). Mal kabul kaybolmaz.",
        "Mahsulot kartasini ochish (nomi, shtrix-kod, narx, kategoriya, birlik). Qabul yo'qolmaydi.");

    public static bool CanEdit() =>
        CanEditOverride?.Invoke()
        ?? (App.AppHost?.Services.GetService<IPermissionService>() is not { } permissions || permissions.HasPermission(PosPermissions.EditProducts));

    /// <summary>Кнопку показываем только у товара склада (у новой строки карточки на сервере ещё нет) и только с правом.</summary>
    public static bool Offered(ReceivingLineVm line) => line.Source == ReceivingSource.Warehouse && Offered(line.ProductId);

    public static bool Offered(string? productId) => !string.IsNullOrWhiteSpace(productId) && CanEdit();

    /// <summary>Открыть карточку товара поверх <paramref name="window"/>. null — не открыта (нет права, товар не найден, уже открывается) или не сохранена.</summary>
    public static async Task<Result?> OpenAsync(Window window, string productId)
    {
        if (_busy || !Offered(productId))
            return null;
        _busy = true;
        try
        {
            return await OpenCoreAsync(window, productId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Приёмка: карточка товара {productId} не открылась: {ex.GetType().Name}: {ex.Message}", "WARNING");
            App.AppHost?.Services.GetService<IUserPrompts>()?.ShowToast(ServerOutageMonitor.UserText(ex), isWarning: true);
            return null;
        }
        finally
        {
            _busy = false;
        }
    }

    // Та же последовательность, что WarehouseWindow.EditProductCoreAsync: свежая карточка с сервера (плитка из кэша не хранит часть полей), диалог, точечное обновление каталога.
    private static async Task<Result?> OpenCoreAsync(Window window, string productId)
    {
        var catalogApi = App.AppHost?.Services.GetService<ICatalogApiService>();
        var prompts = App.AppHost?.Services.GetService<IUserPrompts>();
        var cached = CatalogCacheService.FindProductById(productId);
        if (EditorOverride is { } editor)
        {
            if (cached is null || await editor(cached).ConfigureAwait(true) is not { } edited)
                return null;
            return new Result(cached, edited, true);
        }

        if (catalogApi is null)
        {
            prompts?.ShowToast(Tr.T("Редактирование товара недоступно в этом режиме.", "Бул режимде товарды түзөтүүгө болбойт.", "Editing products isn't available in this mode.", "Bu modda ürün düzenlenemez.", "Bu rejimda mahsulotni tahrirlab bo'lmaydi."));
            return null;
        }

        CatalogProductTileVm? toEdit = null;
        try
        {
            var detail = await ServerAnswerWait.ForegroundAsync("products/detail", t => catalogApi.ProductsDetailAsync(productId, t),
                default, slow => { if (slow) Dispatcher.UIThread.Post(() => prompts?.ShowToast(ModalShell.ServerWaitText(3))); }).ConfigureAwait(true);
            var apiBaseUrl = App.AppHost?.Services.GetService<AppSettings>()?.ApiBaseUrl ?? "";
            if (detail is { } json && ProductCatalogMapper.TryTile(json, apiBaseUrl) is { } fresh)
            {
                fresh.ProductImagePath = cached?.ProductImagePath;
                toEdit = fresh;
            }
        }
        catch (ServerNotAnsweringException)
        {
            prompts?.ShowToast(ServerAnswerWait.SlowMessage, isWarning: true);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Приёмка: свежая карточка товара не прочитана: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }

        var fromCache = toEdit is null;
        toEdit ??= cached;
        if (toEdit is null)
        {
            prompts?.ShowToast(Tr.T("Карточка товара не найдена — откройте «Склад → Товары».", "Товардын карточкасы табылган жок — «Кампа → Товарлар» ачыңыз.",
                "The product card was not found — open “Warehouse → Products”.", "Ürün kartı bulunamadı — «Depo → Ürünler»i açın.", "Mahsulot kartasi topilmadi — «Ombor → Mahsulotlar»ni oching."), isWarning: true);
            return null;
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
        if (!await dialog.ShowDialog<bool>(PosDialogHost.ResolveOwner(window)).ConfigureAwait(true))
            return null;
        var written = !dialog.SavePending && !OfflineModeHelper.UseLocalOperations;
        var id = dialog.SavedProductId ?? productId;
        var after = dialog.SavedRequest is { } request ? Saved(toEdit, request) : null;
        // Запись ещё идёт (SavePending) — итог придёт плашкой из диалога, каталог он обновит сам.
        if (!dialog.SavePending)
        {
            SuccessToast.Show(Tr.T("Товар сохранён.", "Товар сакталды.", "Product saved.", "Ürün kaydedildi.", "Mahsulot saqlandi."));
            await CatalogCacheService.RefreshProductsAsync([id]).ConfigureAwait(true);
        }
        after ??= CatalogCacheService.FindProductById(id);
        return after is null ? null : new Result(toEdit, after, written);
    }

    /// <summary>Сохранённая карточка по тому, что ушло из окна: поле, которое не меняли, остаётся как было при открытии.</summary>
    internal static CatalogProductTileVm Saved(CatalogProductTileVm before, ProductEditRequest r)
    {
        bool Changed(string key) => r.UnchangedKeys?.Contains(key) != true;
        var price = r.SendPrice && r.Price is { } p ? p : before.PriceValue;
        return new CatalogProductTileVm(before.Id, Changed("name") ? r.Name.Trim() : before.Title,
            price.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " сом", Changed("is_weight") ? r.IsWeight : before.MustWeigh, before.ImageUrl)
        {
            Barcode = Changed("barcode") ? (r.Barcode ?? "").Trim() : before.Barcode,
            Unit = Changed("unit") ? r.Unit : before.Unit,
            Quantity = r.SendQuantity ? r.Quantity : before.Quantity,
            PurchasePrice = r.SendPurchasePrice && r.PurchasePrice is { } buy ? buy : before.PurchasePrice,
            WholesalePrice = r.SendWholesalePrice ? r.WholesalePrice ?? 0 : before.WholesalePrice,
            MarkupPercent = r.SendMarkupPercent && r.MarkupPercent is { } markup ? markup : before.MarkupPercent,
            AlternateBarcodeVariants = r.SendAlternateBarcodes ? r.KnownAlternateBarcodeVariants : before.AlternateBarcodeVariants,
        };
    }
}
