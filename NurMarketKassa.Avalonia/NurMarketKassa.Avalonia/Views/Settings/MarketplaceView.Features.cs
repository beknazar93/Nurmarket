using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

// 2026-11-26 (просьба владельца: бот, бот-продавец, ЭСФ, онлайн-ККМ, рассылки, 1С, «заполним базу», QR, электронный чек, сканер на складе — карточки Маркетплейса):
// действие карточки. «Экспорт в 1С» и «Загрузим вашу базу» открывают своё окно; остальным показываем «Где найти» (шаги из описания страницы).
// Часть класса MarketplaceView; сами карточки собирает MarketplaceFeatureCards.
public partial class MarketplaceView
{
    private void OpenLocalFeature(string id, Window? owner)
    {
        if (MarketplaceToolCards.IsTool(id)) // 2026-12-11: плитки бывших «Доп. функций» — открывают своё окно
        {
            MarketplaceToolCards.Open(id, owner);
            return;
        }
        if (!MarketplaceFeatureCards.IsFeature(id))
            return;
        if (id == MarketplaceFeatureCards.OneCExport && OperationsSettingsView.CanOneCExport())
        {
            OneCExportWindow.Open(owner);
            return;
        }
        if (id == MarketplaceFeatureCards.FillBase)
        {
            FillBaseRequestWindow.Open(owner);
            return;
        }
        // 2026-12-17: «Отчёт по ТМЗ» — окно только в программе владельца (или в кассе с разделами владельца); иначе — «Где найти».
        if (id == MarketplaceFeatureCards.StockTurnover && (NurMarketKassa.Services.AppMode.IsOwner || NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa))
        {
            StockTurnoverWindow.Open(owner);
            return;
        }
        // 2026-12-18: «ИИ-контроль кассы» — окно «Контроль кассы» в программе владельца (без модуля окно само объяснит, что нужно подключить).
        if (id == MarketplaceFeatureCards.AiCashControl && (NurMarketKassa.Services.AppMode.IsOwner || NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa))
        {
            CashControlWindow.Open(owner);
            return;
        }
        // 2026-12-19: «ИИ-закупщик» — окно закупщика в программе владельца (без модуля окно само объяснит, что нужно подключить).
        if (id == MarketplaceFeatureCards.AiProcurement && (NurMarketKassa.Services.AppMode.IsOwner || NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa))
        {
            ProcurementWindow.Open(owner);
            return;
        }
        // 2026-12-20 («Мясной отдел»): «Открыть» — редактор наборов (касса и программа владельца); без подключённого модуля — «Где найти».
        if (id == MarketplaceFeatureCards.MeatCounter && NurMarketKassa.Services.MeatCounterFeature.IsAvailable)
        {
            // 2026-12-20 (ТЗ владельца, раздел 6): в программе владельца и в кассе с разделами владельца «Открыть» — окно «Мясной отдел» (отчёт, туши с прибылью; вкладка «Наборы» ведёт в редактор наборов)
            if (NurMarketKassa.Services.AppMode.IsOwner || NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa)
            {
                MeatCounterWindow.Open(owner);
                return;
            }
            MeatSetsEditorDialog.OpenAsync(owner).FireAndForget("Мясной отдел: редактор наборов из Маркетплейса");
            return;
        }
        var (title, body) = MarketplaceFeatureCards.OpenInfo(id);
        PosAlertDialog.Show(owner, title, body, PosAlertKind.Info);
    }
}
