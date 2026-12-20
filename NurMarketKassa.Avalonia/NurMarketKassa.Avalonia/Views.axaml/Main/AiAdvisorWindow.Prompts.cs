using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (ИИ-советник, первая волна, по образцу Postie): каталог готовых запросов по разделам на пустом экране, кнопки «Почему так?» и «Дальше» под ответом.
/// Всё здесь только ставит текст в поле ввода или открывает уже существующие инструменты — само ничего не отправляет и не меняет.</summary>
public sealed partial class AiAdvisorWindow
{
    /// <summary>Текст «Почему так» ответа — сохраняется в разговоре вместе с репликой.</summary>
    private readonly ConditionalWeakTable<SelectableTextBlock, string> _why = new();

    /// <summary>Поставить запрос в поле ввода: курсор в конце, отправляет владелец.</summary>
    private void InsertPrompt(string text)
    {
        if (_busy)
            return; // советник отвечает — набранное не трогаем
        _input.Text = text;
        _input.CaretIndex = text.Length;
        _input.Focus();
    }

    private static bool PromptPermission(string permission)
    {
        try
        {
            // как CurrentAccess(): без службы прав (предпросмотр) — не скрываем
            return App.AppHost?.Services.GetService<IPermissionService>()?.HasPermission(permission) ?? true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private Control? BuildPromptCatalog()
    {
        var prompts = AdvisorPromptCatalog.For(PromptPermission, Cap);
        var categories = AdvisorPromptCatalog.Categories.Where(c => prompts.Any(p => p.CategoryId == c.Id)).ToList();
        if (categories.Count == 0)
            return null;
        var panel = new StackPanel { Name = "AdvisorPromptCatalog", Spacing = 6, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        var caption = new ThemedText("NurFontCaption")
        {
            Text = T("Готовые запросы — встанут в поле, отправите сами", "Даяр суроолор — талаага коюлат, өзүңүз жөнөтөсүз", "Ready prompts — they go into the box, you send them",
                "Hazır istekler — kutuya yazılır, siz gönderirsiniz", "Tayyor so'rovlar — maydonga yoziladi, o'zingiz yuborasiz"),
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };
        Use(caption, TextBlock.ForegroundProperty, "BrushTextSoft");
        panel.Children.Add(caption);
        var tabs = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 800 };
        var list = new StackPanel { Name = "AdvisorPromptList", Spacing = 4, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
        string? open = null;
        void Paint()
        {
            tabs.Children.Clear();
            foreach (var category in categories)
            {
                var id = category.Id;
                var chip = UiKit.Chip(this, $"{category.Icon} {category.Title}", open == id);
                chip.Name = "AdvisorPromptTab_" + id;
                chip.Margin = new Thickness(0, 0, 8, 6);
                Avalonia.Automation.AutomationProperties.SetName(chip, category.Title);
                chip.Click += (_, _) =>
                {
                    open = open == id ? null : id; // повторное нажатие сворачивает
                    Paint();
                };
                tabs.Children.Add(chip);
            }
            list.Children.Clear();
            list.IsVisible = open is not null;
            foreach (var prompt in prompts.Where(p => p.CategoryId == open))
            {
                var p = prompt;
                var button = MorningReportCard.SmallButton(p.Short, p.Short);
                button.Content = new TextBlock { Text = p.Short, TextWrapping = TextWrapping.Wrap, FontSize = 13.5 };
                button.Name = "AdvisorPrompt_" + p.Id;
                button.MinHeight = 40;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                ToolTip.SetTip(button, p.Full);
                button.Click += async (_, _) => await UsePromptAsync(p).ConfigureAwait(true);
                list.Children.Add(button);
            }
        }
        Paint();
        panel.Children.Add(tabs);
        panel.Children.Add(list);
        return panel;
    }

    private async Task UsePromptAsync(AdvisorPrompt prompt)
    {
        try
        {
            switch (prompt.Tool)
            {
                case AdvisorPromptCatalog.ToolInvoicePhoto:
                    await PickPhotoAsync().ConfigureAwait(true);
                    break;
                case AdvisorPromptCatalog.ToolSupplierOrder:
                    await AddSupplierOrderDraftAsync().ConfigureAwait(true);
                    break;
                case AdvisorPromptCatalog.ToolBankStatement:
                    // раздел встроен в окно владельца: родитель диалога — окно, в котором он показан (как «Сверка выписки…» в «Прибыли и деньгах»)
                    if (TopLevel.GetTopLevel(this) is Window owner)
                        await new Views.Dialogs.BankReconcileWindow().ShowDialog(owner).ConfigureAwait(true);
                    break;
                default:
                    InsertPrompt(prompt.Full);
                    break;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ИИ-советник: готовый запрос «{prompt.Id}» не сработал ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            AddBubble(T("Не получилось: ", "Болбой калды: ", "Failed: ", "Olmadı: ", "Bo'lmadi: ") + FriendlyErrorText(ex.Message), fromOwner: false);
        }
    }

    /// <summary>Строка под этапами ответа: что советник смотрит сейчас.</summary>
    private static void SetStageDetail(SelectableTextBlock body, string text)
    {
        if (body.Parent is Panel content && content.Children.OfType<TextBlock>().FirstOrDefault(t => t.Tag as string == "stage-detail") is { } line)
        {
            line.Text = text;
            line.IsVisible = text.Length > 0;
        }
    }

    /// <summary>Под ответом: «Почему так?» (по нажатию показывает пункты, повторное — прячет) и «→ Дальше», которое только ставит текст в поле.</summary>
    private void AddShapeExtras(SelectableTextBlock body, IReadOnlyList<string> why, string? next)
    {
        if (why.Count > 0)
            AddWhy(body, string.Join("\n", why.Select(w => "• " + w)));
        // «Дальше» — кнопка-предложение: скрывается тумблером «Готовые вопросы и кнопки под ответами».
        if (string.IsNullOrWhiteSpace(next) || !Cap("pro.hints") || body.Parent is not StackPanel content)
            return;
        var button = MorningReportCard.SmallButton("→ " + next, next);
        button.Name = "AdvisorNextStep";
        button.Content = new TextBlock { Text = "→ " + next, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 0, 4);
        ToolTip.SetTip(button, T("Поставить в поле — отправите сами", "Талаага коюу — өзүңүз жөнөтөсүз", "Put into the box — you send it", "Kutuya yaz — siz gönderirsiniz",
            "Maydonga yozish — o'zingiz yuborasiz"));
        button.Click += (_, _) => InsertPrompt(next);
        content.Children.Add(button);
    }

    private void AddWhy(SelectableTextBlock body, string why)
    {
        if (body.Parent is not StackPanel content)
            return;
        _why.AddOrUpdate(body, why);
        var button = MorningReportCard.SmallButton(T("Почему так?", "Эмне үчүн мындай?", "Why so?", "Neden böyle?", "Nega shunday?"),
            T("Почему так", "Эмне үчүн мындай", "Why so", "Neden böyle", "Nega shunday"));
        button.Name = "AdvisorWhy";
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 2, 0, 2);
        var text = new SelectableTextBlock { Name = "AdvisorWhyText", Text = why, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, LineHeight = 20, IsVisible = false };
        Use(text, TextBlock.ForegroundProperty, "BrushText");
        button.Click += (_, _) => text.IsVisible = !text.IsVisible;
        content.Children.Add(button);
        content.Children.Add(text);
    }

    /// <summary>Что копировать: ответ вместе с «Почему так», даже если пункты не раскрыты.</summary>
    private string CopyText(SelectableTextBlock body) =>
        _why.TryGetValue(body, out var why) ? body.Text + "\n\n" + T("Почему так:", "Эмне үчүн мындай:", "Why so:", "Neden böyle:", "Nega shunday:") + "\n" + why : body.Text ?? "";
}
