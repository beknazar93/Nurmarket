namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-01 (1.18.0): дополнения страницы «PLU весовых товаров в каталоге» (см. MarketplaceExtras.cs). Факты — по коду PluCatalogRules / PluBadge / CatalogPanelViewModel:
// бейдж «PLU 12» только у весового товара (кг или «Весовой») с PLU > 0; стоит на плитке «Классики» (вместо значка «Весовой»), в списке, в «Карточках», «Минимале», «Профи», «Табличной» (быстрые
// плитки), «1С» (избранные) и в быстрых товарах пустого чека; поиск — с 2 знаков, число до 5 цифр, точное совпадение PLU (не «содержит»), такой товар первым, по всему каталогу независимо от вкладки;
// включение и выключение без перезапуска (TariffGate.PacksChanged); модуль бесплатный, по умолчанию выключен, цены, остатки и весы не меняет. Кадры — 7 настоящих окон кассы
// (MarketplaceShots.PluCatalogTests.cs): «Классика» плитками на вкладке «Весовые», списком, поиск «12», карточка товара с полем PLU, «Карточки», «Минимал», вкладка «Штучные».
public static partial class MarketplaceExtras
{
    private static MarketplaceExtra PluCatalog() => new()
    {
        Tagline = T("Номер PLU — на плитке: не вспоминать, а набрать на весах", "PLU номери — плиткада: эстебей, таразада терүү эле жетет",
            "The PLU is on the tile — no need to remember it, just key it in on the scale", "PLU numarası kutucukta — hatırlamak yerine teraziye girmeniz yeterli", "PLU raqami plitkada — eslab yurmay, tarozida terasiz"),
        Facts =
        [
            T("Бейдж PLU на плитке и в списке", "PLU белгиси плиткада жана тизмеде", "PLU badge on tiles and in the list", "PLU rozeti kutucukta ve listede", "PLU belgisi plitkada va ro'yxatda"),
            T("Поиск по PLU: «12» — первым", "PLU боюнча издөө: «12» — биринчи", "Search by PLU: “12” comes first", "PLU ile arama: «12» başta çıkar", "PLU bo'yicha qidiruv: «12» birinchi"),
            T("Во всех видах кассы", "Кассанын бардык көрүнүштөрүндө", "In every till layout", "Kasanın tüm görünümlerinde", "Kassaning barcha ko'rinishlarida"),
        ],
        AutoNote = T("Работает в каталоге кассы автоматически: включили — и у весовых товаров, у которых в карточке есть PLU, сразу появляется бейдж, без перезапуска. Цены, остатки и весы не меняются.",
            "Кассанын каталогунда өзү иштейт: күйгүздүңүз — карточкасында PLU бар салмактуу товарларда белги ошол замат пайда болот, кайра күйгүзбөстөн. Баалар, калдык жана таразалар өзгөрбөйт.",
            "Works in the till catalog by itself: switch it on and weighed products that have a PLU in their card get the badge at once, no restart. Prices, stock and scales are not changed.",
            "Kasa kataloğunda kendiliğinden çalışır: açtığınızda kartında PLU olan tartılı ürünlerde rozet hemen görünür, yeniden başlatmadan. Fiyatlar, stok ve teraziler değişmez.",
            "Kassa katalogida o'zi ishlaydi: yoqdingiz — kartasida PLU bor vaznli tovarlarda belgi darrov chiqadi, qayta ishga tushirmasdan. Narx, qoldiq va tarozilar o'zgarmaydi."),
        Requirements =
        [
            T("Весовой товар: единица «кг» (или включён «Весовой товар») и номер в поле «PLU код (для весов)» карточки",
                "Салмактуу товар: бирдиги «кг» (же «Салмактуу товар» күйгүзүлгөн) жана карточканын «PLU коду (таразалар үчүн)» талаасындагы номер",
                "A weighed product: unit “kg” (or “Weighed product” switched on) and a number in the “PLU code (for scales)” field of its card",
                "Tartılı ürün: birimi «kg» (veya «Tartılı ürün» açık) ve kartındaki «PLU kodu (tartılar için)» alanında numara",
                "Vaznli tovar: birligi «kg» (yoki «Vaznli tovar» yoqilgan) va kartadagi «PLU kodi (tarozilar uchun)» maydonida raqam"),
            T("Тот же номер, что на весах: бейдж только повторяет PLU из карточки, на весы он ничего не отправляет",
                "Таразадагы номер менен бирдей: белги карточкадагы PLU'ну гана кайталайт, таразага эч нерсе жөнөтпөйт",
                "The same number as on the scale: the badge only repeats the PLU from the card and sends nothing to the scale",
                "Terazideki numarayla aynı: rozet yalnızca karttaki PLU'yu tekrarlar, teraziye hiçbir şey göndermez",
                "Tarozidagi raqam bilan bir xil: belgi kartadagi PLU ni faqat ko'rsatadi, taroziga hech narsa yubormaydi"),
            T("Включается в Маркетплейсе одной кнопкой: бесплатно, по умолчанию выключено",
                "Маркетплейстен бир баскыч менен күйгүзүлөт: акысыз, демейки өчүк",
                "Switched on in the Marketplace with one button: free, off by default",
                "Pazaryeri'nden tek düğmeyle açılır: ücretsiz, varsayılan olarak kapalı",
                "Marketpleysda bitta tugma bilan yoqiladi: bepul, odatda o'chiq"),
            T("Поиск по номеру начинается с двух знаков: для PLU от 1 до 9 набирайте с нулём («05»)",
                "Номер боюнча издөө эки белгиден башталат: 1ден 9га чейинки PLU үчүн нөл менен жазыңыз («05»)",
                "Search by number starts from two characters: for a PLU from 1 to 9 type it with a zero (“05”)",
                "Numarayla arama iki karakterden başlar: 1–9 arası PLU için başına sıfır koyun («05»)",
                "Raqam bo'yicha qidiruv ikki belgidan boshlanadi: 1 dan 9 gacha PLU uchun nol bilan yozing («05»)"),
        ],
        Related = ["module:fractional_qty", "module:scales_labels", "module:carcass_yield", "module:quick_items"], // 2026-12-01: вместо «Весы» — карточки «Весы» нет в каталоге режима кассира, блок «Похожие» терял место
        Inside =
        [
            T("Бейдж «PLU 12» рядом с фото и названием, акцентным цветом; на плитке «Классики» он стоит на месте значка «Весовой»",
                "«PLU 12» белгиси сүрөттүн жана аталыштын жанында, акцент түс менен; «Классика» плиткасында «Салмактуу» белгисинин ордунда турат",
                "A “PLU 12” badge next to the photo and name, in the accent color; on a “Classic” tile it takes the place of the “Weighed” mark",
                "«PLU 12» rozeti fotoğrafın ve adın yanında, vurgu renginde; «Klasik» kutucukta «Tartılı» işaretinin yerini alır",
                "«PLU 12» belgisi surat va nom yonida, urg'u rangida; «Klassika» plitkasida «Vaznli» belgisining o'rnida turadi"),
            T("В списке номер стоит в строке товара, сразу после названия: цена и остаток никуда не сдвигаются",
                "Тизмеде номер товардын сабында, аталыштын дароо артында турат: баа жана калдык жылбайт",
                "In the list the number sits in the product row, right after the name: the price and stock do not move",
                "Listede numara ürün satırında, adın hemen yanında durur: fiyat ve stok yerinden oynamaz",
                "Ro'yxatda raqam tovar qatorida, nomdan keyin turadi: narx va qoldiq joyidan siljimaydi"),
            T("Поиск по номеру: «12» ставит весовой товар с PLU 12 первым — по всему каталогу, на любой вкладке. Совпадение точное: «12» не найдёт PLU 120",
                "Номер боюнча издөө: «12» PLU 12 болгон салмактуу товарды биринчи коёт — бүт каталог боюнча, каалаган өтмөктө. Дал келүү так: «12» PLU 120'ну таппайт",
                "Search by number: “12” puts the weighed product with PLU 12 first — across the whole catalog, on any tab. The match is exact: “12” will not find PLU 120",
                "Numarayla arama: «12» PLU'su 12 olan tartılı ürünü başa alır — tüm katalogda, her sekmede. Eşleşme tam: «12» PLU 120'yi bulmaz",
                "Raqam bo'yicha qidiruv: «12» PLU si 12 bo'lgan vaznli tovarni birinchi qo'yadi — butun katalog bo'yicha, istalgan yorliqda. Moslik aniq: «12» PLU 120 ni topmaydi"),
            T("Во всех видах кассы: «Классика», «Табличная», «Карточки», «Минимал», «Профи» и «1С», а также в быстрых товарах пустого чека",
                "Кассанын бардык көрүнүштөрүндө: «Классика», «Таблица», «Карточкалар», «Минимал», «Профи» жана «1С», ошондой эле бош чектеги ыкчам товарларда",
                "In every till layout: “Classic”, “Table”, “Cards”, “Minimal”, “Pro” and “1C”, and also in the quick products of an empty receipt",
                "Kasanın tüm görünümlerinde: «Klasik», «Tablo», «Kartlar», «Minimal», «Profesyonel» ve «1C», ayrıca boş fişteki hızlı ürünlerde",
                "Kassaning barcha ko'rinishlarida: «Klassika», «Jadval», «Kartochkalar», «Minimal», «Professional» va «1C», shuningdek bo'sh chekdagi tezkor mahsulotlarda"),
            T("Ничего лишнего: у штучных товаров и у товаров без PLU бейджа нет, а выключили модуль — каталог ровно такой, как был",
                "Ашыкча эч нерсе жок: даана товарларда жана PLU жок товарларда белги чыкпайт, ал эми модулду өчүрсөңүз — каталог мурдагыдай болуп калат",
                "Nothing extra: piece products and products without a PLU show no badge, and with the module off the catalog is exactly as it was",
                "Gereksiz bir şey yok: adetli ürünlerde ve PLU'su olmayanlarda rozet çıkmaz, modülü kapatırsanız katalog eskisi gibi olur",
                "Ortiqcha hech narsa yo'q: donali tovarlarda va PLU siz tovarlarda belgi chiqmaydi, modulni o'chirsangiz — katalog avvalgidek bo'lib qoladi"),
            T("Номер берётся из поля «PLU код (для весов)» в карточке товара: поменяли там — бейдж обновился на плитке",
                "Номер товардын карточкасындагы «PLU коду (таразалар үчүн)» талаасынан алынат: ошол жерде өзгөрттүңүз — белги плиткада жаңыланат",
                "The number comes from the “PLU code (for scales)” field of the product card: change it there and the badge on the tile updates",
                "Numara ürün kartındaki «PLU kodu (tartılar için)» alanından alınır: orada değiştirirseniz kutucuktaki rozet güncellenir",
                "Raqam tovar kartasidagi «PLU kodi (tarozilar uchun)» maydonidan olinadi: u yerda o'zgartirdingiz — plitkadagi belgi yangilanadi"),
        ],
        Frames =
        [
            new(1, T("Вкладка «Весовые»: у товаров с PLU номер виден на плитке, рядом с фото", "«Салмактуу» өтмөгү: PLU бар товарларда номер плиткада, сүрөттүн жанында көрүнөт",
                "The “Weighed” tab: products with a PLU show the number on the tile, next to the photo", "«Tartılı» sekmesi: PLU'su olan ürünlerde numara kutucukta, fotoğrafın yanında görünür", "«Vaznli» yorlig'i: PLU si bor tovarlarda raqam plitkada, surat yonida ko'rinadi")),
            new(2, T("В списке номер стоит рядом с названием, в одной строке", "Тизмеде номер аталыштын жанында, бир сапта турат",
                "In the list the number sits next to the name, in the same row", "Listede numara adın yanında, aynı satırda durur", "Ro'yxatda raqam nomning yonida, bir qatorda turadi")),
            new(3, T("Набрали «12» — сыр с PLU 12 стоит первым в списке", "«12» терилди — PLU 12 болгон быштак тизмеде биринчи турат",
                "Typed “12” — the cheese with PLU 12 is first in the list", "«12» yazıldı — PLU'su 12 olan peynir listenin başında", "«12» terildi — PLU 12 bo'lgan pishloq ro'yxatda birinchi turadi")),
            new(4, T("Откуда номер: поле «PLU код (для весов)» в карточке товара", "Номер кайдан: товардын карточкасындагы «PLU коду (таразалар үчүн)» талаасы",
                "Where the number comes from: the “PLU code (for scales)” field in the product card", "Numara nereden: ürün kartındaki «PLU kodu (tartılar için)» alanı", "Raqam qayerdan: tovar kartasidagi «PLU kodi (tarozilar uchun)» maydoni")),
            new(5, T("Вид «Карточки»: бейдж на углу фото", "«Карточкалар» көрүнүшү: белги сүрөттүн бурчунда", "The “Cards” layout: the badge on the photo corner", "«Kartlar» görünümü: rozet fotoğrafın köşesinde", "«Kartochkalar» ko'rinishi: belgi surat burchagida")),
            new(6, T("Вид «Минимал»: тот же номер на крупной плитке", "«Минимал» көрүнүшү: ошол эле номер чоң плиткада", "The “Minimal” layout: the same number on a large tile", "«Minimal» görünümü: aynı numara büyük kutucukta", "«Minimal» ko'rinishi: xuddi shu raqam katta plitkada")),
            new(7, T("У штучных товаров бейджа нет — ничего лишнего", "Даана товарларда белги жок — ашыкча эч нерсе жок", "Piece products have no badge — nothing extra", "Adetli ürünlerde rozet yok — gereksiz bir şey yok", "Donali tovarlarda belgi yo'q — ortiqcha hech narsa yo'q")),
        ],
    };
}
