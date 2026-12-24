using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Packages;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-23 (ТЗ «Докачка модулей Маркетплейса», этап 1; решение владельца 23.12: после 1.18.15 новое приходит модулями Маркетплейса):
// слой «пакет, иначе встроенное» для карточек Маркетплейса. Если у модуля установлен подписанный пакет контента (ModulePackages), его тексты на 5 языках,
// значок, цвет, «Как пользоваться», «Для кого», требования и кадры «Как это работает» заменяют встроенные (MarketplaceModuleContent / MarketplaceDemos);
// пакета нет, он в карантине или отозван — карточка как раньше. Здесь же — состояние пакета на странице модуля и запуск фоновой докачки.
// Модуль ничего не исполняет и не трогает ни деньги, ни токен, ни настройки, ни базу кассы.
internal static class MarketplaceModulePackages
{
    internal const string MediaScheme = "nurmodule://"; // 2026-12-24 (аудит №8, п. 4): виден окну шагов — медиа пакета грузится в фоне
    private const string IconPrefix = "pkg:";
    private static int _installed;
    private static int _paymentWindows;

    /// <summary>Подключить при старте программы (один раз): источник медиа из пакетов, пауза на время окна оплаты, фоновая проверка каталога.
    /// Никогда не бросает — касса стартует и без модулей.</summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1)
            return;
        try
        {
            MarketplaceMedia.Source = new PackageMediaSource(MarketplaceMedia.Source);
            // Пауза докачки, пока открыто окно оплаты (ТЗ 4.3): считаем открытые денежные окна. «Window» без пространства имён — на Android это окно-слой NurMarketKassa.Window с теми же событиями.
            // 2026-12-23 (аудит №7, М-7): не только оплата чека — и оплата долга, возврат, закрытие смены, оплата поставщику (единая точка — события открытия/закрытия окна).
            Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
            {
                if (IsMoneyWindow(w))
                    Interlocked.Increment(ref _paymentWindows);
            });
            Window.WindowClosedEvent.AddClassHandler<Window>((w, _) =>
            {
                if (IsMoneyWindow(w) && Interlocked.Decrement(ref _paymentWindows) < 0)
                    Interlocked.Exchange(ref _paymentWindows, 0);
            });
            var shared = ModulePackages.Shared;
            shared.PauseProbe = () => Volatile.Read(ref _paymentWindows) > 0;
            shared.BuildCardsInBackground = true; // 2026-12-23 (аудит №7, п. 8): подпись и файлы карточек — не в потоке интерфейса
            shared.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: запуск докачки не удался ({ex.GetType().Name}: {ex.Message}) — работает встроенное.", "WARNING");
        }
    }

    /// <summary>2026-12-23 (аудит №7, М-7): окна, где идут деньги — на время любого из них докачка модулей стоит.</summary>
    internal static bool IsMoneyWindow(object? w) =>
        w is CheckoutDialog or PayDebtDialog or PayDebtMethodDialog or ReturnSaleDialog or CloseShiftDialog or AcceptDebtPaymentWindow or SupplierDebtPayDialog;

    /// <summary>Код модуля по Id элемента витрины («module:meat_counter» → meat_counter; «estimate» → estimate); темы, виды и прочее — null.</summary>
    internal static string? ModuleOf(string itemId)
    {
        var id = itemId.StartsWith("module:", StringComparison.Ordinal) ? itemId["module:".Length..] : itemId;
        return ModulePackageFormat.IsValidModuleCode(id) ? id : null;
    }

    /// <summary>Наложить контент пакета на собранный элемент (вызывает MarketplaceContent.Enrich последним). Сбой — журнал, элемент остаётся встроенным.</summary>
    internal static void Apply(MarketplaceItem item)
    {
        if (ModuleOf(item.Id) is not { } module)
            return;
        try
        {
            var card = ModulePackages.Shared.CardOf(module);
            if (card is not null)
                ApplyCard(item, card);
            ApplyState(item, module, ModulePackages.Shared.StateOf(module));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: контент пакета «{module}» не наложен ({ex.Message}) — встроенный.", "WARNING");
        }
    }

    private static void ApplyCard(MarketplaceItem item, ModuleCard card)
    {
        item.Title = card.Title.Pick();
        item.LongDescription = card.Description.Pick();
        if (card.ShortLine is { } line)
        {
            item.Line = line.Pick();
            item.ShortDescription = line.Pick();
        }
        if (card.Tagline is { } tagline)
            item.Tagline = tagline.Pick();
        if (card.HowTo.Count > 0)
            item.HowTo = card.HowTo.Select(t => t.Pick()).ToList();
        if (card.ForWhom.Count > 0)
            item.Audience = card.ForWhom.Select(t => t.Pick()).ToList();
        if (card.Requirements.Count > 0)
            item.Requirements = card.Requirements.Select(t => t.Pick()).ToList();
        if (card.Features.Count > 0)
            item.Features = card.Features.Select(t => t.Pick()).ToList();
        if (card.Note is { } note)
            item.Note = note.Pick();
        if (card.Color is { } color)
            item.IconColor = color;
        // Значок: свой из пакета (path-data SVG) важнее ключа встроенного набора; ни того, ни другого — остаётся встроенный.
        if (card.IconPathData is not null && SafeGeometry(card.IconPathData))
            item.IconKey = IconPrefix + card.Module;
        else if (card.IconKey is { } key && MarketplaceIcons.Has(key))
            item.IconKey = key;
        if (card.Steps.Count > 0)
        {
            var steps = card.Steps.Where(s => FindMedia(card, s.FileStem) is not null).Select(s => new MarketplaceSlide(s.FileStem, s.Caption.Pick())).ToList();
            if (steps.Count > 0)
                item.Steps = steps;
        }
    }

    /// <summary>Состояние пакета на странице модуля: строка под кнопками и кнопка «Установить / Обновить» (без лишних окон).</summary>
    private static void ApplyState(MarketplaceItem item, string module, ModulePackageUiState state)
    {
        if (state.Kind == ModulePackageUiKind.None)
            return;
        var text = state.Kind switch
        {
            ModulePackageUiKind.Install or ModulePackageUiKind.Update => Tr.T("Описание и материалы модуля: ", "Модулдун сыпаттамасы жана материалдары: ", "Module description and materials: ",
                "Modül açıklaması ve materyalleri: ", "Modul tavsifi va materiallari: ") + state.Label,
            ModulePackageUiKind.Quarantine => state.Label + " — " + Tr.T("пакет модуля отключён, показано встроенное описание", "модулдун пакети өчүрүлдү, ичине орнотулган сыпаттама көрсөтүлдү",
                "the module package is turned off, the built-in description is shown", "modül paketi kapatıldı, yerleşik açıklama gösteriliyor", "modul paketi o'chirildi, ichki tavsif ko'rsatilgan"),
            _ => state.Label,
        };
        item.ActionHint = string.IsNullOrWhiteSpace(item.ActionHint) ? text : item.ActionHint + "\n" + text;
        if (state.Kind is ModulePackageUiKind.Install or ModulePackageUiKind.Update)
        {
            var list = item.Secondary.ToList();
            list.Add(new MarketplaceAction(state.Label, () => ModulePackages.Shared.InstallNow()));
            item.Secondary = list;
        }
    }

    /// <summary>path-data значка модуля для MarketplaceIcons («pkg:&lt;код&gt;»); не пакетный ключ или пакета нет — null.</summary>
    internal static string? IconPathData(string key)
    {
        if (!key.StartsWith(IconPrefix, StringComparison.Ordinal))
            return null;
        try
        {
            return ModulePackages.Shared.CardOf(key[IconPrefix.Length..])?.IconPathData;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: значок «{key}» не прочитан ({ex.Message}).", "WARNING");
            return null;
        }
    }

    /// <summary>Кадр «Как это работает» из пакета: media/&lt;имя&gt;.&lt;язык&gt;.webp|png, затем без языка; null — в пакете нет (ищется встроенный).</summary>
    internal static string? ResolveMedia(MarketplaceItem item, string stem, string[] extensions, string language)
    {
        if (ModuleOf(item.Id) is not { } module)
            return null;
        try
        {
            return ModulePackages.Shared.CardOf(module) is { } card ? FindMedia(card, stem, extensions, language) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: медиа «{module}/{stem}» не найдено ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private static string? FindMedia(ModuleCard card, string stem, string[]? extensions = null, string? language = null)
    {
        extensions ??= [".webp", ".png"];
        language ??= ModulePackageFormat.CurrentLanguage;
        var names = new List<string>();
        if (language != "ru")
            names.AddRange(extensions.Select(e => $"media/{stem}.{language}{e}"));
        names.AddRange(extensions.Select(e => $"media/{stem}{e}"));
        foreach (var n in names)
            if (card.HasFile(n))
                return MediaScheme + card.Module + "/" + n;
        return null;
    }

    private static bool SafeGeometry(string data)
    {
        try
        {
            Avalonia.Media.Geometry.Parse(data);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Медиа: «nurmodule://код/путь» — файл пакета (байты сверены с подписанным манифестом), остальное — прежний источник.</summary>
    private sealed class PackageMediaSource(IMarketplaceMediaSource inner) : IMarketplaceMediaSource
    {
        public Stream? Open(string uri)
        {
            if (!uri.StartsWith(MediaScheme, StringComparison.Ordinal))
                return inner.Open(uri);
            try
            {
                var rest = uri[MediaScheme.Length..];
                var slash = rest.IndexOf('/');
                if (slash <= 0)
                    return null;
                var bytes = ModulePackages.Shared.CardOf(rest[..slash])?.ReadMedia(rest[(slash + 1)..]);
                return bytes is null ? null : new MemoryStream(bytes, writable: false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Модули: медиа «{uri}» не открылось ({ex.Message}).", "WARNING");
                return null;
            }
        }
    }
}
