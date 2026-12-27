using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Finance;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (модуль «Касса Плюс», признак finance_transfers): окно «Перевод денег» и «Переводы между кассами» на 1024×600 (ru, ky, uz и сенсорный вид):
/// поля и кнопки не налезают, окно не выше экрана; кассиру «Куда» — только сейф, «Откуда» — его касса; обрыв связи — «Повторить отправку» тем же ключом;
/// «Отменить» в истории — только владельцу/админу. Сервера нет — подставной API.</summary>
[Collection("UiScenarios")]
public sealed class CashTransfersUiTests
{
    public CashTransfersUiTests() => TestHost.Ensure();

    public static IEnumerable<object[]> Langs() => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private sealed class StubApi : ICashTransfersApi
    {
        public readonly List<(CashTransferRequest Req, string Key)> Sent = new();
        public Queue<Func<CashTransferResult>> Answers { get; } = new();

        public Task<IReadOnlyList<CashTransferCashbox>> CashboxesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CashTransferCashbox>>(new[]
        {
            new CashTransferCashbox("cb-1", "Касса филиала номер 1", "pos_main", 12500m),
            new CashTransferCashbox("cb-2", "Касса 2", "pos_branch", 300m),
            new CashTransferCashbox("safe-1", "Сейф", "", 40000m),
        });

        public Task<IReadOnlyList<CashTransferShift>> OpenShiftsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CashTransferShift>>(new[] { new CashTransferShift("sh-1", "cb-1", "Айгуль", 7300m) });

        public Task<CashTransferPage> ListAsync(CashTransferFilter filter, CancellationToken ct = default) => Task.FromResult(new CashTransferPage(new[]
        {
            new CashTransfer("t-1", "cb-1", "Касса филиала номер 1", "safe-1", "Сейф", 5000m, "Инкассация вечером", new DateTime(2026, 12, 25, 20, 15, 0), "Айгуль", false, "", null),
            new CashTransfer("t-2", "safe-1", "Сейф", "cb-2", "Касса 2", 1000m, "Размен", new DateTime(2026, 12, 25, 9, 0, 0), "Владелец", true, "ошибся кассой", null),
        }, false));

        public Task<CashTransferResult> CreateAsync(CashTransferRequest request, string idempotencyKey, CancellationToken ct = default)
        {
            Sent.Add((request, idempotencyKey));
            return Task.FromResult(Answers.Dequeue()());
        }

        public Task VoidAsync(string id, string reason, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static T Named<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void Fits(Window w, string tag)
    {
        OverlapProbe.Find(w).Should().BeEmpty($"поля и кнопки не налезают ({tag})");
        foreach (var b in w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0))
        {
            var p = b.TranslatePoint(default, w)!.Value;
            (p.X + b.Bounds.Width).Should().BeLessThanOrEqualTo(w.Bounds.Width + 0.5, $"«{UiDrive.LabelOf(b)}» не за краем окна ({tag})");
            (p.Y + b.Bounds.Height).Should().BeLessThanOrEqualTo(w.Bounds.Height + 0.5, $"«{UiDrive.LabelOf(b)}» не ниже окна ({tag})");
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public void Owner_transfer_window_fits_1024x600(AppLanguage lang)
    {
        foreach (var theme in new[] { UiTheme.Light, UiTheme.Touch })
        {
            UiShot.Setup(theme, lang);
            var dlg = new CashTransferWindow(new StubApi(), new CashTransferContext(true, null, null, null));
            var tag = $"{lang}/{theme}";
            try
            {
                using (UiShot.Render(dlg)) { }
                UiShot.Settle(10);
                dlg.Bounds.Height.Should().BeLessThanOrEqualTo(600, $"окно помещается на экран 1024×600 ({tag})");
                dlg.Bounds.Width.Should().BeLessThanOrEqualTo(1024);
                Named<ComboBox>(dlg, "TransferFrom").ItemCount.Should().Be(3, tag);
                Named<ComboBox>(dlg, "TransferTo").ItemCount.Should().Be(2, "без кассы «Откуда»");
                Fits(dlg, tag);
            }
            finally
            {
                dlg.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaFact]
    public void Cashier_only_from_own_shift_to_safe_and_retry_uses_same_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new StubApi();
        api.Answers.Enqueue(() => throw new System.Net.Http.HttpRequestException("обрыв"));
        api.Answers.Enqueue(() => new CashTransferResult(null, true));
        var dlg = new CashTransferWindow(api, new CashTransferContext(false, "sh-1", "cb-1", "Касса филиала номер 1"), () => "key-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (UiShot.Render(dlg)) { }
            UiShot.Settle(10);
            var from = Named<ComboBox>(dlg, "TransferFrom");
            from.IsEnabled.Should().BeFalse("кассир — только из своей смены");
            from.ItemCount.Should().Be(1);
            var to = Named<ComboBox>(dlg, "TransferTo");
            to.ItemCount.Should().Be(1, "кассиру — только сейф");
            to.SelectedIndex.Should().Be(0);
            UiDrive.AllText(dlg).Should().Contain("7\u00A0300,00", "остаток смены — expected_cash сервера");

            Named<TextBox>(dlg, "TransferAmount").Text = "5000";
            UiShot.Settle(4);
            var send = Named<Button>(dlg, "TransferSend");
            send.IsEnabled.Should().BeTrue();
            UiDrive.Click(dlg, send);
            UiShot.Settle(8);
            send.Content.Should().Be(CashTransferText.SendAgain, "ответа нет — повтор тем же запросом");
            Named<TextBox>(dlg, "TransferAmount").IsEnabled.Should().BeFalse("поля заморожены до ответа");

            UiDrive.Click(dlg, send);
            UiShot.Settle(8);
            api.Sent.Should().HaveCount(2);
            api.Sent[1].Key.Should().Be(api.Sent[0].Key, "тот же ключ — второго перевода не будет");
            api.Sent[0].Req.FromShift.Should().Be("sh-1");
            api.Sent[0].Req.ToCashbox.Should().Be("safe-1");
            dlg.Result!.Replayed.Should().BeTrue();
            UiDrive.AllText(dlg).Should().Contain("уже проведён");
            send.IsEnabled.Should().BeFalse("после успеха повторно не отправить");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-26 (аудит кассы, п.3): ответа не было, окно закрыли — новое окно предлагает «Повторить тот же перевод» тем же ключом и тем же запросом.</summary>
    [AvaloniaFact]
    public void Unfinished_transfer_after_reopen_repeats_with_same_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new StubApi();
        api.Answers.Enqueue(() => throw new System.Net.Http.HttpRequestException("обрыв"));
        api.Answers.Enqueue(() => new CashTransferResult(null, true));
        var ctx = new CashTransferContext(false, "sh-1", "cb-1", "Касса филиала номер 1");
        var first = new CashTransferWindow(api, ctx, () => "key-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (UiShot.Render(first)) { }
            UiShot.Settle(10);
            Named<TextBox>(first, "TransferAmount").Text = "5000";
            UiShot.Settle(4);
            UiDrive.Click(first, Named<Button>(first, "TransferSend"));
            UiShot.Settle(8);
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }

        var second = new CashTransferWindow(api, ctx, () => "key-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (UiShot.Render(second)) { }
            UiShot.Settle(10);
            var send = Named<Button>(second, "TransferSend");
            send.Content.Should().Be(CashTransferText.RepeatSame);
            Named<TextBox>(second, "TransferAmount").IsEnabled.Should().BeFalse("тот же перевод — поля не меняются");
            Fits(second, "повтор");
            UiDrive.Click(second, send);
            UiShot.Settle(8);
            api.Sent.Should().HaveCount(2);
            api.Sent[1].Key.Should().Be(api.Sent[0].Key, "новое окно — тот же ключ, второго перевода не будет");
            api.Sent[1].Req.Amount.Should().Be(5000m);
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }

        var third = new CashTransferWindow(api, ctx);
        try
        {
            using (UiShot.Render(third)) { }
            UiShot.Settle(6);
            Named<Button>(third, "TransferSend").Content.Should().Be(CashTransferText.Send, "после успеха незавершённого перевода нет");
        }
        finally
        {
            third.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-28 (аудит денег/остатков, п. 3): ответа не было, касса упала/перезапущена (память окна пуста) — новое окно берёт незавершённый перевод из файла
    /// и повторяет его ТЕМ ЖЕ ключом; ответ сервера очищает файл.</summary>
    [AvaloniaFact]
    public void Unfinished_transfer_survives_restart_and_repeats_with_same_key()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var api = new StubApi();
        api.Answers.Enqueue(() => throw new System.Net.Http.HttpRequestException("обрыв"));
        api.Answers.Enqueue(() => new CashTransferResult(null, true));
        var ctx = new CashTransferContext(false, "sh-1", "cb-1", "Касса филиала номер 1");
        var memory = typeof(CashTransferWindow).GetField("s_unfinished", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var first = new CashTransferWindow(api, ctx, () => "key-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (UiShot.Render(first)) { }
            UiShot.Settle(10);
            Named<TextBox>(first, "TransferAmount").Text = "4200";
            UiShot.Settle(4);
            UiDrive.Click(first, Named<Button>(first, "TransferSend"));
            UiShot.Settle(8);
        }
        finally
        {
            first.Close();
            UiShot.Pump();
        }

        memory.SetValue(null, null); // «перезапуск»: в памяти незавершённого перевода больше нет
        CashTransferUnfinishedStore.TryLoad(PosApp.CurrentUserId).Should().NotBeNull("перевод без ответа сохранён в файле");

        var second = new CashTransferWindow(api, ctx, () => "key-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (UiShot.Render(second)) { }
            UiShot.Settle(10);
            var send = Named<Button>(second, "TransferSend");
            send.Content.Should().Be(CashTransferText.RepeatSame);
            Named<TextBox>(second, "TransferAmount").IsEnabled.Should().BeFalse();
            UiDrive.Click(second, send);
            UiShot.Settle(8);
            api.Sent.Should().HaveCount(2);
            api.Sent[1].Key.Should().Be(api.Sent[0].Key, "после перезапуска — тот же ключ, второго перевода не будет");
            api.Sent[1].Req.Amount.Should().Be(4200m);
            api.Sent[1].Req.ToCashbox.Should().Be("safe-1");
        }
        finally
        {
            second.Close();
            UiShot.Pump();
        }

        CashTransferUnfinishedStore.TryLoad(PosApp.CurrentUserId).Should().BeNull("сервер ответил — файл очищен");
        memory.SetValue(null, null);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public void History_fits_and_void_only_for_owner(AppLanguage lang)
    {
        CashTransferFeature.ForTests = true;
        try
        {
            foreach (var owner in new[] { true, false })
            {
                UiShot.Setup(UiTheme.Light, lang);
                var w = new CashTransfersWindow(new StubApi(), owner);
                var tag = $"{lang}/{(owner ? "владелец" : "кассир")}";
                try
                {
                    using (UiShot.Render(w, new UiSize(1024, 600))) { }
                    UiShot.Settle(12);
                    w.GetVisualDescendants().OfType<Border>().Count(b => Equals(b.Tag, "transfer-row")).Should().Be(2, tag);
                    var voids = w.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, "transfer-void")).ToList();
                    voids.Should().HaveCount(owner ? 1 : 0, "«Отменить» — владельцу/админу и только у неотменённого");
                    Fits(w, tag);
                    // 2026-12-26 (аудит владельца, пп. 4–5): единый ряд периодов, итог за период (decimal), Excel через общую кнопку оболочки.
                    foreach (var key in new[] { "today", OwnerPeriodPresets.Yesterday, "week", "month", OwnerPeriodPresets.Quarter })
                        Named<Button>(w, "TransfersPeriod_" + key).IsEffectivelyVisible.Should().BeTrue(tag + " " + key);
                    var total = Named<TextBlock>(w, "TransfersTotal");
                    total.IsEffectivelyVisible.Should().BeTrue(tag);
                    total.Text.Should().Contain(MoneyText.Amount(5000m)).And.Contain(MoneyText.Amount(1000m), "проведённые и отменённые — отдельно " + tag);
                    var table = w.BuildExportTable()!;
                    table.Rows.Should().HaveCount(2);
                    table.Rows[0][3].Should().Be(5000m);
                    table.Rows[1][3].Should().BeNull("отменённый — не в «Переведено»");
                    table.Rows[1][4].Should().Be(1000m);
                    if (owner)
                    {
                        UiDrive.Click(w, voids[0]);
                        UiShot.Settle(6);
                        Named<Border>(w, "TransfersVoidPanel").IsEffectivelyVisible.Should().BeTrue();
                        Fits(w, tag + "/отмена");
                    }
                }
                finally
                {
                    w.Close();
                    UiShot.Pump();
                }
            }
        }
        finally
        {
            CashTransferFeature.ForTests = null;
        }
    }
}
