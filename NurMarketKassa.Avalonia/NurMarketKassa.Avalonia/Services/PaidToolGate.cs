using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-11 (решение владельца): ОДНА проверка для платных инструментов кассы на «Старте», «Мини» и «Своё» (склад, оплата долга, X-отчёт, «Сотрудники»; схема — <see cref="PaidTools"/>).
/// Закрыто — на кнопке/вкладке замок (<see cref="LockMark"/>), по нажатию окно «подключите» с названием, пояснением «что делает» и ценой ТОЛЬКО с сервера (нет цены — «Платно» без суммы);
/// кнопка «Подключить» открывает Маркетплейс на плитке инструмента. Права сотрудника проверяются отдельно.</summary>
public static class PaidToolGate
{
    /// <summary>Значок замка на закрытой кнопке или вкладке.</summary>
    public const string LockMark = "🔒";

    /// <summary>Окно «подключите». Тесты подменяют (без реального окна); в программе — <see cref="PaidToolLockedWindow"/>. true — человек нажал «Подключить».</summary>
    public static Func<Window?, PaidTool, bool> LockedPrompt = ShowLockedWindow;

    /// <summary>«Подключить»: открыть Маркетплейс на плитке (id плитки). Тесты подменяют (без реальных окон).</summary>
    public static Action<string> OpenMarketplace = ConnectInMarketplace;

    /// <summary>true — инструмент открыт. Закрыт — показано окно «подключите», результат false.</summary>
    public static bool Ensure(PaidTool tool, Window? owner)
    {
        if (PaidTools.IsOpen(tool))
            return true;
        PosLogger.Log($"Платный инструмент «{PaidTools.Name(tool)}» ({tool}): тариф «{TariffGate.CurrentPlanDisplayName}», не подключён — показано окно подключения.", "TARIFF");
        if (LockedPrompt(owner, tool))
            OpenMarketplace(PaidTools.TileOf(tool));
        return PaidTools.IsOpen(tool);
    }

    /// <summary>Цена для окна: серверная цена модуля в месяц — «+N сом/мес к абонплате» (monthly сервера, иначе price_start); пакет — по каталогу тарифов; нет серверной цены — «Платно» без суммы.</summary>
    public static string PriceSentence(PaidTool tool)
    {
        string? amount = null;
        if (FuncModules.Snapshot?.Item(PaidTools.ModuleOf(tool))?.Price is { } monthly)
            amount = new MarketplacePrice(monthly, MarketplacePricePeriod.PerMonth).Label;
        else if (PaidTools.UsesPack(tool) && TariffGate.PackPriceText(PaidTools.TileOf(tool)) is { Length: > 0 } pack)
            amount = pack;
        // 2026-12-12 (аудит 12.12, п. 4): плитки в Маркетплейсе нет (сервер модуль не прислал) — цену называет NurCRM через поддержку.
        if (amount is null && !PaidTools.HasMarketplaceTile(tool))
            return Tr.T("Платно. Цену сообщит NurCRM.", "Акылуу. Бааны NurCRM билдирет.", "Paid. NurCRM will tell you the price.", "Ücretli. Fiyatı NurCRM bildirir.", "Pullik. Narxni NurCRM xabar qiladi.");
        if (amount is null)
            return Tr.T("Платно. Цену покажет Маркетплейс.", "Акылуу. Бааны Маркетплейс көрсөтөт.", "Paid. The Marketplace shows the price.", "Ücretli. Fiyatı Marketplace gösterir.", "Pullik. Narxni Marketpleys ko'rsatadi.");
        return Tr.T($"+{amount} к абонентской плате.", $"+{amount} абоненттик төлөмгө.", $"+{amount} added to the subscription fee.", $"+{amount} abonelik ücretine eklenir.", $"+{amount} abonent to'loviga qo'shiladi.");
    }

    public static string LockedTitle(PaidTool tool)
    {
        var name = PaidTools.Name(tool);
        return Tr.T($"«{name}» нужно подключить", $"«{name}» туташтыруу керек", $"“{name}” needs to be connected", $"«{name}» bağlanmalı", $"«{name}» ni ulash kerak");
    }

    public static string LockedBody(PaidTool tool)
    {
        var plan = ScalesGate.PlanLabel();
        var line = Tr.T($"На тарифе «{plan}» это платная функция; на «Стандарте» она входит в тариф.", $"«{plan}» тарифинде бул акы төлөнүүчү функция; «Стандарт» тарифине кирет.",
            $"On the “{plan}” plan this is a paid feature; it is included in “Standard”.", $"«{plan}» tarifesinde bu ücretli bir özelliktir; «Standart» tarifesine dahildir.", $"«{plan}» tarifida bu pullik funksiya; «Standart» tarifiga kiradi.");
        return PaidTools.Benefit(tool) + "\n\n" + line;
    }

    /// <summary>2026-12-12: вошедший вправе подключать модули — владелец или администратор (как в Маркетплейсе); кассир — нет.</summary>
    public static bool MayConnect() => EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    /// <summary>Готовый текст обращения «хочу подключить» (5 языков).</summary>
    public static string SupportText(PaidTool tool) => SupportTextFor(PaidTools.Name(tool));

    /// <summary>2026-12-13: то же обращение по названию возможности (экран «Ваш тариф «Старт»» — строки без своего инструмента).</summary>
    public static string SupportTextFor(string name)
    {
        return Tr.T($"Хочу подключить «{name}». Подскажите цену и как оплатить.", $"«{name}» туташтыргым келет. Баасын жана кантип төлөөнү айтыңыз.",
            $"I would like to connect “{name}”. Please tell me the price and how to pay.", $"«{name}» bağlamak istiyorum. Fiyatı ve nasıl ödeneceğini söyleyin.", $"«{name}» ni ulamoqchiman. Narxi va qanday to'lashni ayting.");
    }

    private static bool ShowLockedWindow(Window? owner, PaidTool tool)
    {
        var window = new PaidToolLockedWindow(tool);
        PosDialogHost.Show(window, owner);
        if (window.SupportChosen) // 2026-12-12 (аудит 12.12): плитки нет — обращение в поддержку с готовым текстом
            _ = SupportRequestWindow.ShowAsync(owner, PaidTools.Name(tool), SupportText(tool));
        return window.ConnectChosen;
    }

    /// <summary>«Подключить»: Маркетплейс на вкладке «Функции» сразу на плитке (в программе владельца — разделом).</summary>
    public static void ConnectInMarketplace(string tileId)
    {
        try
        {
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.Windows.OfType<OwnerShellWindow>().FirstOrDefault() is { } shell)
                shell.OpenMarketplaceItem(tileId);
            else
                MarketplaceWindow.Open(null).ShowItem(tileId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Платный инструмент: Маркетплейс не открылся: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Добавить замок к подписи (и убрать). Подпись берётся как есть; если замок уже стоит — второй не ставится.</summary>
    public static string WithLock(string text, bool locked)
    {
        var plain = text.StartsWith(LockMark + " ", StringComparison.Ordinal) ? text[(LockMark.Length + 1)..] : text;
        return locked ? LockMark + " " + plain : plain;
    }
}
