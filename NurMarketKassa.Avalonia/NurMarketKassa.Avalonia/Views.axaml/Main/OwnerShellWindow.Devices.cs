using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services.Devices;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 1: «состояние касс на главной»): плитка «Кассы» в «Сводке» — сколько касс на связи из всех
/// и у скольких версия ниже самой новой среди касс того же типа (2026-12-26, аудит владельца: раньше — ниже версии программы владельца). Данные — те же, что в разделе «Кассы магазина» (<see cref="ShopDevicesApi"/>, GET company/devices/);
/// обновляется вместе со «Сводкой», но не чаще раза в минуту. 404 (сервер не умеет) и 403 (нет прав) — плитки нет до перезапуска;
/// сбой связи — плитка с прежними цифрами остаётся, а если цифр ещё не было — не показывается. Нажатие на плитку — раздел «Кассы магазина».</summary>
public partial class OwnerShellWindow
{
    private DateTime _devicesCardAt = DateTime.MinValue;
    private bool _devicesCardLoading;
    private bool _devicesCardOff;
    private bool _devicesCardHooked;
    // 2026-12-26 (аудит владельца, п. 9): цифры плитки для строки в «Требует внимания» на узкой «Сводке» (плитка там уходит вниз).
    private int _devicesTotal;
    private int _devicesOnline;
    private int _devicesOutdated;
    private bool _devicesNarrow;

    private async Task RefreshDevicesCardAsync(bool force = false)
    {
        HookDevicesCard();
        if (_devicesCardOff || SectionVisibility.IsHidden("devices") || !HasPermissionSafe(PosPermissions.ViewSettings))
        {
            DevicesCard.IsVisible = false;
            return;
        }
        if (_devicesCardLoading || (!force && DateTime.UtcNow - _devicesCardAt < TimeSpan.FromSeconds(60)))
            return;
        _devicesCardLoading = true;
        try
        {
            if (App.AppHost?.Services.GetService<NurMarketApiClient>() is not { } api)
                return;
            var result = await ShopDevicesApi.LoadAsync(api, _cts.Token).ConfigureAwait(true);
            if (result.Status == ShopDevicesStatus.Ok)
                _devicesCardAt = DateTime.UtcNow;
            RenderDevicesCard(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: плитка «Кассы» не обновлена ({ex.Message}).", "WARNING");
        }
        finally
        {
            _devicesCardLoading = false;
        }
    }

    private void HookDevicesCard()
    {
        if (_devicesCardHooked)
            return;
        _devicesCardHooked = true;
        // Вся плитка — переход в раздел (как у «Долгов»: карточка или «Подробно»).
        DevicesCard.Tapped += (_, e) =>
        {
            e.Handled = true;
            OpenDevicesSection();
        };
        // 2026-12-26 (аудит владельца, п. 9): «Сводка» сложилась в столбик или развернулась — строка касс в «Требует внимания» появляется/исчезает.
        // NarrowStack подписан раньше (конструктор), поэтому число колонок здесь уже новое.
        OverviewScroll.SizeChanged += (_, _) =>
        {
            var narrow = DevicesCardStacked;
            if (narrow == _devicesNarrow)
                return;
            _devicesNarrow = narrow;
            if (_devicesTotal > 0)
                RenderAttention();
        };
        _devicesNarrow = DevicesCardStacked;
    }

    /// <summary>2026-12-26: плитка «Кассы» под графиком (узкая «Сводка», NarrowStack сложил второй ряд в одну колонку).</summary>
    private bool DevicesCardStacked => OverviewRow2.ColumnDefinitions.Count <= 1;

    /// <summary>2026-12-26 (аудит владельца, п. 9): строка «Требует внимания» о кассах — только на узкой «Сводке», где плитку не видно без прокрутки,
    /// и только при проблеме (старые версии или ни одной на связи). На широкой плитка видна сама — не дублируем.</summary>
    private Control? DevicesAttentionRow()
    {
        if (_devicesTotal == 0 || !DevicesCard.IsVisible || !DevicesCardStacked || (_devicesOutdated == 0 && _devicesOnline > 0))
            return null;
        var title = _devicesOnline == 0
            ? T5("Ни одна касса не на связи", "Бир да касса байланышта эмес", "No till is online", "Hiçbir kasa bağlı değil", "Birorta kassa aloqada emas")
            : T5($"Кассы со старой версией: {MoneyText.Count(_devicesOutdated)}", $"Эски версиядагы кассалар: {MoneyText.Count(_devicesOutdated)}",
                $"Tills on an old version: {MoneyText.Count(_devicesOutdated)}", $"Eski sürümdeki kasalar: {MoneyText.Count(_devicesOutdated)}",
                $"Eski versiyadagi kassalar: {MoneyText.Count(_devicesOutdated)}");
        var on = MoneyText.Count(_devicesOnline);
        var all = MoneyText.Count(_devicesTotal);
        var sub = T5($"На связи: {on} из {all}", $"Байланышта: {all} ичинен {on}", $"Online: {on} of {all}", $"Bağlı: {all} kasadan {on}", $"Aloqada: {all} tadan {on}");
        return AttentionRow(_devicesOnline == 0, title, sub, T5("Кассы", "Кассалар", "Tills", "Kasalar", "Kassalar"), "devices", OpenDevicesSection);
    }

    private void OpenDevicesSection()
    {
        if (Authorize(PosPermissions.ViewSettings))
            OpenSection("devices", () => new ShopDevicesWindow());
    }

    /// <summary>Нарисовать плитку по ответу сервера. Публичный — для проверок.</summary>
    /// <param name="serverNow">2026-12-26: «сейчас» по часам сервера (для проверок); по умолчанию — ServerClock.</param>
    public void RenderDevicesCard(ShopDevicesResult result, DateTimeOffset? serverNow = null)
    {
        if (result.Status is ShopDevicesStatus.Unsupported or ShopDevicesStatus.Forbidden)
        {
            _devicesCardOff = true;
            DevicesCard.IsVisible = false;
            if (_devicesTotal > 0)
            {
                _devicesTotal = 0; // 2026-12-26: плитки нет — и строки касс в «Требует внимания» тоже
                RenderAttention();
            }
            return;
        }
        if (result.Status != ShopDevicesStatus.Ok)
        {
            // Сбой связи: уже показанные цифры не трогаем, пустую плитку не показываем.
            if (DevicesHost.Children.Count == 0)
                DevicesCard.IsVisible = false;
            return;
        }

        var devices = result.Devices;
        var online = devices.Count(d => d.Online);
        // 2026-12-26 (аудит владельца, п. 1): «старая версия» — ниже самой новой среди касс того же типа, бывших на связи за 7 дней
        // (по часам сервера), а не ниже версии программы владельца (на тестовом канале владельца все кассы клиента выглядели устаревшими).
        var outdated = ShopDevicesApi.OutdatedKeys(devices, serverNow ?? ServerClock.Correct(DateTimeOffset.UtcNow)).Count;
        var attentionChanged = devices.Count != _devicesTotal || online != _devicesOnline || outdated != _devicesOutdated;
        (_devicesTotal, _devicesOnline, _devicesOutdated) = (devices.Count, online, outdated);
        DevicesHost.Children.Clear();

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 2) };
        head.Children.Add(new TextBlock { Text = T5("Кассы", "Кассалар", "Tills", "Kasalar", "Kassalar"), Classes = { "cardTitle" } });
        var linkText = T5("Подробно", "Толугу менен", "Details", "Ayrıntılar", "Batafsil");
        var link = new Button
        {
            Name = "DevicesLink",
            Classes = { "link" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = linkText, VerticalAlignment = VerticalAlignment.Center },
                    ChevronIcon(),
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(link, ShopDevicesWindow.TitleText + ": " + linkText);
        link.Click += (_, e) =>
        {
            e.Handled = true;
            OpenDevicesSection();
        };
        Grid.SetColumn(link, 1);
        head.Children.Add(link);
        DevicesHost.Children.Add(head);

        if (devices.Count == 0)
        {
            DevicesHost.Children.Add(Line(T5("Ни одна касса ещё не выходила на связь. Обновите кассы до последней версии.",
                "Бир да касса азырынча байланышка чыга элек. Кассаларды акыркы версияга жаңыртыңыз.",
                "No till has reported yet. Update the tills to the latest version.",
                "Henüz hiçbir kasa bağlanmadı. Kasaları son sürüme güncelleyin.",
                "Hali birorta kassa aloqaga chiqmadi. Kassalarni oxirgi versiyaga yangilang.")));
        }
        else
        {
            var on = MoneyText.Count(online);
            var all = MoneyText.Count(devices.Count);
            DevicesHost.Children.Add(Line(T5($"На связи: {on} из {all}", $"Байланышта: {all} ичинен {on}", $"Online: {on} of {all}",
                $"Bağlı: {all} kasadan {on}", $"Aloqada: {all} tadan {on}"), bold: true, bad: online == 0)); // красным — только когда на связи ни одной
            if (outdated > 0)
            {
                var n = MoneyText.Count(outdated);
                DevicesHost.Children.Add(Line(T5($"Старая версия: {n} — обновите", $"Эски версия: {n} — жаңыртыңыз", $"Old version: {n} — update",
                    $"Eski sürüm: {n} — güncelleyin", $"Eski versiya: {n} — yangilang"), bad: true));
            }
            else
            {
                DevicesHost.Children.Add(Line(T5("Все на последней версии", "Баары акыркы версияда", "All on the latest version",
                    "Hepsi son sürümde", "Hammasi oxirgi versiyada"), good: true));
            }
        }
        var wasVisible = DevicesCard.IsVisible;
        DevicesCard.IsVisible = true;
        if (attentionChanged || !wasVisible)
            RenderAttention();
    }

    private Control ChevronIcon()
    {
        var path = new Avalonia.Controls.Shapes.Path { Classes = { "btnIcon" }, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        if (this.TryFindResource("ChevronRightIcon", out var data) && data is Geometry geometry)
            path.Data = geometry;
        return path;
    }
}
