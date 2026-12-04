using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (1.18.2, задача 7): «Сообщить об ошибке / предложить функцию». Окно только готовит текст (версия, сфера, описание), показывает его целиком
/// и открывает WhatsApp поддержки или копирует в буфер — отправляет человек сам. Журнал, снимки, компания и чеки не прикладываются
/// (для этого есть «Написать в поддержку»).</summary>
public sealed class FeedbackWindow : Window
{
    private readonly TextBox _description;
    private readonly RadioButton _problem;
    private readonly RadioButton _idea;
    private readonly TextBlock _preview = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _error;

    // Подмены для тестов: без настоящего WhatsApp и буфера обмена.
    public Func<string, bool>? OpenOverride { get; set; }
    public Func<string, Task>? CopyOverride { get; set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string EntryText() => T("Сообщить об ошибке / предложить функцию", "Ката жөнүндө билдирүү / функция сунуштоо",
        "Report a problem / suggest a feature", "Hata bildir / özellik öner", "Xato haqida xabar / funksiya taklif qilish");

    public FeedbackWindow(FeedbackKind kind = FeedbackKind.Problem)
    {
        Title = T("Ошибка или предложение", "Ката же сунуш", "Problem or suggestion", "Hata veya öneri", "Xato yoki taklif");
        SectionCards.AsModal(this, 640);

        _problem = Segment("FeedbackProblem", T("Ошибка", "Ката", "Problem", "Hata", "Xato"), kind == FeedbackKind.Problem);
        _idea = Segment("FeedbackIdea", T("Предложение", "Сунуш", "Suggestion", "Öneri", "Taklif"), kind == FeedbackKind.Idea);
        var kinds = new WrapPanel { Orientation = Orientation.Horizontal, Children = { _problem, _idea } };

        _description = SectionCards.Field(new TextBox
        {
            Name = "FeedbackDescription", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96, MaxHeight = 160, MaxLength = FeedbackText.MaxDescription,
            VerticalContentAlignment = VerticalAlignment.Top,
        });
        _description.Padding = new Thickness(12, 10); // первая строка не прижата к рамке
        Avalonia.Automation.AutomationProperties.SetName(_description, T("Описание", "Сүрөттөмө", "Description", "Açıklama", "Tavsif"));
        _description.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                Refresh();
        };

        var privacy = Soft(T("Не пишите имена и телефоны покупателей и пароли. Телефоны, почту, номера карт и ключи программа закроет сама.",
            "Кардарлардын аттарын, телефондорун жана сырсөздөрдү жазбаңыз. Телефон, почта, карта номерлери жана ачкычтарды программа өзү жабат.",
            "Do not write customer names, phones or passwords. Phones, e-mails, card numbers and keys are masked by the program.",
            "Müşteri adlarını, telefonlarını ve şifreleri yazmayın. Telefonları, e-postaları, kart numaralarını ve anahtarları program gizler.",
            "Xaridorlarning ismi, telefoni va parollarni yozmang. Telefon, pochta, karta raqamlari va kalitlarni dastur o'zi yopadi."));

        var previewTitle = Soft(T("Вот весь текст — больше ничего не прикладывается:", "Бүт текст ушул — башка эч нерсе тиркелбейт:",
            "This is the whole text — nothing else is attached:", "Metnin tamamı bu — başka hiçbir şey eklenmez:", "Matnning hammasi shu — boshqa hech narsa ilova qilinmaydi:"));
        _preview.Name = "FeedbackPreview";
        _preview.Bind(TextBlock.ForegroundProperty, _preview.GetResourceObservable("BrushText"));
        var previewCard = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10), BorderThickness = new Thickness(1), Child = _preview };
        previewCard.Bind(Border.BackgroundProperty, previewCard.GetResourceObservable("BrushPanelSoft"));
        previewCard.Bind(Border.BorderBrushProperty, previewCard.GetResourceObservable("BrushBorder"));

        _error = SectionCards.ErrorText(this);
        _notice.Name = "FeedbackNotice";
        _notice.Bind(TextBlock.ForegroundProperty, _notice.GetResourceObservable("BrushText"));

        var content = new StackPanel { Spacing = 12, Children = { kinds, _description, privacy, previewTitle, previewCard, _error, _notice } };

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        var copy = SectionCards.Secondary(T("Скопировать", "Көчүрүү", "Copy", "Kopyala", "Nusxalash"));
        copy.Name = "FeedbackCopy";
        copy.Click += async (_, _) => await CopyAsync();
        var send = SectionCards.Primary(T("Открыть WhatsApp", "WhatsApp'ты ачуу", "Open WhatsApp", "WhatsApp'ı aç", "WhatsApp'ni ochish"));
        send.Name = "FeedbackWhatsApp";
        send.Click += (_, _) => OpenWhatsApp();

        var shell = SectionCards.Shell(Title!, T("Программа сама ничего не отправляет — вы отправляете из WhatsApp.", "Программа өзү эч нерсе жөнөтпөйт — сиз WhatsApp'тан жөнөтөсүз.",
            "The program sends nothing by itself — you send it from WhatsApp.", "Program kendiliğinden hiçbir şey göndermez — WhatsApp'tan siz gönderirsiniz.",
            "Dastur o'zi hech narsa yubormaydi — siz WhatsApp'dan yuborasiz."), content, SectionCards.Buttons(close, copy, send));
        shell.InitialFocus = _description;
        Content = shell;
        _problem.IsCheckedChanged += (_, _) => Refresh();
        _idea.IsCheckedChanged += (_, _) => Refresh();
        Refresh();
    }

    private static RadioButton Segment(string name, string text, bool on)
    {
        var radio = new RadioButton { Name = name, Content = text, IsChecked = on, GroupName = "feedback-kind", Margin = new Thickness(0, 0, 8, 0), MinHeight = 44 };
        radio.Classes.Add("modal-seg");
        return radio;
    }

    private static TextBlock Soft(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return t;
    }

    public FeedbackKind Kind => _idea.IsChecked == true ? FeedbackKind.Idea : FeedbackKind.Problem;

    /// <summary>Готовый текст — то же самое, что видно в окне, копируется и подставляется в WhatsApp.</summary>
    public string Message() => FeedbackText.Build(Kind, _description.Text,
        typeof(FeedbackWindow).Assembly.GetName().Version?.ToString(3) ?? "?", MarketSpheres.Profile.Title.Get(), FeedbackText.SystemName());

    private void Refresh()
    {
        _description.Watermark = Kind == FeedbackKind.Idea
            ? T("Что добавить или изменить и зачем?", "Эмнени кошуу же өзгөртүү керек жана эмне үчүн?", "What to add or change, and why?", "Ne eklensin veya değişsin, neden?", "Nimani qo'shish yoki o'zgartirish kerak va nega?")
            : T("Что делали и что пошло не так?", "Эмне кылдыңыз жана эмне туура эмес болду?", "What did you do and what went wrong?", "Ne yaptınız ve ne ters gitti?", "Nima qildingiz va nima noto'g'ri ketdi?");
        _preview.Text = Message();
        SectionCards.ShowError(_error, null);
        _notice.IsVisible = false;
    }

    private bool Ready()
    {
        if (FeedbackText.Clean(_description.Text).Length >= 5)
            return true;
        SectionCards.ShowError(_error, T("Напишите хотя бы одну фразу.", "Жок дегенде бир сүйлөм жазыңыз.", "Write at least a short phrase.", "En az kısa bir cümle yazın.", "Kamida bitta jumla yozing."), _description);
        return false;
    }

    private void ShowNotice(string text)
    {
        _notice.Text = text;
        _notice.IsVisible = true;
    }

    private async Task CopyAsync()
    {
        SectionCards.ShowError(_error, null);
        if (!Ready())
            return;
        try
        {
            if (CopyOverride is { } copy)
                await copy(Message());
            else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(Message());
            else
                throw new InvalidOperationException("clipboard");
            ShowNotice(T("Текст скопирован. Номер поддержки: ", "Текст көчүрүлдү. Колдоонун номери: ", "The text is copied. Support number: ", "Metin kopyalandı. Destek numarası: ", "Matn nusxalandi. Yordam raqami: ")
                       + MarketSphereLock.SupportPhone);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Обратная связь: текст не скопирован ({ex.GetType().Name}).", "INFO");
            SectionCards.ShowError(_error, T("Не удалось скопировать. Выделите и перепишите текст вручную.", "Көчүрүү мүмкүн болгон жок. Текстти кол менен жазып алыңыз.",
                "Could not copy. Rewrite the text by hand.", "Kopyalanamadı. Metni elle yazın.", "Nusxalab bo'lmadi. Matnni qo'lda ko'chiring."));
        }
    }

    private void OpenWhatsApp()
    {
        SectionCards.ShowError(_error, null);
        if (!Ready())
            return;
        var url = FeedbackText.WhatsAppUrl(Message());
        if (OpenOverride is { } open ? open(url) : PlatformLauncher.OpenUrl(url))
            ShowNotice(T("WhatsApp открыт с готовым текстом — нажмите там «Отправить».", "WhatsApp даяр текст менен ачылды — ал жерден «Жөнөтүү» басыңыз.",
                "WhatsApp opened with the text — press “Send” there.", "WhatsApp hazır metinle açıldı — orada «Gönder»e basın.", "WhatsApp tayyor matn bilan ochildi — u yerda «Yuborish»ni bosing."));
        else
            SectionCards.ShowError(_error, T("Не удалось открыть WhatsApp — нажмите «Скопировать» и отправьте текст на номер ", "WhatsApp ачылган жок — «Көчүрүү» басып, текстти бул номерге жөнөтүңүз: ",
                "Could not open WhatsApp — press “Copy” and send the text to ", "WhatsApp açılamadı — «Kopyala»ya basıp metni şu numaraya gönderin: ",
                "WhatsApp ochilmadi — «Nusxalash»ni bosib, matnni shu raqamga yuboring: ") + MarketSphereLock.SupportPhone);
    }
}
