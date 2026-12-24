using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// Оформление кассы: тема задаёт весь облик, а не один акцентный цвет.
///
/// 2026-09-23, заново после сноса прежних восьми тем. У старых тем менялись акцент и форма
/// углов, а поверхности оставались почти одинаковыми — переключение было еле заметно. Здесь
/// каждая тема несёт полную палитру: фон окна, панели, поля ввода, границы, цвет текста,
/// плитки каталога и цену, вкладки, — плюс собственную форму (скруглённость кнопок и
/// карточек), размер и начертание шрифта. Поэтому темы отличаются не оттенком кнопки, а всем
/// экраном сразу.
///
/// У каждой темы два варианта — светлый и тёмный: переключатель «Тема» в шапке кассы остаётся
/// на месте и переключает варианты ВНУТРИ выбранной темы.
///
/// Применяется прямой записью в Application.Resources: это единственный слой, который
/// перекрывает и ThemeDictionaries (Light/Dark), и уже загруженные MergedDictionaries, поэтому
/// весь интерфейс (везде DynamicResource) перекрашивается сразу, без правки каждого окна.
/// </summary>
public static class AccentThemeService
{
    public sealed record ThemeOption(string Id, string LabelRu, string LabelKy, string Icon, string DescRu, string DescKy)
    {
        // Английский, турецкий и узбекский (2026-09-26): раньше у этих языков карточки тем были по-русски.
        public string LabelEn { get; init; } = "";
        public string LabelTr { get; init; } = "";
        public string LabelUz { get; init; } = "";
        public string DescEn { get; init; } = "";
        public string DescTr { get; init; } = "";
        public string DescUz { get; init; } = "";

        public string Label => Tr.T(LabelRu, LabelKy, Or(LabelEn, LabelRu), Or(LabelTr, LabelRu), Or(LabelUz, LabelRu));
        public string Description => Tr.T(DescRu, DescKy, Or(DescEn, DescRu), Or(DescTr, DescRu), Or(DescUz, DescRu));

        private static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    /// <summary>Полная палитра одного варианта темы (светлого или тёмного).</summary>
    private sealed record Palette(
        string Window, string WindowAlt, string Panel, string PanelElevated, string PanelSoft,
        string Input, string InputAlt, string Border, string BorderStrong,
        string Text, string TextMuted, string TextSoft,
        string Accent, string AccentStrong, string AccentSoft, string AccentForeground,
        string TileBg, string TileBorder, string Price, string Meta, string Stock,
        string TabBg, string TabBgHover, string TabBgSelected, string TabBorderSelected,
        string Focus, string Money, string SurfaceSubtle,
        string? Header = null, string? HeaderText = null);

    /// <summary>Тема целиком: палитры обоих вариантов, форма, шрифт и раскладка.
    ///
    /// Метрики здесь — это то, чем тема меняет не цвет, а саму компоновку кассы: размер плитки
    /// товара (сколько их помещается на экран), высоту кнопок и полей (насколько удобно
    /// попадать пальцем), кегль названия, цены и остатка, толщину границ. Одна и та же касса
    /// в «Сенсорной» и «Плотной» теме выглядит как две разные программы.</summary>
    private sealed record Skin(
        Palette Light, Palette Dark,
        double ButtonRadius, double CardRadius,
        double FontSize, string? FontFamily = null,
        double TileWidth = 190, double TileHeight = 204, double TilePhotoHeight = 64,
        double TileNameSize = 14, double TilePriceSize = 24, double TileStockSize = 13,
        double ControlHeight = 36, double BorderThickness = 1,
        string? Ornament = null);

    /// <summary>2026-12-24 (аудит кассы №11, п. 3, Д-1/Д-2): кнопка «Оплатить» в телефонной раскладке растёт с темой: высота — на 8 больше высоты элемента темы
    /// (не меньше 52), подпись — кегль темы − 1 (не меньше 13), сумма — кегль темы + 4 (не меньше 18). Обычные темы — 52 / 13 / 18, «Сенсорная» — 60 / 15 / 20.</summary>
    public static (double Height, double Label, double Amount) PayPhoneSizes(double controlHeight, double fontSize) =>
        (Math.Max(52, controlHeight + 8), Math.Max(13, fontSize - 1), Math.Max(18, fontSize + 4));

    private static void ApplyPayPhoneSizes(Application app, double controlHeight, double fontSize)
    {
        var (height, label, amount) = PayPhoneSizes(controlHeight, fontSize);
        app.Resources["NurHeightPayPhone"] = height;
        app.Resources["NurFontPayPhoneLabel"] = label;
        app.Resources["NurFontPayPhoneAmount"] = amount;
    }

    /// <summary>Шрифт с кириллицей и кыргызскими буквами (ң, ө, ү): системный Segoe UI рисует
    /// их не во всех начертаниях, поэтому первым в списке идёт вшитый Noto Sans.</summary>
    private const string KyrgyzSafeFont = "avares://NurMarketKassa.Avalonia/Assets/Fonts#Noto Sans";

    /// <summary>2026-10-22, брендбук NUR CRM (разд. 5): основной шрифт — Montserrat (OFL, вшит в Assets/Fonts: Regular,
    /// SemiBold, Bold; кириллица и ң, ө, ү есть). Заголовки брендбука — TT Firs Neue (коммерческий, не вшит): когда
    /// появится лицензия, шрифт заменяется здесь и в App.axaml (AppFontFamily) — больше нигде. Noto Sans остаётся запасным
    /// (глиф на глиф), Segoe UI — системным.</summary>
    private const string BrandFont = "avares://NurMarketKassa.Avalonia/Assets/Fonts#Montserrat";

    // ------------------------------------------------------------------ базовые палитры
    // Значения совпадают с Themes/AppThemeLight.axaml и AppTheme.axaml — от них темы берут
    // отсчёт через `with`, меняя только то, что делает их собой. Так ни один ключ не забывается.

    private static readonly Palette BaseLight = new(
        Window: "#EFF3F8", WindowAlt: "#FFFFFF", Panel: "#FFFFFF", PanelElevated: "#FFFFFF", PanelSoft: "#E2E8F0",
        Input: "#FFFFFF", InputAlt: "#F1F5F9", Border: "#CBD5E1", BorderStrong: "#94A3B8",
        Text: "#0F172A", TextMuted: "#334155", TextSoft: "#59677C",
        Accent: "#FFB208", AccentStrong: "#E69F00", AccentSoft: "#FFF1DB", AccentForeground: "#191919", // 2026-10-22: брендовый жёлтый (было #F7D617)
        TileBg: "#FFFFFF", TileBorder: "#E2E8F0", Price: "#A16207", Meta: "#5D6774", Stock: "#475569",
        TabBg: "#E2E8F0", TabBgHover: "#CBD5E1", TabBgSelected: "#FFB208", TabBorderSelected: "#E69F00",
        Focus: "#FFB208", Money: "#0F172A", SurfaceSubtle: "#F8FAFC");

    private static readonly Palette BaseDark = new(
        Window: "#1E1E1E", WindowAlt: "#252526", Panel: "#252526", PanelElevated: "#2B2B2C", PanelSoft: "#333333",
        Input: "#252526", InputAlt: "#2D2D2D", Border: "#454545", BorderStrong: "#5A5A5A",
        Text: "#FFFFFF", TextMuted: "#CCCCCC", TextSoft: "#A9A9A9",
        Accent: "#2563EB", AccentStrong: "#1D4ED8", AccentSoft: "#1E3A8A", AccentForeground: "#FFFFFF",
        TileBg: "#2B2B2C", TileBorder: "#454545", Price: "#4FA8E8", Meta: "#A9A9A9", Stock: "#A9B4C2",
        TabBg: "#2D2D30", TabBgHover: "#3A3A3C", TabBgSelected: "#007ACC", TabBorderSelected: "#007ACC",
        Focus: "#007ACC", Money: "#F8FAFC", SurfaceSubtle: "#252526");

    // ------------------------------------------------------------------ сами темы

    private static readonly Dictionary<string, Skin> Skins = new(StringComparer.OrdinalIgnoreCase)
    {
        // Родной вид кассы — то, с чем она ставится: жёлтый акцент в светлом режиме, синий в
        // тёмном, прямые углы.
        // 2026-11-05 (аудит №4, Д4-31/Д4-32): в тёмной «Классической» акцент был синим (#2563EB) и цены синие — касса выглядела «чужой» рядом с программой
        // владельца (там в тёмной жёлтый). Теперь тёмная — тот же жёлтый #FFB208 с тёмным текстом (как у «NurMarket»), цена — цветом текста, выбранная вкладка —
        // жёлтая; белые «инверсные» плашки выбранного убирает CheckoutDialog/MainViewStyles (мягкий акцент + рамка).
        ["classic"] = new(BaseLight,
            BaseDark with
            {
                Accent = "#FFB208", AccentStrong = "#FFC84D", AccentSoft = "#3A2D10", AccentForeground = "#191919",
                Price = "#F5F5F5", TabBgSelected = "#FFB208", TabBorderSelected = "#FFC84D", Focus = "#FFB208",
            },
            ButtonRadius: 0, CardRadius: 0, FontSize: 14),

        // 2026-10-22, брендбук NUR CRM (docs/Брендбук NUR CRM — применение в программах (22.10.2026).md): «NurMarket» —
        // брендовая тема. Golden Light #FFB208 — главное действие и выбранное, Deep Night #191919 — текст и тёмный фон,
        // серая шкала брендбука (#3D3D3D … #EEE) — поверхности и границы. Текст на жёлтом — только #191919 (9,7:1);
        // белый на #FFB208 даёт 1,8:1 — не используется. Рамка фокуса — #191919 (в тёмном — жёлтая). Скругления 12/18
        // (в брендбуке — крупные), главная кнопка диалогов — жёлтая. Цвета ошибки/успеха — функциональные, прежние.
        // (До 22.10: тёмно-синий #0B2A3C и жёлтый #FFD600 по макетам «Coca».)
        ["nurmarket"] = new(
            BaseLight with
            {
                Window = "#F4F4F4", WindowAlt = "#FFFFFF", Panel = "#FFFFFF", PanelElevated = "#FFFFFF",
                PanelSoft = "#EEEEEE", Input = "#FFFFFF", InputAlt = "#F4F4F4",
                Border = "#DDDDDD", BorderStrong = "#AAAAAA",
                Text = "#191919", TextMuted = "#3D3D3D", TextSoft = "#666666",
                Accent = "#FFB208", AccentStrong = "#E69F00", AccentSoft = "#FFF1DB", AccentForeground = "#191919",
                TileBg = "#FFFFFF", TileBorder = "#EEEEEE", Price = "#191919", Meta = "#666666", Stock = "#3D3D3D",
                TabBg = "#EEEEEE", TabBgHover = "#DDDDDD", TabBgSelected = "#FFB208", TabBorderSelected = "#E69F00",
                Focus = "#191919", Money = "#191919", SurfaceSubtle = "#F9F9F9",
            },
            BaseDark with
            {
                Window = "#191919", WindowAlt = "#202020", Panel = "#222222", PanelElevated = "#2A2A2A",
                PanelSoft = "#333333", Input = "#222222", InputAlt = "#2A2A2A",
                Border = "#3D3D3D", BorderStrong = "#666666",
                Text = "#F5F5F5", TextMuted = "#CCCCCC", TextSoft = "#AAAAAA",
                Accent = "#FFB208", AccentStrong = "#FFC84D", AccentSoft = "#3A2D10", AccentForeground = "#191919",
                // Цена — цветом текста (пакет 5, п. 19, 2026-10-21): жёлтый — только у главного действия и выбранного.
                TileBg = "#222222", TileBorder = "#3D3D3D", Price = "#F5F5F5", Meta = "#AAAAAA", Stock = "#CCCCCC",
                TabBg = "#2A2A2A", TabBgHover = "#333333", TabBgSelected = "#FFB208", TabBorderSelected = "#FFC84D",
                Focus = "#FFB208", Money = "#F5F5F5", SurfaceSubtle = "#222222",
            },
            ButtonRadius: 12, CardRadius: 18, FontSize: 14, ControlHeight: 40),

        // Строгий монохром: ни одного цветного пятна, кроме самой кнопки действия. Поверхности
        // холодно-серые, цена чёрная, углы заметно скруглены — вид делового приложения.
        ["graphite"] = new(
            BaseLight with
            {
                Window = "#E8EBEF", WindowAlt = "#F4F6F8", Panel = "#F8F9FB", PanelElevated = "#FFFFFF",
                PanelSoft = "#DDE1E7", Input = "#FFFFFF", InputAlt = "#EDEFF3",
                Border = "#C2C8D0", BorderStrong = "#8A929D",
                Text = "#111827", TextMuted = "#374151", TextSoft = "#5C626E",
                Accent = "#1F2937", AccentStrong = "#111827", AccentSoft = "#DFE3E8", AccentForeground = "#FFFFFF",
                TileBg = "#FFFFFF", TileBorder = "#CDD3DB", Price = "#111827", Meta = "#5E6269", Stock = "#4B5563",
                TabBg = "#DDE1E7", TabBgHover = "#CDD3DB", TabBgSelected = "#1F2937", TabBorderSelected = "#111827",
                Focus = "#1F2937", Money = "#111827", SurfaceSubtle = "#F3F4F6",
            },
            BaseDark with
            {
                Window = "#16181D", WindowAlt = "#1C1F25", Panel = "#1C1F25", PanelElevated = "#22262E",
                PanelSoft = "#2A2F38", Input = "#1C1F25", InputAlt = "#242932",
                Border = "#343A44", BorderStrong = "#4A515D",
                Text = "#F3F4F6", TextMuted = "#D1D5DB", TextSoft = "#9CA3AF",
                Accent = "#E5E7EB", AccentStrong = "#FFFFFF", AccentSoft = "#2A2F38", AccentForeground = "#111827",
                TileBg = "#22262E", TileBorder = "#343A44", Price = "#F3F4F6", Meta = "#9CA3AF", Stock = "#B6BCC6",
                TabBg = "#22262E", TabBgHover = "#2A2F38", TabBgSelected = "#E5E7EB", TabBorderSelected = "#FFFFFF",
                Focus = "#E5E7EB", Money = "#F3F4F6", SurfaceSubtle = "#1C1F25",
            },
            ButtonRadius: 12, CardRadius: 16, FontSize: 14),

        // Тёплая гамма: песочный фон, терракотовый акцент, самые круглые карточки. Экран
        // выглядит мягко — противоположность «Графиту».
        ["sunset"] = new(
            BaseLight with
            {
                Window = "#FBE7D8", WindowAlt = "#FFF6EE", Panel = "#FFF8F2", PanelElevated = "#FFFFFF",
                PanelSoft = "#F6DFCE", Input = "#FFFFFF", InputAlt = "#FDF3EA",
                Border = "#EFCDB2", BorderStrong = "#D89B6C",
                Text = "#4A2A17", TextMuted = "#7A4A2A", TextSoft = "#7F5C40",
                Accent = "#C2410C", AccentStrong = "#9A3412", AccentSoft = "#FFE6D2", AccentForeground = "#FFFFFF",
                TileBg = "#FFFDFB", TileBorder = "#F0CDB0", Price = "#C2410C", Meta = "#795F48", Stock = "#7A4A2A",
                TabBg = "#F6DFCE", TabBgHover = "#EFCDB2", TabBgSelected = "#C2410C", TabBorderSelected = "#9A3412",
                Focus = "#C2410C", Money = "#4A2A17", SurfaceSubtle = "#FFF7F0",
            },
            BaseDark with
            {
                Window = "#241812", WindowAlt = "#2E1F17", Panel = "#2E1F17", PanelElevated = "#38261C",
                PanelSoft = "#422E22", Input = "#2E1F17", InputAlt = "#38261C",
                Border = "#563A2B", BorderStrong = "#7A5238",
                Text = "#FDEBDD", TextMuted = "#E7C7AE", TextSoft = "#BE9578",
                Accent = "#FB923C", AccentStrong = "#EA580C", AccentSoft = "#4A2A17", AccentForeground = "#2A1509",
                TileBg = "#38261C", TileBorder = "#563A2B", Price = "#FDBA74", Meta = "#BE9578", Stock = "#E7C7AE",
                TabBg = "#38261C", TabBgHover = "#422E22", TabBgSelected = "#FB923C", TabBorderSelected = "#EA580C",
                Focus = "#FB923C", Money = "#FDEBDD", SurfaceSubtle = "#2E1F17",
            },
            ButtonRadius: 18, CardRadius: 22, FontSize: 14.5,
            TileWidth: 205, TileHeight: 216, TilePhotoHeight: 72,
            TilePriceSize: 25, ControlHeight: 40),

        // Зелёная, спокойная: холодноватый мятный фон, тёмно-зелёная цена, умеренные углы.
        ["forest"] = new(
            BaseLight with
            {
                Window = "#E3EFE5", WindowAlt = "#F2F8F3", Panel = "#F6FBF7", PanelElevated = "#FFFFFF",
                PanelSoft = "#D8E8DA", Input = "#FFFFFF", InputAlt = "#EFF6F0",
                Border = "#BBD6BE", BorderStrong = "#7FAE85",
                Text = "#14281B", TextMuted = "#2F4F38", TextSoft = "#4E6B56",
                Accent = "#15803D", AccentStrong = "#166534", AccentSoft = "#D6F0DC", AccentForeground = "#FFFFFF",
                TileBg = "#FFFFFF", TileBorder = "#C3DCC7", Price = "#166534", Meta = "#566859", Stock = "#2F4F38",
                TabBg = "#D8E8DA", TabBgHover = "#C3DCC7", TabBgSelected = "#15803D", TabBorderSelected = "#166534",
                Focus = "#15803D", Money = "#14281B", SurfaceSubtle = "#F4F9F5",
            },
            BaseDark with
            {
                Window = "#101A13", WindowAlt = "#16241A", Panel = "#16241A", PanelElevated = "#1C2D21",
                PanelSoft = "#233829", Input = "#16241A", InputAlt = "#1C2D21",
                Border = "#2D4534", BorderStrong = "#456B4F",
                Text = "#E7F5EA", TextMuted = "#C2DEC8", TextSoft = "#8FB198",
                Accent = "#22C55E", AccentStrong = "#16A34A", AccentSoft = "#14331F", AccentForeground = "#08170D",
                TileBg = "#1C2D21", TileBorder = "#2D4534", Price = "#6EE7A0", Meta = "#8FB198", Stock = "#C2DEC8",
                TabBg = "#1C2D21", TabBgHover = "#233829", TabBgSelected = "#22C55E", TabBorderSelected = "#16A34A",
                Focus = "#22C55E", Money = "#E7F5EA", SurfaceSubtle = "#16241A",
            },
            ButtonRadius: 10, CardRadius: 14, FontSize: 14),

        // Для яркого солнца и слабого зрения: только чёрное, белое и жёлтое, границы вдвое
        // толще (BorderStrong идёт и в обычные границы), шрифт крупнее, углы прямые.
        ["contrast"] = new(
            BaseLight with
            {
                Window = "#FFFFFF", WindowAlt = "#FFFFFF", Panel = "#FFFFFF", PanelElevated = "#FFFFFF",
                PanelSoft = "#E8E8E8", Input = "#FFFFFF", InputAlt = "#F2F2F2",
                Border = "#000000", BorderStrong = "#000000",
                Text = "#000000", TextMuted = "#1A1A1A", TextSoft = "#3D3D3D",
                Accent = "#FACC15", AccentStrong = "#CA8A04", AccentSoft = "#FFF3B0", AccentForeground = "#000000",
                TileBg = "#FFFFFF", TileBorder = "#000000", Price = "#000000", Meta = "#3D3D3D", Stock = "#1A1A1A",
                TabBg = "#FFFFFF", TabBgHover = "#F2F2F2", TabBgSelected = "#FACC15", TabBorderSelected = "#000000",
                Focus = "#000000", Money = "#000000", SurfaceSubtle = "#FFFFFF",
            },
            BaseDark with
            {
                Window = "#000000", WindowAlt = "#000000", Panel = "#000000", PanelElevated = "#0A0A0A",
                PanelSoft = "#1A1A1A", Input = "#000000", InputAlt = "#101010",
                Border = "#FFFFFF", BorderStrong = "#FFFFFF",
                Text = "#FFFFFF", TextMuted = "#EDEDED", TextSoft = "#C8C8C8",
                Accent = "#FACC15", AccentStrong = "#FDE047", AccentSoft = "#2A2200", AccentForeground = "#000000",
                TileBg = "#000000", TileBorder = "#FFFFFF", Price = "#FACC15", Meta = "#C8C8C8", Stock = "#EDEDED",
                TabBg = "#000000", TabBgHover = "#1A1A1A", TabBgSelected = "#FACC15", TabBorderSelected = "#FFFFFF",
                Focus = "#FFFFFF", Money = "#FFFFFF", SurfaceSubtle = "#000000",
            },
            ButtonRadius: 0, CardRadius: 0, FontSize: 15.5,
            TileNameSize: 15, TilePriceSize: 26, TileStockSize: 14,
            // 2026-10-22 (аудит новой сборки, П3): «Сохранить» и др. главные кнопки в «Контрастной» были синими (вне темы
            // «чёрное, белое, жёлтое») — теперь акцент темы, жёлтый с чёрным текстом.
            ControlHeight: 42, BorderThickness: 2),

        // Моноширинный «ламповый» вид старых касс: текст ровной сеткой, зелёный по тёмному.
        // Светлый вариант — та же сетка на бумаге.
        ["terminal"] = new(
            BaseLight with
            {
                Window = "#EAEADC", WindowAlt = "#F5F5EB", Panel = "#F7F7EE", PanelElevated = "#FDFDF7",
                PanelSoft = "#E4E4D6", Input = "#FFFFFF", InputAlt = "#F0F0E4",
                Border = "#C9C9B4", BorderStrong = "#8F8F76",
                Text = "#1B2B1B", TextMuted = "#33472F", TextSoft = "#56694D",
                Accent = "#166534", AccentStrong = "#14532D", AccentSoft = "#DCE9D5", AccentForeground = "#F2F2E9",
                TileBg = "#FAFAF3", TileBorder = "#D8D8C4", Price = "#14532D", Meta = "#646453", Stock = "#33472F",
                TabBg = "#E4E4D6", TabBgHover = "#D8D8C4", TabBgSelected = "#166534", TabBorderSelected = "#14532D",
                Focus = "#166534", Money = "#1B2B1B", SurfaceSubtle = "#F7F7EE",
            },
            BaseDark with
            {
                Window = "#07120A", WindowAlt = "#0B1A0E", Panel = "#0B1A0E", PanelElevated = "#0F2213",
                PanelSoft = "#14301A", Input = "#0B1A0E", InputAlt = "#0F2213",
                Border = "#1E4527", BorderStrong = "#2F6B3B",
                Text = "#B9F6CA", TextMuted = "#8FE3A6", TextSoft = "#5FB378",
                Accent = "#22C55E", AccentStrong = "#16A34A", AccentSoft = "#0F2213", AccentForeground = "#05190B",
                TileBg = "#0F2213", TileBorder = "#1E4527", Price = "#4ADE80", Meta = "#5FB378", Stock = "#8FE3A6",
                TabBg = "#0F2213", TabBgHover = "#14301A", TabBgSelected = "#22C55E", TabBorderSelected = "#16A34A",
                Focus = "#22C55E", Money = "#B9F6CA", SurfaceSubtle = "#0B1A0E",
            },
            ButtonRadius: 2, CardRadius: 2, FontSize: 14, FontFamily: "Consolas",
            TileWidth: 168, TileHeight: 182, TilePhotoHeight: 52,
            TileNameSize: 13, TilePriceSize: 21, TileStockSize: 12, ControlHeight: 34),

        // Для сенсорных моноблоков: всё крупнее, чтобы попадать пальцем без промахов. Плитка
        // почти вдвое больше по площади, кнопки и поля высотой 52 — на экран помещается меньше
        // товаров, зато кассир не целится.
        ["touch"] = new(
            BaseLight with
            {
                Window = "#E9EEF6", WindowAlt = "#F6F9FD", Panel = "#FFFFFF", PanelElevated = "#FFFFFF",
                PanelSoft = "#DCE5F2", Input = "#FFFFFF", InputAlt = "#EEF3FA",
                Border = "#C3D0E4", BorderStrong = "#8FA4C4",
                Text = "#0B1B33", TextMuted = "#27405F", TextSoft = "#4C6685",
                // 2026-12-06 (аудит 06.12, п. 9): главная кнопка («Оплатить») и выбранное — фирменный жёлтый, как в остальных видах (раньше в «Сенсорной» был синий, и кнопка меняла цвет вместе с темой).
                Accent = "#FFB208", AccentStrong = "#E69F00", AccentSoft = "#FFF1DB", AccentForeground = "#191919",
                TileBg = "#FFFFFF", TileBorder = "#CBD8EC", Price = "#1D4ED8", Meta = "#576478", Stock = "#27405F",
                TabBg = "#DCE5F2", TabBgHover = "#C3D0E4", TabBgSelected = "#FFB208", TabBorderSelected = "#E69F00",
                Focus = "#191919", Money = "#0B1B33", SurfaceSubtle = "#F3F7FC",
            },
            BaseDark with
            {
                Window = "#0D1420", WindowAlt = "#131C2B", Panel = "#131C2B", PanelElevated = "#182336",
                PanelSoft = "#1F2C42", Input = "#131C2B", InputAlt = "#182336",
                Border = "#28374F", BorderStrong = "#3D5271",
                Text = "#EAF1FB", TextMuted = "#C3D3E8", TextSoft = "#8DA3C0",
                Accent = "#FFB208", AccentStrong = "#FFC84D", AccentSoft = "#3A2D10", AccentForeground = "#191919", // 2026-12-06: фирменный жёлтый (см. выше)
                TileBg = "#182336", TileBorder = "#28374F", Price = "#93C5FD", Meta = "#8DA3C0", Stock = "#C3D3E8",
                TabBg = "#182336", TabBgHover = "#1F2C42", TabBgSelected = "#FFB208", TabBorderSelected = "#FFC84D",
                Focus = "#FFB208", Money = "#EAF1FB", SurfaceSubtle = "#131C2B",
            },
            ButtonRadius: 14, CardRadius: 18, FontSize: 16,
            TileWidth: 248, TileHeight: 268, TilePhotoHeight: 96,
            TileNameSize: 17, TilePriceSize: 30, TileStockSize: 15,
            ControlHeight: 52, BorderThickness: 1),

        // Обратная крайность: мелкая сетка, чтобы на экран помещалось вдвое больше товаров —
        // для магазинов, где ассортимент ищут глазами, а не сканером.
        ["compact"] = new(
            BaseLight with
            {
                Window = "#F1F3F5", WindowAlt = "#FAFBFC", Panel = "#FFFFFF", PanelElevated = "#FFFFFF",
                PanelSoft = "#E6E9EC", Input = "#FFFFFF", InputAlt = "#F2F4F6",
                Border = "#D3D8DD", BorderStrong = "#9AA3AC",
                Text = "#15202B", TextMuted = "#3B4754", TextSoft = "#5E6873",
                Accent = "#0F766E", AccentStrong = "#115E59", AccentSoft = "#D6F0EC", AccentForeground = "#FFFFFF",
                TileBg = "#FFFFFF", TileBorder = "#DFE4E9", Price = "#115E59", Meta = "#63686E", Stock = "#3B4754",
                TabBg = "#E6E9EC", TabBgHover = "#D3D8DD", TabBgSelected = "#0F766E", TabBorderSelected = "#115E59",
                Focus = "#0F766E", Money = "#15202B", SurfaceSubtle = "#F7F8F9",
            },
            BaseDark with
            {
                Window = "#15181B", WindowAlt = "#1B1F23", Panel = "#1B1F23", PanelElevated = "#21262B",
                PanelSoft = "#282E34", Input = "#1B1F23", InputAlt = "#21262B",
                Border = "#32383F", BorderStrong = "#495159",
                Text = "#E8ECEF", TextMuted = "#C6CCD2", TextSoft = "#959EA7",
                Accent = "#14B8A6", AccentStrong = "#0D9488", AccentSoft = "#12312E", AccentForeground = "#05201D",
                TileBg = "#21262B", TileBorder = "#32383F", Price = "#5EEAD4", Meta = "#959EA7", Stock = "#C6CCD2",
                TabBg = "#21262B", TabBgHover = "#282E34", TabBgSelected = "#14B8A6", TabBorderSelected = "#0D9488",
                Focus = "#14B8A6", Money = "#E8ECEF", SurfaceSubtle = "#1B1F23",
            },
            ButtonRadius: 6, CardRadius: 8, FontSize: 13,
            TileWidth: 152, TileHeight: 168, TilePhotoHeight: 46,
            TileNameSize: 12.5, TilePriceSize: 19, TileStockSize: 11.5,
            ControlHeight: 32, BorderThickness: 1),

        // Единственная тема с залитой цветом шапкой: касса перестаёт быть «серой программой».
        // Фото товара крупное — на него и смотрят в первую очередь.
        ["showcase"] = new(
            BaseLight with
            {
                Window = "#F5F2FA", WindowAlt = "#FBFAFE", Panel = "#FFFFFF", PanelElevated = "#FFFFFF",
                PanelSoft = "#E9E3F4", Input = "#FFFFFF", InputAlt = "#F4F0FB",
                Border = "#DCD2EC", BorderStrong = "#A892CE",
                Text = "#241A3B", TextMuted = "#43325F", TextSoft = "#6F5E88",
                Accent = "#7C3AED", AccentStrong = "#6D28D9", AccentSoft = "#EDE4FE", AccentForeground = "#FFFFFF",
                TileBg = "#FFFFFF", TileBorder = "#E4DBF2", Price = "#6D28D9", Meta = "#6D5F86", Stock = "#43325F",
                TabBg = "#E9E3F4", TabBgHover = "#DCD2EC", TabBgSelected = "#7C3AED", TabBorderSelected = "#6D28D9",
                Focus = "#7C3AED", Money = "#241A3B", SurfaceSubtle = "#FAF7FE",
                Header = "#6D28D9", HeaderText = "#FFFFFF",
            },
            BaseDark with
            {
                Window = "#15101F", WindowAlt = "#1C1530", Panel = "#1C1530", PanelElevated = "#241B3C",
                PanelSoft = "#2C2149", Input = "#1C1530", InputAlt = "#241B3C",
                Border = "#372A59", BorderStrong = "#4F3C7D",
                Text = "#EDE7FA", TextMuted = "#CFC2EC", TextSoft = "#9B8AC0",
                Accent = "#A855F7", AccentStrong = "#C084FC", AccentSoft = "#241B3C", AccentForeground = "#12071F",
                TileBg = "#241B3C", TileBorder = "#372A59", Price = "#D8B4FE", Meta = "#9B8AC0", Stock = "#CFC2EC",
                TabBg = "#241B3C", TabBgHover = "#2C2149", TabBgSelected = "#A855F7", TabBorderSelected = "#9333EA",
                Focus = "#A855F7", Money = "#EDE7FA", SurfaceSubtle = "#1C1530",
                Header = "#3B1D6B", HeaderText = "#F3ECFF",
            },
            ButtonRadius: 16, CardRadius: 20, FontSize: 14.5,
            TileWidth: 222, TileHeight: 252, TilePhotoHeight: 116,
            TileNameSize: 15, TilePriceSize: 26, TileStockSize: 13,
            ControlHeight: 44, BorderThickness: 1),

        // 2026-09-30, просьба владельца: «кыргызская национальная тема с орнаментами». Цвета
        // флага — красный и золото солнца — на войлочном фоне шырдака; фон окон — узор
        // «кочкор мүйүз» (бараньи рога), под шапкой — полоса орнамента (см. ApplyOrnament).
        // Картинки узора — Assets/Themes/kyrgyz-*.png, цвет фона в них совпадает с Window.
        ["kyrgyz"] = new(
            BaseLight with
            {
                Window = "#F6EDDF", WindowAlt = "#FFFCF7", Panel = "#FFFCF7", PanelElevated = "#FFFCF7",
                PanelSoft = "#F1E3CF", Input = "#FFFFFF", InputAlt = "#FBF3E7",
                Border = "#E4CFB2", BorderStrong = "#C49A6C",
                Text = "#3B1F12", TextMuted = "#5E3622", TextSoft = "#815D41",
                Accent = "#C8102E", AccentStrong = "#9E0B22", AccentSoft = "#FBE1DC", AccentForeground = "#FFFFFF",
                TileBg = "#FFFCF7", TileBorder = "#EAD6BB", Price = "#A10E26", Meta = "#78614B", Stock = "#5E3622",
                TabBg = "#F1E3CF", TabBgHover = "#E8D3B6", TabBgSelected = "#C8102E", TabBorderSelected = "#9E0B22",
                Focus = "#C8102E", Money = "#3B1F12", SurfaceSubtle = "#FDF6EC",
            },
            BaseDark with
            {
                Window = "#22100F", WindowAlt = "#2B1514", Panel = "#2B1514", PanelElevated = "#341A18",
                PanelSoft = "#3E211E", Input = "#2B1514", InputAlt = "#341A18",
                Border = "#553029", BorderStrong = "#7A4A3A",
                Text = "#FBEFDC", TextMuted = "#EBD3B4", TextSoft = "#C29E7C",
                Accent = "#F2B705", AccentStrong = "#FFCB2E", AccentSoft = "#3E2A10", AccentForeground = "#2A1004",
                TileBg = "#341A18", TileBorder = "#553029", Price = "#FFD34D", Meta = "#C29E7C", Stock = "#EBD3B4",
                TabBg = "#341A18", TabBgHover = "#3E211E", TabBgSelected = "#F2B705", TabBorderSelected = "#FFCB2E",
                Focus = "#F2B705", Money = "#FBEFDC", SurfaceSubtle = "#2B1514",
            },
            ButtonRadius: 10, CardRadius: 14, FontSize: 14, Ornament: "kyrgyz"),
    };

    /// <summary>Список для галереи в Маркетплейсе — порядок здесь и есть порядок карточек.</summary>
    public static readonly ThemeOption[] AvailableThemes =
    [
        new("classic", "Классическая", "Классикалык", "",
            "Родной вид кассы: жёлтый акцент в светлом режиме, синий — в тёмном, прямые углы. То, с чем касса ставится.",
            "Кассанын жердик көрүнүшү: жарык режимде сары акцент, караңгы режимде — көк, бурчтары түз.")
        {
            LabelEn = "Classic", LabelTr = "Klasik", LabelUz = "Klassik",
            DescEn = "The till's native look: yellow accent in light mode, blue in dark mode, square corners. This is how the till is installed.",
            DescTr = "Kasanın özgün görünümü: açık modda sarı, koyu modda mavi vurgu, keskin köşeler. Kasa bu temayla kurulur.",
            DescUz = "Kassaning asl ko'rinishi: yorug' rejimda sariq, qorong'i rejimda ko'k urg'u, to'g'ri burchaklar. Kassa shu mavzu bilan o'rnatiladi.",
        },
        // 2026-10-16, редизайн (этап 1): фирменная тема по макетам.
        new("nurmarket", "NUR CRM", "NUR CRM", "",
            "Фирменный стиль NUR CRM по брендбуку: жёлтый Golden Light и чёрный Deep Night, шрифт Montserrat, крупные скругления; жёлтая главная кнопка и выбранное.",
            "NUR CRM брендбугу боюнча фирмалык стиль: сары Golden Light жана кара Deep Night, Montserrat шрифти, чоң тегеректелген бурчтар; сары негизги баскыч жана тандалган.")
        {
            LabelEn = "NUR CRM", LabelTr = "NUR CRM", LabelUz = "NUR CRM",
            DescEn = "The NUR CRM brand book look: Golden Light yellow and Deep Night black, Montserrat font, large rounded corners; a yellow main button and selection.",
            DescTr = "NUR CRM marka kılavuzu görünümü: Golden Light sarısı ve Deep Night siyahı, Montserrat yazı tipi, büyük yuvarlak köşeler; sarı ana düğme ve seçim.",
            DescUz = "NUR CRM brendbuk ko'rinishi: sariq Golden Light va qora Deep Night, Montserrat shrifti, katta yumaloq burchaklar; sariq asosiy tugma va tanlangan element.",
        },
        new("graphite", "Графит", "Графит", "",
            "Строгий монохром без цветных пятен: холодно-серые поверхности, чёрная цена, заметно скруглённые кнопки и карточки.",
            "Катаал монохром: муздак боз беттер, кара баа, баскычтар менен карточкалар байкаларлык тегерек.")
        {
            LabelEn = "Graphite", LabelTr = "Grafit", LabelUz = "Grafit",
            DescEn = "Strict monochrome with no color accents: cool gray surfaces, black price, noticeably rounded buttons and cards.",
            DescTr = "Renk vurgusu olmayan sade tek renk: soğuk gri yüzeyler, siyah fiyat, belirgin şekilde yuvarlatılmış düğmeler ve kartlar.",
            DescUz = "Rangli urg'usiz qat'iy monoxrom: sovuq kulrang yuzalar, qora narx, sezilarli yumaloqlangan tugmalar va kartochkalar.",
        },
        new("sunset", "Закат", "Кеч батым", "",
            "Тёплая песочная гамма с терракотовым акцентом и самыми круглыми карточками — мягкий, неофициальный вид.",
            "Жылуу кум түстүү гамма, терракота акцент жана эң тегерек карточкалар — жумшак көрүнүш.")
        {
            LabelEn = "Sunset", LabelTr = "Gün batımı", LabelUz = "Shafaq",
            DescEn = "A warm sandy palette with a terracotta accent and the roundest cards — a soft, informal look.",
            DescTr = "Terakota vurgulu sıcak kum tonları ve en yuvarlak kartlar — yumuşak, samimi bir görünüm.",
            DescUz = "Terrakota urg'uli iliq qumrang palitra va eng yumaloq kartochkalar — yumshoq, norasmiy ko'rinish.",
        },
        new("forest", "Лесная", "Токой", "",
            "Спокойная зелёная гамма: мятный фон окон, тёмно-зелёная цена, умеренно скруглённые элементы.",
            "Тынч жашыл гамма: жалбыз фон, кара жашыл баа, орточо тегеректелген элементтер.")
        {
            LabelEn = "Forest", LabelTr = "Orman", LabelUz = "O'rmon",
            DescEn = "A calm green palette: mint window background, dark green price, moderately rounded elements.",
            DescTr = "Sakin yeşil tonlar: nane yeşili pencere arka planı, koyu yeşil fiyat, orta derecede yuvarlatılmış öğeler.",
            DescUz = "Sokin yashil palitra: yalpiz rangli oyna foni, to'q yashil narx, o'rtacha yumaloqlangan elementlar.",
        },
        new("contrast", "Контрастная", "Контраст", "",
            "Только чёрное, белое и жёлтое: чёрные границы у всех карточек, увеличенный шрифт, прямые углы. Для яркого света и слабого зрения.",
            "Кара, ак жана сары гана: бардык карточкаларда кара чек, чоңойтулган шрифт, түз бурчтар. Жарык жерге жана начар көрүүгө.")
        {
            LabelEn = "High contrast", LabelTr = "Yüksek kontrast", LabelUz = "Kontrast",
            DescEn = "Only black, white and yellow: black borders on all cards, a larger font, square corners. For bright light and low vision.",
            DescTr = "Yalnızca siyah, beyaz ve sarı: tüm kartlarda siyah kenarlık, büyük yazı tipi, keskin köşeler. Parlak ışık ve zayıf görme için.",
            DescUz = "Faqat qora, oq va sariq: barcha kartochkalarda qora hoshiya, kattalashtirilgan shrift, to'g'ri burchaklar. Yorqin yorug'lik va zaif ko'rish uchun.",
        },
        new("terminal", "Терминал", "Терминал", "",
            "Моноширинный шрифт и зелёный по тёмному — вид старых кассовых терминалов. Цифры выстраиваются ровной сеткой.",
            "Моношириналуу шрифт жана караңгы фондо жашыл — эски кассалык терминалдардын көрүнүшү.")
        {
            LabelEn = "Terminal", LabelTr = "Terminal", LabelUz = "Terminal",
            DescEn = "A monospaced font and green on dark — the look of old cash register terminals. Digits line up in a neat grid.",
            DescTr = "Eş aralıklı yazı tipi ve koyu zemin üzerinde yeşil — eski yazar kasa terminallerinin görünümü. Rakamlar düzgün bir ızgarada hizalanır.",
            DescUz = "Bir xil kenglikdagi shrift va qorong'i fonda yashil — eski kassa terminallarining ko'rinishi. Raqamlar tekis to'r bo'ylab joylashadi.",
        },
        new("touch", "Сенсорная", "Сенсордук", "",
            "Для работы пальцем: плитка товара вдвое крупнее, кнопки и поля высотой 52 точки, увеличенные цена и название. Товаров на экране меньше, зато промахнуться трудно.",
            "Манжа менен иштөө үчүн: товардын плиткасы эки эсе чоң, баскычтар менен талаалар бийик, баасы жана аты чоңойтулган.")
        {
            LabelEn = "Touch", LabelTr = "Dokunmatik", LabelUz = "Sensorli",
            DescEn = "Made for fingers: product tiles twice as large, buttons and fields 52 points high, a larger price and name. Fewer products fit on the screen, but they are hard to miss.",
            DescTr = "Parmakla kullanım için: iki kat büyük ürün kutucukları, 52 nokta yüksekliğinde düğmeler ve alanlar, büyük fiyat ve ad. Ekrana daha az ürün sığar ama ıskalamak zordur.",
            DescUz = "Barmoq bilan ishlash uchun: mahsulot plitkasi ikki baravar katta, tugma va maydonlar balandligi 52 nuqta, narx va nom kattalashtirilgan. Ekranga kamroq mahsulot sig'adi, lekin noto'g'ri bosish qiyin.",
        },
        new("compact", "Плотная", "Тыгыз", "",
            "Обратная крайность: мелкая сетка и низкие элементы — на экран помещается вдвое больше товаров. Для залов с большим ассортиментом, где товар ищут глазами.",
            "Тескери чеги: майда тор жана жапыз элементтер — экранга эки эсе көп товар батат.")
        {
            LabelEn = "Compact", LabelTr = "Kompakt", LabelUz = "Ixcham",
            DescEn = "The opposite extreme: a fine grid and low elements — twice as many products fit on the screen. For stores with a large assortment where products are found by eye.",
            DescTr = "Tam tersi: sık ızgara ve alçak öğeler — ekrana iki kat fazla ürün sığar. Ürünlerin gözle arandığı, çeşidi bol mağazalar için.",
            DescUz = "Teskari chekka: mayda to'r va past elementlar — ekranga ikki baravar ko'p mahsulot sig'adi. Mahsulot ko'z bilan qidiriladigan, assortimenti katta do'konlar uchun.",
        },
        new("showcase", "Витрина", "Витрина", "",
            "Единственная тема с залитой цветом шапкой: фиолетовая полоса сверху, крупное фото товара на карточке, мягкие скругления. Касса выглядит витриной, а не служебной программой.",
            "Башы түскө боёлгон жалгыз тема: өйдө кызгылт көк тилке, карточкада чоң сүрөт, жумшак бурчтар.")
        {
            LabelEn = "Showcase", LabelTr = "Vitrin", LabelUz = "Vitrina",
            DescEn = "The only theme with a color-filled header: a purple bar at the top, a large product photo on the card, soft rounding. The till looks like a shop window rather than an office program.",
            DescTr = "Başlığı renkle dolu tek tema: üstte mor şerit, kartta büyük ürün fotoğrafı, yumuşak köşeler. Kasa bir ofis programı gibi değil, vitrin gibi görünür.",
            DescUz = "Sarlavhasi rang bilan to'ldirilgan yagona mavzu: tepada binafsha chiziq, kartochkada katta mahsulot surati, yumshoq burchaklar. Kassa idora dasturi emas, vitrina kabi ko'rinadi.",
        },
        new("kyrgyz", "Кыргыз", "Кыргыз", "",
            "Национальная тема: красный и золото флага на войлочном фоне шырдака, узор «кочкор мүйүз» в окнах и полоса орнамента под шапкой. В тёмном режиме — золото на бордовом.",
            "Улуттук тема: желектин кызыл жана алтын түсү шырдак сымал фондо, терезелерде «кочкор мүйүз» оюусу, баш жагында оюу тилкеси. Караңгы режимде — кызыл күрөң фондо алтын.")
        {
            LabelEn = "Kyrgyz", LabelTr = "Kırgız", LabelUz = "Qirg'iz",
            DescEn = "The national theme: the red and gold of the flag on a shyrdak felt background, the \"kochkor muyuz\" (ram's horn) ornament in windows and an ornament band under the header. Gold on burgundy in dark mode.",
            DescTr = "Ulusal tema: keçe şırdak zemin üzerinde bayrağın kırmızısı ve altını, pencerelerde \"koçkor müyüz\" (koç boynuzu) motifi ve başlığın altında süsleme şeridi. Koyu modda bordo üzerine altın.",
            DescUz = "Milliy mavzu: shirdoq kigizi fonida bayroqning qizil va oltin ranglari, oynalarda \"qo'chqor shoxi\" naqshi va sarlavha ostida naqsh chizig'i. Qorong'i rejimda — to'q qizil ustida oltin.",
        },
    ];

    /// <summary>Ключи, которые задаёт тема. Список нужен, чтобы при переключении снимать всё
    /// разом: иначе от прошлой темы остались бы отдельные цвета, которых новая не касается.</summary>
    private static readonly string[] ThemeKeys =
    [
        "BrushWindow", "BrushWindowAlt", "BrushPanel", "BrushDialogPanel", "BrushPanelElevated", "BrushPanelSoft",
        "BrushInput", "BrushInputAlt", "BrushBorder", "BrushBorderStrong",
        "BrushText", "BrushTextMuted", "BrushTextSoft",
        "BrushAccent", "BrushPrimary", "BrushAccentStrong", "BrushAccentSoft", "BrushAccentForeground", "BrushAccentText",
        "BrushCatalogTileBg", "BrushCatalogTileBorder", "BrushCatalogPrice", "BrushCatalogMeta", "BrushCatalogStock",
        "BrushCatalogTabBg", "BrushCatalogTabBgHover", "BrushCatalogTabBgSelected", "BrushCatalogTabBorderSelected",
        "BrushFocus", "BrushFocusRing", "BrushMoney", "BrushSurfaceSubtle",
        "BrushHeader", "BrushHeaderText",
        // 2026-11-26 (дизайн и удобство): цвет подсказки в пустом поле (Fluent) — главный цвет текста темы (см. ниже).
        "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused",
        // Цвета состояний задаёт только своя тема (редактор тем, 2026-09-28); у встроенных они
        // из Themes/AppThemeLight/AppThemeDark, поэтому снятие ключа их не трогает.
        "BrushSuccess", "BrushSuccessSoft", "BrushWarning", "BrushWarningSoft", "BrushDanger", "BrushDangerSoft",
        "BrushUiStatusOk", "BrushUiStatusWarn",
        // 2026-10-22: галочка/переключатели Fluent у брендовой темы — жёлтые с тёмной галочкой, а не системные синие.
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed",
        "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
        "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed",
        // 2026-10-22 (аудит новой сборки, П3): радиокнопки и переключатели — цвета темы, а не системный бирюзовый.
        "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedFillPressed",
        "RadioButtonOuterEllipseCheckedStroke", "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonOuterEllipseCheckedStrokePressed",
        "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed",
        "RadioButtonCheckGlyphStroke", "RadioButtonCheckGlyphStrokePointerOver", "RadioButtonCheckGlyphStrokePressed",
        "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed",
        "ToggleSwitchStrokeOn", "ToggleSwitchStrokeOnPointerOver", "ToggleSwitchStrokeOnPressed",
        "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
        // 2026-11-21 (обход кассы, № 20): ползунки (масштаб, размер плиток) — акцент темы, а не бирюзовый системный.
        "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
        "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
    ];

    /// <summary>2026-11-01 (Д-12): ключи из <see cref="ThemeKeys"/>, которые ApplyCore ставит НЕ всегда (только своя тема, ApplyStatusColors) —
    /// их снимаем перед применением; остальные заменяются без предварительного снятия.</summary>
    private static readonly HashSet<string> StatusThemeKeys = new(StringComparer.Ordinal)
    {
        "BrushSuccess", "BrushSuccessSoft", "BrushWarning", "BrushWarningSoft", "BrushDanger", "BrushDangerSoft", "BrushUiStatusOk", "BrushUiStatusWarn",
    };

    /// <summary>Применяет тему поверх выбранного светлого/тёмного варианта.</summary>
    private static Skin? _lastSkin;

    private static readonly FontFeatureCollection TabularNumbers = new() { new FontFeature { Tag = "tnum", Value = 1 } };

    /// <summary>Размер плиток каталога: размеры темы, умноженные на настройку «Размер карточек»
    /// (UserPreferences.CatalogTileScalePercent). Вызывается и из ползунка настроек — чтобы
    /// плитки менялись сразу, без повторного применения всей темы.</summary>
    public static void ApplyCatalogTileSize()
    {
        if (Application.Current is not { } app || _lastSkin is not { } skin)
            return;

        var k = Math.Clamp(UserPreferences.Instance.CatalogTileScalePercent, 70, 160) / 100.0;
        app.Resources["CatalogTileWidth"] = Math.Round(skin.TileWidth * k);
        app.Resources["CatalogTileHeight"] = Math.Round(skin.TileHeight * k);
        app.Resources["CatalogTilePhotoHeight"] = Math.Round(skin.TilePhotoHeight * k);
        // Шрифт растёт медленнее плитки: иначе на мелких плитках название не читается, а на
        // крупных не помещается в две строки.
        var font = 1 + (k - 1) * 0.6;
        app.Resources["CatalogTileNameSize"] = Math.Round(skin.TileNameSize * font, 1);
        app.Resources["CatalogTilePriceSize"] = Math.Round(skin.TilePriceSize * font, 1);
        app.Resources["CatalogTileStockSize"] = Math.Round(skin.TileStockSize * font, 1);
    }

    /// <summary>2026-10-27 (аудит редакторов, В-5): id своей темы, которая выбрана в настройках, но на этой кассе её нет (тема создана на другом
    /// компьютере: определение темы хранится только в custom-themes.json, а выбор — AccentTheme — синхронизируется). null — всё в порядке.
    /// Настройка при этом НЕ затирается (после переноса темы файлом она включится сама); пока её нет, показана «Классическая», и об этом
    /// говорят Маркетплейс и редактор тем.</summary>
    public static string? MissingCustomThemeId { get; private set; }

    public static void Apply(string? themeId, bool dark)
    {
        // Своя тема (редактор тем, 2026-09-28) — встроенная база + свои цвета, скругление и шрифт.
        if (CustomThemeStore.Find(themeId) is { } custom)
        {
            MissingCustomThemeId = null;
            ApplyDefinition(custom, dark);
            return;
        }

        // 2026-10-27 (В-5): раньше «Классическая» включалась молча.
        var missing = CustomThemeStore.IsCustomId(themeId) ? themeId : null;
        if (missing is not null && !string.Equals(missing, MissingCustomThemeId, StringComparison.OrdinalIgnoreCase))
            PosLogger.Log($"Своя тема «{missing}» выбрана в настройках, но её нет на этой кассе — показана «Классическая».", "WARNING");
        MissingCustomThemeId = missing;
        ApplyCore(Resolve(themeId), dark, null);
    }

    /// <summary>2026-10-27 (аудит редакторов, В-8): снимок всех ресурсов кассы, записанных темой (кисти, радиусы, шрифт и т. д.). Редактор тем
    /// закрепляет за собой снимок прежней темы, пока красится вся программа, — чтобы сам оставался читаемым при любых цветах.</summary>
    public static Avalonia.Controls.ResourceDictionary SnapshotResources()
    {
        var dict = new Avalonia.Controls.ResourceDictionary();
        if (Application.Current is { } app)
            foreach (var pair in app.Resources)
                dict[pair.Key] = pair.Value;
        return dict;
    }

    /// <summary>Пара «цвет текста на фоне», которая читается хуже нормы.</summary>
    public sealed record ContrastIssue(string What, double Ratio, double Min, bool Dark);

    /// <summary>2026-10-27 (аудит редакторов, В-8): проверка читаемости своей темы по WCAG для одного варианта: основной и второстепенный
    /// текст на панелях и на фоне окна, текст на акценте (кнопки), цена на плитке, цвета состояний на своём мягком фоне. Порог — 4,5:1.</summary>
    public static IReadOnlyList<ContrastIssue> CheckContrast(CustomThemeDefinition def, bool dark)
    {
        var skin = BuildCustomSkin(def);
        var p = dark ? skin.Dark : skin.Light;
        var o = def.ColorsFor(dark);
        var issues = new List<ContrastIssue>();
        void Add(string fg, string bg, string what, double min = 4.5)
        {
            var ratio = Contrast(fg, bg);
            if (ratio < min)
                issues.Add(new ContrastIssue(what, ratio, min, dark));
        }

        Add(p.Text, p.Panel, Tr.T("Основной текст на панелях", "Негизги текст панелдерде", "Main text on panels", "Panellerde ana metin", "Panellarda asosiy matn"));
        Add(p.Text, p.Window, Tr.T("Основной текст на фоне окна", "Негизги текст терезенин фонунда", "Main text on the window background", "Pencere arka planında ana metin", "Oyna fonida asosiy matn"));
        Add(p.TextSoft, p.Panel, Tr.T("Второстепенный текст на панелях", "Кошумча текст панелдерде", "Secondary text on panels", "Panellerde ikincil metin", "Panellarda ikkinchi darajali matn"));
        Add(p.TextSoft, p.Window, Tr.T("Второстепенный текст на фоне окна", "Кошумча текст терезенин фонунда", "Secondary text on the window background", "Pencere arka planında ikincil metin", "Oyna fonida ikkinchi darajali matn"));
        Add(p.AccentForeground, p.Accent, Tr.T("Текст на акценте (главные кнопки)", "Акценттеги текст (башкы баскычтар)", "Text on the accent (main buttons)", "Vurgu üzerindeki metin (ana düğmeler)", "Urg'u ustidagi matn (asosiy tugmalar)"));
        Add(p.Price, p.TileBg, Tr.T("Цена на плитке товара", "Товар плиткасындагы баа", "Price on a product tile", "Ürün karosundaki fiyat", "Mahsulot plitkasidagi narx"));
        if (o.Success is { } ok)
            Add(ok, Mix(ok, p.Panel, dark ? 0.78 : 0.86), Tr.T("Цвет «Успех» на своём фоне", "«Ийгилик» түсү өз фонунда", "“Success” colour on its background", "«Başarı» rengi kendi arka planında", "«Muvaffaqiyat» rangi o'z fonida"));
        if (o.Warning is { } warn)
            Add(warn, Mix(warn, p.Panel, dark ? 0.78 : 0.86), Tr.T("Цвет «Предупреждение» на своём фоне", "«Эскертүү» түсү өз фонунда", "“Warning” colour on its background", "«Uyarı» rengi kendi arka planında", "«Ogohlantirish» rangi o'z fonida"));
        if (o.Danger is { } bad)
            Add(bad, Mix(bad, p.Panel, dark ? 0.78 : 0.86), Tr.T("Цвет «Ошибка» на своём фоне", "«Ката» түсү өз фонунда", "“Error” colour on its background", "«Hata» rengi kendi arka planında", "«Xato» rangi o'z fonida"));
        return issues;
    }

    /// <summary>Проблемы читаемости обоих вариантов (светлого и тёмного) — тема несёт оба, и применяется любой из них.</summary>
    public static IReadOnlyList<ContrastIssue> CheckContrastBoth(CustomThemeDefinition def) =>
        CheckContrast(def, false).Concat(CheckContrast(def, true)).ToList();

    /// <summary>Применяет свою тему (в том числе ещё не сохранённую — живой предпросмотр в
    /// редакторе тем). Настройки не пишет.</summary>
    public static void ApplyDefinition(CustomThemeDefinition definition, bool dark) =>
        ApplyCore(BuildCustomSkin(definition), dark, definition.ColorsFor(dark));

    private static void ApplyCore(Skin skin, bool dark, CustomThemeColors? custom)
    {
        if (Application.Current is not { } app)
            return;

        // Модальные окна ссылаются на эти два ключа напрямую (TransparencyLevelHint и Background),
        // поэтому они должны существовать всегда, ещё до создания первого диалога. Фон самого
        // окна держим прозрачным: видимый вид даёт внутренняя карточка, у которой CornerRadius
        // действительно обрезает содержимое, а силуэт окна на уровне ОС всегда прямоугольный.
        var p = dark ? skin.Dark : skin.Light;
        // 2026-10-30 (оптимизация кассы, Б10): в режиме «Слабое устройство» (программный рендер) прозрачное окно диалога — слойное окно Windows,
        // каждый кадр которого ЦП копирует в слой. Там диалоги — обычные непрозрачные окна, фон — цвет панели диалога (углы окна станут
        // прямоугольными, остальной вид тот же). Блюр под модальными окнами в этом режиме уже отключён (ModalWindowManager.Backdrop).
        if (UserPreferences.Instance.LowPerformanceMode)
        {
            app.Resources["DialogTransparencyHint"] = new List<WindowTransparencyLevel> { WindowTransparencyLevel.None };
            app.Resources["DialogWindowBackground"] = Brush(p.Panel);
        }
        else
        {
            app.Resources["DialogTransparencyHint"] =
                new List<WindowTransparencyLevel> { WindowTransparencyLevel.Transparent };
            app.Resources["DialogWindowBackground"] = Brushes.Transparent;
        }

        // 2026-11-01 (аудит «10 из 10», Д-12): раньше снимали ВСЕ ~80 ключей и ставили заново — каждое изменение словаря будит все привязки
        // DynamicResource во всех открытых окнах (≈160 пробуждений вместо ≈80: смена темы 1,7–6,5 с). Ключи, которые тело ApplyCore ставит
        // всегда (кисти палитры, галочки/радио/переключатели), заменяются поверх — снимать их не нужно. Снимаем только цвета состояний:
        // их задаёт лишь своя тема, у встроенных они берутся из AppThemeLight/Dark, и от прошлой темы остаться не должны.
        foreach (var key in ThemeKeys)
            if (StatusThemeKeys.Contains(key))
                app.Resources.Remove(key);

        app.Resources["BrushWindow"] = Brush(p.Window);
        app.Resources["BrushWindowAlt"] = Brush(p.WindowAlt);
        app.Resources["BrushPanel"] = Brush(p.Panel);
        app.Resources["BrushDialogPanel"] = Brush(p.Panel);
        app.Resources["BrushPanelElevated"] = Brush(p.PanelElevated);
        app.Resources["BrushPanelSoft"] = Brush(p.PanelSoft);
        app.Resources["BrushInput"] = Brush(p.Input);
        app.Resources["BrushInputAlt"] = Brush(p.InputAlt);
        app.Resources["BrushBorder"] = Brush(p.Border);
        app.Resources["BrushBorderStrong"] = Brush(p.BorderStrong);
        app.Resources["BrushText"] = Brush(p.Text);
        app.Resources["BrushTextMuted"] = Brush(p.TextMuted);
        app.Resources["BrushTextSoft"] = Brush(p.TextSoft);
        app.Resources["BrushAccent"] = Brush(p.Accent);
        app.Resources["BrushPrimary"] = Brush(p.Accent);
        app.Resources["BrushAccentStrong"] = Brush(p.AccentStrong);
        app.Resources["BrushAccentSoft"] = Brush(p.AccentSoft);
        app.Resources["BrushAccentForeground"] = Brush(p.AccentForeground);
        app.Resources["BrushCatalogTileBg"] = Brush(p.TileBg);
        app.Resources["BrushCatalogTileBorder"] = Brush(p.TileBorder);
        app.Resources["BrushCatalogPrice"] = Brush(p.Price);
        app.Resources["BrushCatalogMeta"] = Brush(p.Meta);
        app.Resources["BrushCatalogStock"] = Brush(p.Stock);
        app.Resources["BrushCatalogTabBg"] = Brush(p.TabBg);
        app.Resources["BrushCatalogTabBgHover"] = Brush(p.TabBgHover);
        app.Resources["BrushCatalogTabBgSelected"] = Brush(p.TabBgSelected);
        app.Resources["BrushCatalogTabBorderSelected"] = Brush(p.TabBorderSelected);
        app.Resources["BrushFocus"] = Brush(p.Focus);
        // 2026-10-16, редизайн: рамка поля в фокусе у модалок (ModalShell). У «Классической» фокус
        // жёлтый — по белому полю 1,4:1, рамки не видно; тогда берём цвет текста (контраст ≥ 3:1).
        app.Resources["BrushFocusRing"] = Brush(Contrast(p.Focus, p.Input) >= 3.0 ? p.Focus : p.Text);
        // 2026-11-01 (контрольный аудит, Д2-01): рамка поля ввода ≥ 3:1 к фону поля (WCAG 1.4.11): сильная рамка темы, приближенная к цвету
        // текста ровно настолько, насколько нужно. Данные темы (Border/BorderStrong) не меняются — декоративные границы карточек прежние.
        app.Resources["BrushInputBorder"] = Brush(Readable(p.BorderStrong, p.Input, p.Text, 3.0));
        app.Resources["BrushMoney"] = Brush(p.Money);
        // 2026-11-05 (аудит №4, Д4-32): «выбранное» (вкладка чека, страница каталога, способ оплаты) в светлой теме — цвет текста с надписью цветом панели
        // (как было), в тёмной — вместо белой плашки, слепящей в тёмном зале, мягкий акцент с рамкой акцента и текстом темы.
        app.Resources["BrushSelectedBg"] = Brush(dark ? p.AccentSoft : p.Text);
        app.Resources["BrushSelectedBorder"] = Brush(dark ? p.Accent : p.Text);
        app.Resources["BrushSelectedFg"] = Brush(dark ? p.Text : p.Panel);
        app.Resources["BrushSurfaceSubtle"] = Brush(p.SurfaceSubtle);
        // 2026-10-18: отклик кнопок на нажатие (PosDialogStyles.axaml): нажатая главная — на шаг дальше
        // наведения (AccentStrong), нажатая кнопка с обводкой — на шаг темнее мягкого фона наведения
        // (в тёмной теме — светлее). Оттенки вычисляются из палитры темы, своих цветов нет.
        app.Resources["BrushAccentPressed"] = Brush(PressedAccent(p));
        // 2026-10-27: акцент как ТЕКСТ/значок на панели (BrushAccentStrong в тёмной «Классической» — тёмно-синий #1D4ED8, 1,9:1): доведён до 4,5:1 на мягкой панели.
        app.Resources["BrushAccentText"] = Brush(Readable(p.Accent, p.PanelSoft, p.Text, 4.5));
        // 2026-11-26 (дизайн и удобство, DesignAuditUiTests): подсказка в пустом поле («Скан, код или название…») была 1,6:1 — штатный цвет Fluent (в фокусе — чёрный 40 %) да ещё полупрозрачность 0,5 из шаблона.
        // Берём цвет текста темы: после полупрозрачности выходит не ниже 3:1 на светлой и тёмной теме, введённый текст остаётся ярче. Стилем это не переопределить (Fluent задаёт цвет в фокусе точнее) — меняем ключи ресурсов.
        app.Resources["TextControlPlaceholderForeground"] = Brush(p.Text);
        app.Resources["TextControlPlaceholderForegroundPointerOver"] = Brush(p.Text);
        app.Resources["TextControlPlaceholderForegroundFocused"] = Brush(p.Text);
        // 2026-10-27: в тёмной теме шаг 0,08 давал нажатую плашку #434343, под серым текстом #AAA — 4,3:1 (нужно 4,5); 0,05 → #3E3E3E, 4,6:1. Светлая — прежний шаг.
        app.Resources["BrushPanelPressed"] = Brush(Mix(p.PanelSoft, p.Text, dark ? 0.05 : 0.08));

        // Шапка кассы: у большинства тем — своя панель, у «Витрины» — заливка акцентом.
        app.Resources["BrushHeader"] = Brush(p.Header ?? p.WindowAlt);
        app.Resources["BrushHeaderText"] = Brush(p.HeaderText ?? p.Text);

        app.Resources["SettingsButtonRadius"] = new CornerRadius(skin.ButtonRadius);
        app.Resources["SettingsCardRadius"] = new CornerRadius(skin.CardRadius);
        // 2026-11-13 (Д-8): ключи единой шкалы — тот же радиус темы (кнопка/поле и карточка), чтобы не было двух наборов радиусов.
        app.Resources["NurRadiusControl"] = new CornerRadius(skin.ButtonRadius);
        app.Resources["NurRadiusCard"] = new CornerRadius(skin.CardRadius);

        // Раскладка каталога и элементов управления — см. комментарий к Skin.
        _lastSkin = skin;
        ApplyCatalogTileSize();
        app.Resources["AppControlHeight"] = skin.ControlHeight;
        ApplyPayPhoneSizes(app, skin.ControlHeight, skin.FontSize);
        // 2026-11-21 (жалоба «отступов не хватает»): общая шкала отступов (App.axaml: NurPad*, NurRowMinHeight) в обычных темах крупнее, чем было;
        // тема «Плотная» (и «Терминал») — высота элемента ≤ 34 — оставляет прежние тесные значения: кнопки 16,0, чипы 12,0, кнопки main-* 14,8.
        var tight = skin.ControlHeight <= 34;
        app.Resources["NurPadButton"] = new Thickness(tight ? 16 : 18, 0);
        app.Resources["NurPadButtonMain"] = new Thickness(tight ? 14 : 18, 8);
        app.Resources["NurPadChip"] = new Thickness(tight ? 12 : 16, 0);
        app.Resources["NurPadField"] = new Thickness(tight ? 10 : 12, 5);
        app.Resources["AppBorderThickness"] = new Thickness(skin.BorderThickness);

        // FontFamily в Avalonia разбирает запись вида "avares://…#Имя, Запасной" только когда
        // ссылка на встроенный шрифт стоит ПЕРВОЙ. Поэтому тему со своим шрифтом («Терминал»)
        // нельзя просто дописать перед вшитым Noto Sans — строка перестаёт разбираться, и шрифт
        // молча остаётся прежним. Системные начертания перечисляем сами, а вшитый Noto Sans
        // держим для тем без собственного шрифта: кыргызские ң, ө, ү есть не везде.
        app.Resources["AppFontFamily"] = string.IsNullOrWhiteSpace(skin.FontFamily)
            ? new FontFamily($"{BrandFont}, Noto Sans, Segoe UI")  // одна ссылка на папку — все имена из неё (формат Avalonia)
            : new FontFamily(skin.FontFamily);
        app.Resources["AppFontSize"] = skin.FontSize;
        // Цифры одинаковой ширины (OpenType tnum) для сумм и цен: столбцы чисел в чеке не «пляшут»
        // (стиль TextBlock.num в App.axaml и суммы раскладок).
        app.Resources["TabularNumbers"] = TabularNumbers;

        if (custom is not null)
            ApplyStatusColors(app, custom, p);

        ApplyOrnament(app, skin, dark, p, custom);

        // 2026-10-18: красный текст опасных кнопок с обводкой и пункта «Удалить» — читаемый (≥ 4,5:1) и на мягком
        // красном фоне наведения: в тёмной теме #F14C4C на #522626 давал 3,5:1. Цвет ошибки темы, доведённый к цвету
        // текста ровно настолько, насколько нужно; в светлой теме остаётся тем же.
        app.Resources["BrushDangerOnSoft"] = Brush(DangerOnSoft(app, dark, p));
    }

    private static string DangerOnSoft(Application app, bool dark, Palette p)
    {
        var variant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        string Hex(string key, string fallback) =>
            app.TryGetResource(key, variant, out var v) && v is ISolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : fallback;
        return Readable(Hex("BrushDanger", "#B91C1C"), Hex("BrushDangerSoft", "#FEE2E2"), p.Text, 4.5);
    }

    private static readonly Dictionary<string, Bitmap?> OrnamentCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Орнамент темы (2026-09-30, тема «Кыргыз»): узорный фон окон и полоса под шапкой.
    /// BrushWindowBackdrop — фон окон (App.axaml, стиль Window, и корни окон); у тем без
    /// орнамента это тот же сплошной цвет Window. Сам BrushWindow остаётся сплошным: в раскладках
    /// кассы он служит и цветом текста на акценте. OrnamentBandHeight = 0 прячет полосу.</summary>
    private static void ApplyOrnament(Application app, Skin skin, bool dark, Palette p, CustomThemeColors? custom)
    {
        IBrush backdrop = Brush(p.Window);
        IBrush band = Brushes.Transparent;
        // Свои кисти корзины и каталога (2026-09-30, владелец: «везде одинаковый орнамент»):
        // у всех тем это те же цвета, что WindowAlt и Panel, у «Кыргыз» — свои мотивы.
        app.Resources["BrushCartSurface"] = Brush(p.WindowAlt);
        app.Resources["BrushCatalogSurface"] = Brush(p.Panel);
        double bandHeight = 0;

        if (skin.Ornament is { } name)
        {
            var variant = dark ? "dark" : "light";
            // Узор запечён в плитку вместе с цветом фона: своя тема со своим фоном его не получает.
            // На слабых кассах (LowPerformanceMode) — сплошной фон.
            var patterns = !UserPreferences.Instance.LowPerformanceMode;
            if (custom?.Background is null && patterns && Tiled($"{name}-bg-{variant}.png") is { } bg)
                backdrop = bg;

            // 2026-09-30, владелец: «орнаменты во всех пустых местах, в корзине, в кнопках, в
            // модалках, в настройках». Узор получают и поверхности: панели (корзина, каталог,
            // карточки настроек, модальные окна), мягкие кнопки и вкладки, плитки товара и
            // акцентные кнопки. Цвет основы плитки = цвет палитры, узор на тон темнее/светлее,
            // чтобы текст читался. У своей темы на базе «Кыргыз» цвета другие — узор не кладём.
            if (custom is null && patterns)
            {
                void Set(string file, params string[] keys)
                {
                    if (Tiled($"{name}-{file}-{variant}.png") is { } brush)
                        foreach (var key in keys)
                            app.Resources[key] = brush;
                }
                Set("panel", "BrushPanel", "BrushDialogPanel", "BrushWindowAlt");
                Set("elevated", "BrushPanelElevated", "BrushCatalogTileBg");
                Set("cart", "BrushCartSurface");
                Set("catalog", "BrushCatalogSurface");
                Set("soft", "BrushPanelSoft");
                Set("accent", "BrushAccent", "BrushPrimary", "BrushCatalogTabBgSelected");
            }

            // Полоса нарисована в двойном размере — для чёткости на экранах с масштабом 150–200%.
            if (LoadOrnament($"{name}-band-{variant}.png") is { } strip)
            {
                band = new ImageBrush(strip)
                {
                    TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                    DestinationRect = new RelativeRect(0, 0, strip.Size.Width / 2, strip.Size.Height / 2, RelativeUnit.Absolute),
                };
                bandHeight = strip.Size.Height / 2;
            }
        }

        // Основная кнопка диалогов (btn-primary) — акцент темы у ВСЕХ тем.
        // 2026-10-23 (аудит Б-9): главная кнопка настроек — акцент темы у ВСЕХ тем (было синее #2563EB у тем без орнамента).
        // 2026-11-01 (контрольный аудит, Д-16): убраны мёртвая переменная ornament (всегда true) и ветки «синей» главной.
        app.Resources["BrushPrimaryAction"] =
            app.Resources.TryGetValue("BrushAccent", out var accent) && accent is IBrush a ? a : Brush(p.Accent);
        app.Resources["BrushPrimaryActionHover"] = Brush(p.AccentStrong);
        app.Resources["BrushPrimaryActionPressed"] = Brush(PressedAccent(p)); // 2026-10-18: нажатая темнее наведения
        app.Resources["BrushPrimaryActionForeground"] = Brush(p.AccentForeground);

        // 2026-10-22, брендбук: у брендовой темы галочка CheckBox — Golden Light с галочкой Deep Night (контраст 9,7:1), а не синяя.
        // 2026-10-22 (аудит новой сборки, П3): то же для ВСЕХ тем и для радиокнопок/переключателей — раньше в «Контрастной»,
        // «Классической» и др. они брали системный акцент Windows (бирюзовый/синий). Цвет — акцент темы, значок — текст на акценте
        // (в «NUR CRM» и «Классической» жёлтый с тёмным, в «Графите» нейтральный).
        foreach (var st in new[] { "", "PointerOver", "Pressed" })
        {
            var fill = st == "" ? p.Accent : st == "PointerOver" ? p.AccentStrong : PressedAccent(p);
            app.Resources["CheckBoxCheckBackgroundFillChecked" + st] = Brush(fill);
            app.Resources["CheckBoxCheckBackgroundStrokeChecked" + st] = Brush(fill);
            app.Resources["CheckBoxCheckGlyphForegroundChecked" + st] = Brush(p.AccentForeground);
            app.Resources["RadioButtonOuterEllipseCheckedFill" + st] = Brush(fill);
            app.Resources["RadioButtonOuterEllipseCheckedStroke" + st] = Brush(fill);
            app.Resources["RadioButtonCheckGlyphFill" + st] = Brush(p.AccentForeground);
            app.Resources["RadioButtonCheckGlyphStroke" + st] = Brush(p.AccentForeground);
            app.Resources["ToggleSwitchFillOn" + st] = Brush(fill);
            app.Resources["ToggleSwitchStrokeOn" + st] = Brush(fill);
            app.Resources["ToggleSwitchKnobFillOn" + st] = Brush(p.AccentForeground);
            app.Resources["SliderTrackValueFill" + st] = Brush(fill); // 2026-11-21 (обход кассы, № 20)
            app.Resources["SliderThumbBackground" + st] = Brush(fill);
        }

        app.Resources["BrushWindowBackdrop"] = backdrop;
        app.Resources["BrushOrnamentBand"] = band;
        app.Resources["OrnamentBandHeight"] = bandHeight;
    }

    /// <summary>Узор темы для экрана покупателя (2026-09-30, владелец: «экран покупателя тоже
    /// в национальный вид»). part: bg, panel, elevated, soft, accent — плитки; band — полоса.
    /// null — у темы нет орнамента (или своя тема, или режим слабого компьютера).</summary>
    public static IBrush? GetOrnamentBrush(string? themeId, bool dark, string part)
    {
        if (UserPreferences.Instance.LowPerformanceMode || CustomThemeStore.Find(themeId) is not null
            || Resolve(themeId).Ornament is not { } name)
            return null;
        var file = $"{name}-{part}-{(dark ? "dark" : "light")}.png";
        if (part != "band")
            return Tiled(file);
        return LoadOrnament(file) is { } strip
            ? new ImageBrush(strip)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                DestinationRect = new RelativeRect(0, 0, strip.Size.Width / 2, strip.Size.Height / 2, RelativeUnit.Absolute),
            }
            : null;
    }

    /// <summary>Плитка узора как кисть «замощением»; null — картинки нет.</summary>
    private static ImageBrush? Tiled(string file) =>
        LoadOrnament(file) is { } tile
            ? new ImageBrush(tile)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                DestinationRect = new RelativeRect(0, 0, tile.Size.Width, tile.Size.Height, RelativeUnit.Absolute),
            }
            : null;

    private static Bitmap? LoadOrnament(string file)
    {
        if (OrnamentCache.TryGetValue(file, out var cached))
            return cached;
        Bitmap? bitmap = null;
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://NurMarketKassa.Avalonia/Assets/Themes/{file}"));
            bitmap = new Bitmap(stream);
        }
        catch
        {
            // нет картинки — тема остаётся без узора, но с цветами
        }
        OrnamentCache[file] = bitmap;
        return bitmap;
    }

    /// <summary>Успех / предупреждение / ошибка своей темы: основной цвет, мягкий фон (тот же цвет,
    /// разбавленный цветом панели) и точки статуса в шапке.</summary>
    private static void ApplyStatusColors(Application app, CustomThemeColors c, Palette p)
    {
        var dark = Luminance(ParseColor(p.Panel)) < 0.35;
        void Set(string? hex, string key, string softKey, string? statusKey)
        {
            if (hex is null)
                return;
            app.Resources[key] = Brush(hex);
            app.Resources[softKey] = Brush(Mix(hex, p.Panel, dark ? 0.78 : 0.86));
            if (statusKey is not null)
                app.Resources[statusKey] = Brush(hex);
        }

        Set(c.Success, "BrushSuccess", "BrushSuccessSoft", "BrushUiStatusOk");
        Set(c.Warning, "BrushWarning", "BrushWarningSoft", "BrushUiStatusWarn");
        Set(c.Danger, "BrushDanger", "BrushDangerSoft", null);
    }

    // ------------------------------------------------------------------ свои темы

    /// <summary>Цвета состояний встроенных тем (Themes/AppThemeLight.axaml, AppThemeDark.axaml) —
    /// от них отталкивается редактор, пока своя тема их не переопределила.</summary>
    private static (string Success, string Warning, string Danger) BaseStatus(bool dark) =>
        dark ? ("#34D399", "#D7BA7D", "#F14C4C") : ("#047857", "#B45309", "#B91C1C");

    /// <summary>Встроенная тема + свои цвета → полная тема. Из девяти ключевых цветов выводятся
    /// все остальные оттенки: рамки и мягкие фоны — смешением панели с текстом, «сильный» и
    /// «мягкий» акцент — смешением акцента с чёрным/белым и панелью, цена на плитке — акцент,
    /// доведённый до читаемого контраста. Так тема из девяти цветов не распадается на
    /// разнобой, а каждый выведенный цвет остаётся в согласии с остальными.</summary>
    private static Skin BuildCustomSkin(CustomThemeDefinition def)
    {
        var baseSkin = Resolve(def.BaseThemeId);
        var radius = def.CornerRadius is { } r ? Math.Clamp(r, 0, 24) : (double?)null;
        return baseSkin with
        {
            Light = BuildCustomPalette(baseSkin.Light, def.Light, dark: false),
            Dark = BuildCustomPalette(baseSkin.Dark, def.Dark, dark: true),
            ButtonRadius = radius ?? baseSkin.ButtonRadius,
            CardRadius = radius is { } rr ? Math.Round(rr * 1.3) : baseSkin.CardRadius,
            FontSize = def.FontSize is { } f ? Math.Clamp(f, 12, 18) : baseSkin.FontSize,
        };
    }

    private static Palette BuildCustomPalette(Palette b, CustomThemeColors o, bool dark)
    {
        var window = o.Background ?? b.Window;
        var panel = o.Panel ?? b.Panel;
        var text = o.Text ?? b.Text;
        var p = b with { Window = window };

        if (o.Background is not null)
            p = p with { SurfaceSubtle = Mix(panel, window, 0.5) };

        if (o.Panel is not null)
        {
            p = p with
            {
                Panel = panel, WindowAlt = panel, PanelElevated = dark ? Mix(panel, "#FFFFFF", 0.04) : panel,
                TileBg = panel, Input = panel, InputAlt = Mix(panel, window, 0.5),
                PanelSoft = Mix(panel, text, 0.08), Border = Mix(panel, text, 0.18), BorderStrong = Mix(panel, text, 0.36),
                TileBorder = Mix(panel, text, 0.12), TabBg = Mix(panel, text, 0.08), TabBgHover = Mix(panel, text, 0.14),
                SurfaceSubtle = Mix(panel, window, 0.5),
            };
        }

        if (o.Text is not null)
            p = p with { Text = text, TextMuted = Mix(text, panel, 0.22), Money = text, Stock = Mix(text, panel, 0.3) };

        if (o.TextSoft is not null)
            p = p with { TextSoft = o.TextSoft, Meta = o.TextSoft };

        if (o.Accent is not null)
        {
            var accent = o.Accent;
            var strong = dark ? Mix(accent, "#FFFFFF", 0.14) : Mix(accent, "#000000", 0.16);
            p = p with
            {
                Accent = accent, AccentStrong = strong, AccentSoft = Mix(accent, panel, dark ? 0.72 : 0.84),
                TabBgSelected = accent, TabBorderSelected = strong, Focus = accent,
                Price = Readable(accent, p.TileBg, text, 4.5), // 2026-10-27 (аудит редакторов, С-9): цена — текст, нужен AA (было 3,0)
                AccentForeground = o.AccentText ?? BestTextOn(accent),
            };
        }

        if (o.AccentText is not null)
            p = p with { AccentForeground = o.AccentText };

        return p;
    }

    /// <summary>Ключевые цвета, как они выглядят сейчас (свои поверх базовых) — для полей редактора.</summary>
    public static CustomThemeColors GetEffectiveColors(CustomThemeDefinition def, bool dark)
    {
        var palette = dark ? BuildCustomSkin(def).Dark : BuildCustomSkin(def).Light;
        var o = def.ColorsFor(dark);
        var status = BaseStatus(dark);
        return new CustomThemeColors
        {
            Accent = palette.Accent,
            AccentText = palette.AccentForeground,
            Background = palette.Window,
            Panel = palette.Panel,
            Text = palette.Text,
            TextSoft = palette.TextSoft,
            Success = o.Success ?? status.Success,
            Warning = o.Warning ?? status.Warning,
            Danger = o.Danger ?? status.Danger,
        };
    }

    /// <summary>Ключевые цвета встроенной темы — «сбросить к базовой» и подсказки редактора.</summary>
    public static CustomThemeColors GetBaseColors(string baseThemeId, bool dark) =>
        GetEffectiveColors(new CustomThemeDefinition { BaseThemeId = baseThemeId }, dark);

    /// <summary>Ключевые цвета любой темы — встроенной или своей — для светлого или тёмного
    /// варианта (2026-09-28). Экран покупателя красится ими, когда в его настройках выбраны цвета
    /// «как тема кассы»: вариант у него свой (Настройки → Монитор → «Тема»), поэтому брать готовые
    /// кисти из ресурсов программы нельзя — там всегда вариант самой кассы.</summary>
    public static CustomThemeColors GetThemeColors(string? themeId, bool dark) =>
        CustomThemeStore.Find(themeId) is { } custom
            ? GetEffectiveColors(custom, dark)
            : GetBaseColors(Normalize(themeId), dark);

    /// <summary>Смесь двух цветов (t = 0 — первый, 1 — второй), для оттенков экрана покупателя.</summary>
    public static string MixHex(string hexA, string hexB, double t) => Mix(hexA, hexB, t);

    public static double GetBaseCornerRadius(string baseThemeId) => Resolve(baseThemeId).ButtonRadius;

    public static double GetBaseFontSize(string baseThemeId) => Resolve(baseThemeId).FontSize;

    /// <summary>Контраст двух цветов по WCAG (1…21).</summary>
    public static double Contrast(string hexA, string hexB)
    {
        var la = Luminance(ParseColor(hexA));
        var lb = Luminance(ParseColor(hexB));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static Color ParseColor(string hex) => Color.TryParse(hex, out var c) ? c : Colors.Magenta;

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static string Mix(string hexA, string hexB, double t)
    {
        var a = ParseColor(hexA);
        var b = ParseColor(hexB);
        byte M(byte x, byte y) => (byte)Math.Clamp(Math.Round(x + (y - x) * t), 0, 255);
        return $"#{M(a.R, b.R):X2}{M(a.G, b.G):X2}{M(a.B, b.B):X2}";
    }

    /// <summary>2026-10-18: цвет нажатой главной кнопки — темнее акцента: продолжение шага «акцент → наведение» (×1,6),
    /// если наведение темнее (светлые темы), иначе (в тёмных темах наведение светлее) — акцент на 14 % темнее.
    /// Если надпись на нём читается хуже, чем на самом акценте (и хуже 4,5:1), — остаётся цвет наведения.</summary>
    private static string PressedAccent(Palette p)
    {
        var hoverDarker = Luminance(ParseColor(p.AccentStrong)) < Luminance(ParseColor(p.Accent));
        var pressed = hoverDarker ? Mix(p.Accent, p.AccentStrong, 1.6) : Mix(p.Accent, "#000000", 0.14);
        var floor = Math.Min(4.5, Contrast(p.Accent, p.AccentForeground));
        return Contrast(pressed, p.AccentForeground) >= floor ? pressed : p.AccentStrong;
    }

    private static string BestTextOn(string background) =>
        Contrast(background, "#FFFFFF") >= Contrast(background, "#111111") ? "#FFFFFF" : "#111111";

    /// <summary>Цвет, доведённый смешением с цветом текста до нужного контраста на фоне.</summary>
    private static string Readable(string color, string background, string text, double minContrast)
    {
        for (var t = 0.0; t <= 1.0; t += 0.1)
        {
            var candidate = Mix(color, text, t);
            if (Contrast(candidate, background) >= minContrast)
                return candidate;
        }
        return text;
    }

    /// <summary>Цвет-образец для карточки темы в Маркетплейсе.</summary>
    public static string? GetAccentHex(string themeId)
    {
        if (CustomThemeStore.Find(themeId) is { } custom)
            return BuildCustomSkin(custom).Light.Accent;
        return Skins.TryGetValue(themeId ?? string.Empty, out var skin) ? skin.Light.Accent : null;
    }

    /// <summary>Цвета для мини-предпросмотра в галерее тем. Граница плитки идёт отдельно:
    /// у «Контрастной» плитка белая на белом фоне, и без её собственной чёрной рамки
    /// предпросмотр выглядел бы пустым квадратом.</summary>
    public static (string Window, string Tile, string TileBorder, string Accent, string Text)? GetPreview(string themeId, bool dark)
    {
        Skin? skin = CustomThemeStore.Find(themeId) is { } custom ? BuildCustomSkin(custom)
            : Skins.TryGetValue(themeId ?? string.Empty, out var builtIn) ? builtIn : null;
        if (skin is null)
            return null;

        var p = dark ? skin.Dark : skin.Light;
        return (p.Window, p.TileBg, p.TileBorder, p.Accent, p.Text);
    }

    /// <summary>Приводит сохранённый в настройках id к существующему. В user-settings.json у
    /// работающих касс остались снятые темы ("gold", "navy", "glass"…) — без приведения в
    /// галерее не подсвечивалась бы ни одна карточка.</summary>
    public static string Normalize(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && (Skins.ContainsKey(themeId) || CustomThemeStore.Find(themeId) is not null)
            ? themeId
            : "classic";

    private static Skin Resolve(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && Skins.TryGetValue(themeId, out var skin)
            ? skin
            : Skins["classic"];

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}
