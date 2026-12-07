namespace NurMarketKassa.Services;

/// <summary>Краткое описание изменений ТЕКУЩЕЙ версии — показывается кассиру один раз
/// в окне "Что нового" после того, как касса обновилась (см. UserPreferences.LastSeenAppVersion),
/// и используется как текст релиза при публикации на GitHub.
/// ВАЖНО: перед каждым релизом содержимое <see cref="Latest"/> (и переводов) полностью ЗАМЕНЯЕТСЯ
/// на изменения именно этой версии — не дописывается поверх старых пунктов. История прошлых версий
/// не нужна здесь: она уже есть в самих релизах на GitHub, а этот список — только "что нового прямо
/// сейчас". 2026-09-07: список показывается на языке интерфейса (ru/ky/en/tr/uz, см.
/// <see cref="LatestForCurrentLanguage"/>) — раньше при кыргызском интерфейсе заголовок был
/// кыргызским, а сами пункты русскими.</summary>
public static class AppChangelog
{
    // 2026-12-07: к 1.18.6 перед выпуском — ещё 7 пунктов в конце всех Latest* (сумма кассы наверху, отмена актов сервером, быстрая приёмка и консигнация на сервере, закупки, модули в Маркетплейсе, права сотрудников); в AndroidLatest* — про права.
    // 2026-12-07: 1.18.6 (обычный выпуск для клиентов) — списки Latest*/AndroidLatest* заменены на изменения после 1.18.5: долг без чека и «Оплатить долг суммой», значок «i» и бейдж PLU, фильтры и общие шаблоны ценников, «Все шрифты»; в AndroidLatest* — первые два.
    // 2026-12-07: 1.18.5 (обычный выпуск для клиентов) — списки Latest*/AndroidLatest* заменены на изменения после 1.18.4: чек с неизвестным исходом, понятные ошибки, способ оплаты долга, ревизия вслепую, заказ по минимуму, быстрая приёмка, отмена актов, консигнация, мастер, жёлтый акцент «Сенсорного»; в AndroidLatest* — первые три.
    // 2026-12-06: 1.18.4 (обычный выпуск для клиентов) — пункты тестовых 1.18.0–1.18.3 во всех Latest*/AndroidLatest* заменены сводным списком от 1.17.99.
    // 2026-12-04: к 1.18.2 — пункт «Доделки после проверки» сверху всех Latest* (исправления по живой проверке перед выпуском).
    // 2026-12-04: к 1.18.2 — ещё 9 пунктов сверху Latest* (проверка магазина, акт списания, действия над товарами, фото, короткая форма, избранное владельца,
    // памятка входа, «сообщить об ошибке», маленькие экраны в приёмке). AndroidLatest* не менялись: на Android эти окна не проверялись.
    // 2026-12-03: к 1.18.2 — ещё 6 пунктов сверху Latest* (долг на «Старте», своя экранная клавиатура, одна «Печать» и «Ценники на полки», окно «Весы», поиск без подвисаний, исправления фоновых чеков).
    // 2026-12-03: 1.18.2 — ещё 7 пунктов сверху Latest* (проверка цены, цена в чеке, приём в «Закупках», скидка из файла, отложенный чек, двойное нажатие, возврат без связи).
    // 2026-12-03: к 1.18.2 — пункт «Оплата не ждёт сервер» сверху всех Latest* и AndroidLatest* (оплата общая с Android).
    // 2026-12-03: 1.18.2 переделана — «Оплата моментальная: чек уходит на сервер в фоне» вместо «2 секунд»; добавлены «В тарифе «Стандарт» открыто всё», «Изменить товар прямо из приёмки», «Колокольчик уведомлений в программе владельца» (Android — оплата и «Стандарт»).
    // 2026-12-02: к 1.18.1 — ещё 2 пункта сверху всех Latest* («Сенсорный режим и маленькие экраны», «Лёгкий интерфейс»); ниже — «Редактор товарного чека: отступы» (3 пункта в сумме; Android не затрагивают).
    // 2026-12-02: к 1.18.1 — пункт «Редактор товарного чека: отступы сверху и снизу» сверху всех Latest* (Android не затрагивает).
    // 2026-12-01: к 1.18.0 добавлены ещё 3 пункта (QR электронного чека картинкой, настройки QR и страница «Печать», отступы чека) — сверху всех Latest* на 3 пункта больше.
    // 2026-12-01: к 1.18.0 добавлены ещё 3 пункта (Выход мяса — итог прихода до копейки, руководство по весам, предоплата долга нал/безнал) — сверху всех Latest* 15 пунктов, сверху AndroidLatest* — 4.
    // 2026-12-01: к 1.18.0 добавлены пункты «Бейдж кассира (QR для входа)» (печать A4/лента, PDF, картинка в буфер) и «Страницы функций в Маркетплейсе» — сверху всех Latest* 12 пунктов, сверху AndroidLatest* — 4.
    // 2026-11-30: к 1.18.0 добавлено 3 пункта (срок подписки → экран входа, весы по тарифам, новые филиалы через техподдержку) — теперь сверху всех Latest* 10 пунктов, сверху AndroidLatest* — 4.
    // 2026-11-29: 1.18.0 (обычный выпуск для клиентов) — сверху всех Latest* 7 пунктов (сенсорный режим, удаление из корзины, весовой со скидкой 100 %, отправка на весы — в программе владельца, автоотправка на весы, вид магазина с сайта, обновление на Linux), сверху AndroidLatest* — 3 (весовой со скидкой, корзина, вид магазина).
    // 2026-11-29: 1.17.99 — сверху всех Latest* 11 пунктов (ценники и этикетки без обрезки, скорость печати, редактор ценников, штрихкоды, PLU в каталоге, безнал в отчётах смены, автозакрытие смены 23:59, экраны моноблоков, поставщики без интернета, возвраты/смена/долги, программа легче), сверху AndroidLatest* — 7 кассовых (без редактора, скорости, экранов, «легче»).
    // 2026-11-27: 1.17.98 (обычный выпуск для клиентов) — сверху всех Latest* 7 пунктов (избранные первой группой, кнопка «Ценники» в приёмке, аналитика товаров у владельца, редактор ценников в «Стандарте», история чеков со своими продажами, вход по бейджу со сканера, мелочи), сверху AndroidLatest* — 3 кассовых (избранные, история чеков, бейдж).
    // 2026-11-27: 1.17.97 (обычный выпуск для клиентов) — сверху всех Latest* 5 пунктов (каталог по категориям, смена кассира и вход по скану QR-бейджа, подключение телефона-сканера, смена компании без «Access denied», ценники: ошибка «Печать на A4» и рамка), сверху AndroidLatest* — 3 кассовых (каталог, бейдж, ценники).
    // 2026-11-27: 1.17.96 (обычный выпуск для клиентов) — сверху всех Latest* 4 пункта (смешанная оплата без связи и ложные аварии, вход по QR-бейджу, редактор ценников и штрихкодов, исправления: расход в «Просмотре смены», экран покупателя, «Тех поддержка», «Возврат», Диктор), сверху AndroidLatest* — 4 кассовых (смешанная оплата, QR-бейдж, редактор ценников, исправления без «Тех поддержки» и Диктора).
    // 2026-11-27: 1.17.95 (обычный выпуск для клиентов) — сверху всех Latest* 12 пунктов (акции, бот-продавец и торг, ремонт, чек по ссылке и QR, 1С и «под ключ», рассылка и ЭСФ, Нур-советник, Маркетплейс, точность возвратов, закрытие смены, удобство и вид, исправления и скорость), сверху AndroidLatest* — 5 кассовых (акции, чек и QR, точность, закрытие смены, удобство).
    // 2026-11-22: 1.17.94 (обычный выпуск для клиентов) — сверху всех Latest* 6 пунктов (печать этикетки, галочки в «Товарах», вид «Список/Плитки» в «Штрихкодах», приёмка «Убрать»/Ctrl+Z, остаток в минусе, «Смета»/«Прокат» и иконки Маркетплейса), сверху AndroidLatest* — первые пять.
    // 2026-11-22: 1.17.93 (обычный выпуск для клиентов) — сверху всех Latest* 6 пунктов (приёмка: категория и единица, штрихкод, срок годности и партия, загрузка накладной, штрихкоды и ценники, весы и настройки), сверху AndroidLatest* — первые пять.
    // 2026-11-21: 1.17.92 (обычный выпуск для клиентов) — сверху всех Latest* 8 пунктов (продажа без остатка, товар без цены, весовые этикетки и «Весы», приёмка и ценники, сенсорный экран, касса без «Сотрудников»/«ИИ», Rongta и надёжность, тарифы и Базар), сверху AndroidLatest* — первые пять.
    // 2026-11-21: 1.17.91 (тестовый канал) — сверху всех Latest* 8 пунктов (смета, массовая загрузка, дубли и варианты, фото товара, накладные, сферы/налоги/заказы, вид и экраны, тариф и вход), сверху AndroidLatest* — первые пять.
    // 2026-11-20: 1.17.90 (тестовый канал) — сверху всех Latest* 5 пунктов (импорт прайсов автозапчастей, чек, один аккаунт, закрытие установщиком, ценники), сверху AndroidLatest* — первые два.
    // 2026-11-20: 1.17.89 (тестовый канал) — сверху всех Latest* 3 пункта (Автозапчасти: аналоги, поиск и оплата, окна и меню), сверху AndroidLatest* — первые два.
    // 2026-11-20: 1.17.88 (тестовый канал) — сверху всех Latest* 8 пунктов (табель, подписка, чеки старше 7 суток, склад, Автозапчасти, малые экраны, разделы владельца, исправления), сверху AndroidLatest* — 4 общих.
    // 2026-12-03: к 1.18.2 добавлен пункт «Запомнить последний поиск» (первым во всех Latest*).
    // 2026-12-03: к 1.18.2 — пункт «Рассрочка — по виду магазина» (второй в Latest*, первый в AndroidLatest*); уточнены пункты о долге, своей клавиатуре и поиске.
    // 2026-12-03: к 1.18.2 — 3 пункта сверху всех Latest* (подвисания на слабых моноблоках, проверка версии без перезапуска, подсказка поиска); без обещания, что зависание у клиента устранено.
    // 2026-12-03: к 1.18.2 — пункт об исправлениях живой проверки (своя клавиатура, приёмка, Enter «в долг», история долга, настройки) сверху всех Latest*; в AndroidLatest* — про историю долга.
    // 2026-12-04: к 1.18.2 — 5 пунктов сверху всех Latest* (запросы Нур Советника, приёмка, накопитель сканов, смена в 23:59 без «ОК», мелкие исправления живой проверки); в AndroidLatest* — первый.
    // 2026-12-04: к 1.18.2 — пункт «Простая касса» сверху всех Latest*; AndroidLatest* не менялись: на Android этого вида нет.
    // 2026-12-04: 1.18.2 перед тестовым выпуском — порядок пунктов для кассира (сначала оплата, «Стандарт», «Простая касса», долг на «Старте»);
    // убраны «Доделки после проверки» и «Мелкие исправления» (правки ещё не выходивших функций, клиенту не нужны).
    // 2026-12-04: 1.18.3 (тестовый выпуск) — сверху всех Latest* 7 пунктов («Своё»/«Мини» — только купленное, «Хозмаг»/«Электроника» с сайта, «Без категории»,
    // процент бонусов, настройки без повторов, остаток публикаций витрины, подписи по виду магазина); в AndroidLatest* — 5 общих.
    public static readonly string[] Latest =
    [
        "Долг без чека и оплата долга суммой: Долг, перенесённый из другой программы без чека, теперь виден в «Оплате долга» строкой «Долг без чека (перенос)». Если на сервере долг клиента больше, чем по чекам в списке, или есть только долг без чека, появляется кнопка «Оплатить долг суммой»: введите всю сумму или часть, сервер сам распределит её от старых долгов к новым. Если сервер такую оплату не принимает, касса пишет не брать деньги и принять долг на сайте NurCRM.",
        "Значок «i» и номер PLU в каталоге: На плитке товара значок «i» («Подробнее») больше не закрывает бейдж «PLU» и значок «Весовой»: они стоят рядом.",
        "Фильтры в печати ценников и этикеток: В печати ценников и этикеток, в «Штрихкодах» и в «Ценниках на полки» появились фильтры как на складе: «Единица продажи» (Весовые, Штучные, Поштучно из упаковки) и «Наличие» (Заканчивается, Нет в наличии). Отобранные товары можно добавить в список разом («Добавить все», до 1000 за раз).",
        "Единые шаблоны ценников: Отдельного окна «Массовая печать ценников» больше нет: его виды (простой, со штрихкодом, «Акция», подробный, с QR, «Хозтовары») стали готовыми шаблонами общего редактора, а «Печать» печатает выбранный шаблон — рабочий, быстрый по галочкам, готовый или свой. Ваш прежний свой шаблон ценника перенесён в «Мои шаблоны» («Мой ценник (из прежнего окна)»). В новых шаблонах нет цветной заливки «Акции», строки категории и цены за упаковку.",
        "Все шрифты в редакторе этикеток: В редакторе есть список «Все шрифты: размер, жирный, курсив»: все тексты этикетки настраиваются в одном месте, включая цифры под штрихкодом и крупный номер ПЛУ.",
        "Сумма кассы наверху: В Маркетплейсе есть функция «Сумма кассы наверху»: на главном экране видно, сколько наличных сейчас в ящике. Бесплатно, по умолчанию выключена.",
        "Отмена актов списания и пересчёта: Такой акт теперь отменяет сам сервер. Отменить можно в течение 7 дней после проведения.",
        "Быстрая приёмка на сервере: «Быстрая приёмка» записывается на сервер и видна на сайте и на других кассах.",
        "Консигнация: Консигнационные приходы отмечаются на сервере, а проданное, где это возможно, считается по партиям.",
        "Закупки: «Заказ по минимуму» быстрее находит поставщиков. Оплата поставщику не из смены записывается в кассу компании.",
        "Модули в Маркетплейсе: Видно, что делает каждый модуль и сколько он стоит в месяц. Подключить модуль может владелец или администратор, после окна с ценой.",
        "Права сотрудников: Владелец может точнее настроить права сотрудника. Если действие запрещено, касса пишет, какого права не хватает.",
    ];

    public static readonly string[] LatestKy =
    [
        "Чексиз карыз жана карызды сумма менен төлөө: Башка программадан чексиз которулуп келинген карыз эми «Карызды төлөөдө» «Чексиз карыз (которуп келинген)» деген сап менен көрүнөт. Сервердеги кардардын карызы тизмедеги чектерден көп болсо же чексиз карыз гана болсо, «Карызды сумма менен төлөө» баскычы чыгат: бардык сумманы же бир бөлүгүн жазыңыз, сервер аны эски карыздардан жаңыларына карай өзү бөлөт. Сервер мындай төлөмдү кабыл албаса, касса акчаны албай, карызды NurCRM сайтынан кабыл алууну жазат.",
        "Каталогдогу «i» белгиси жана PLU номери: Товардын плиткасында «i» белгиси («Толугураак») эми «PLU» белгисин жана «Салмактуу» белгисин жаппайт: алар жанаша турат.",
        "Баа белгилерин жана этикеткаларды басуудагы чыпкалар: Баа белгилерин жана этикеткаларды басууда, «Штрихкоддордо» жана «Текчелерге баа белгилеринде» кампадагыдай чыпкалар пайда болду: «Сатуу бирдиги» (Салмактуу, Даана, Таңгактан даана менен) жана «Бар-жогу» (Түгөнүп баратат, Калдыкта жок). Тандалган товарларды тизмеге бир жолу кошсо болот («Баарын кошуу», бир жолуда 1000ге чейин).",
        "Баа белгилеринин бирдиктүү шаблондору: «Баа белгилерин массалык басып чыгаруу» деген өзүнчө терезе эми жок: анын түрлөрү (жөнөкөй, штрихкоддуу, «Акция», толук, QR менен, «Чарба буюмдары») жалпы редактордун даяр шаблондоруна айланды, ал эми «Басуу» тандалган шаблонду басат — иштөөчү, белгилер боюнча тез, даяр же өзүңүздүкү. Мурунку өз баа белгиңиздин шаблону «Менин шаблондорум» бөлүмүнө которулду («Менин баа белгим (мурунку терезеден)»). Жаңы шаблондордо «Акциянын» түстүү фону, категория сабы жана таңгактын баасы жок.",
        "Этикетка редакторундагы бардык шрифттер: Редактордо «Бардык шрифттер: өлчөм, калың, курсив» тизмеси бар: этикетканын бардык тексттери бир жерден жөндөлөт, анын ичинде штрихкоддун астындагы сандар жана чоң ПЛУ номери.",
        "Кассадагы сумма жогоруда: Маркетплейсте «Кассадагы сумма жогоруда» функциясы бар: башкы экранда азыр тартмада канча накталай акча бар экени көрүнөт. Акысыз, адегенде өчүк турат.",
        "Эсептен чыгаруу жана кайра саноо актыларын жокко чыгаруу: Мындай актыны эми сервер өзү жокко чыгарат. Өткөрүлгөндөн кийин 7 күндүн ичинде жокко чыгарса болот.",
        "Тез кабыл алуу серверде: «Тез кабыл алуу» серверге жазылат жана сайтта, башка кассаларда көрүнөт.",
        "Консигнация: Консигнациялык кирешелер серверде белгиленет, ал эми сатылганы мүмкүн болгон жерде партиялар боюнча эсептелет.",
        "Сатып алуулар: «Минимум боюнча буйрутма» жеткирүүчүлөрдү тезирээк табат. Сменадан тышкары жеткирүүчүгө төлөм компаниянын кассасына жазылат.",
        "Маркетплейстеги модулдар: Ар бир модул эмне кыларын жана айына канча турарын көрүүгө болот. Модулду ээси же администратор баасы көрсөтүлгөн терезеден кийин туташтыра алат.",
        "Кызматкерлердин укуктары: Ээси кызматкердин укуктарын так жөндөй алат. Аракетке тыюу салынса, касса кайсы укук жетишпей турганын жазат.",
    ];

    public static readonly string[] LatestEn =
    [
        "Debt without a receipt and paying a debt by amount: A debt transferred from another program without a receipt is now visible in “Debt payment” as the row “Debt without a receipt (transferred)”. If the client's debt on the server is larger than the receipts in the list cover, or there is only a debt without a receipt, the “Pay the debt by amount” button appears: enter the whole amount or a part, and the server applies it from the oldest debts to the newest. If the server does not accept such a payment, the till says not to take the money and to accept the debt on the NurCRM site.",
        "The “i” icon and the PLU number in the catalog: On a product tile the “i” (“Details”) icon no longer covers the “PLU” badge or the “Weighed” label: they now stand side by side.",
        "Filters in price tag and label printing: Price tag and label printing, “Barcodes” and “Shelf price tags” now have the same filters as the warehouse: “Sale unit” (Weighed, Piece items, Single pieces from a pack) and “Stock” (Running low, Out of stock). The filtered products can be added to the list at once (“Add all”, up to 1000 at a time).",
        "One set of price tag templates: The separate “Bulk price tag printing” window is gone: its styles (simple, with barcode, “Promo”, detailed, with QR, “Hardware”) became ready templates of the single editor, and “Print” prints the chosen template: the working one, quick by ticks, a ready one or your own. Your previous own price tag template was moved to “My templates” (“My price tag (from the old window)”). The new templates have no coloured “Promo” background, no category line and no price per pack.",
        "All fonts in the label editor: The editor has an “All fonts: size, bold, italic” list: every text on the label is set in one place, including the digits under the barcode and the large PLU number.",
        "Cash in the till at the top: The Marketplace has the “Cash in the till at the top” feature: the main screen shows how much cash is in the drawer right now. Free, off by default.",
        "Cancelling write-off and recount documents: The server itself now cancels such a document. It can be cancelled within 7 days of posting.",
        "Quick receiving on the server: “Quick receiving” is recorded on the server and is visible on the website and on other tills.",
        "Consignment: Consignment receipts are marked on the server, and what has been sold is counted by batches where possible.",
        "Purchases: “Order up to minimum” finds suppliers faster. A supplier payment not made from a shift is recorded in the company cashbox.",
        "Modules in the Marketplace: You can see what each module does and how much it costs per month. The owner or an administrator can connect a module, after a window showing the price.",
        "Employee permissions: The owner can set an employee's permissions more precisely. If an action is forbidden, the till says which permission is missing.",
    ];

    public static readonly string[] LatestTr =
    [
        "Fişsiz borç ve borcu tutarla ödeme: Başka bir programdan fişsiz aktarılan borç artık «Borç ödemesi»nde «Fişsiz borç (aktarılan)» satırı olarak görünür. Müşterinin sunucudaki borcu listedeki fişlerin toplamından büyükse veya yalnızca fişsiz borç varsa «Borcu tutarla öde» düğmesi çıkar: tutarın tamamını veya bir kısmını girin, sunucu eski borçlardan yeniye doğru kendisi dağıtır. Sunucu bu ödemeyi kabul etmezse kasa parayı almamanızı ve borcu NurCRM sitesinde almanızı yazar.",
        "Katalogda «i» simgesi ve PLU numarası: Ürün karosunda «i» («Ayrıntılar») simgesi artık «PLU» rozetini ve «Tartılı» etiketini kapatmıyor: yan yana duruyorlar.",
        "Fiyat etiketi ve etiket yazdırmada filtreler: Fiyat etiketi ve etiket yazdırmada, «Barkodlar»da ve «Raf fiyat etiketleri»nde depodaki gibi filtreler var: «Satış birimi» (Tartılı, Adetli, Paketten tek tek) ve «Stok» (Tükenmek üzere, Stokta yok). Süzülen ürünler listeye tek seferde eklenebilir («Tümünü ekle», bir seferde en fazla 1000).",
        "Tek fiyat etiketi şablonları: Ayrı «Toplu fiyat etiketi yazdırma» penceresi kaldırıldı: oradaki türler (basit, barkodlu, «Kampanya», ayrıntılı, QR'lı, «Hırdavat») ortak düzenleyicinin hazır şablonları oldu; «Yazdır» seçilen şablonu basar: çalışan, işaretlere göre hızlı, hazır veya kendinizinki. Eski kendi fiyat etiketi şablonunuz «Şablonlarım»a taşındı («Fiyat etiketim (eski pencereden)»). Yeni şablonlarda renkli «Kampanya» zemini, kategori satırı ve paket fiyatı yoktur.",
        "Etiket düzenleyicide tüm yazılar: Düzenleyicide «Tüm yazılar: boyut, kalın, italik» listesi var: etiketteki bütün metinler tek yerden ayarlanır; barkodun altındaki rakamlar ve büyük PLU numarası da dahil.",
        "Kasadaki tutar üstte: Marketplace'te «Kasadaki tutar üstte» özelliği var: ana ekranda çekmecede şu anda ne kadar nakit olduğu görünür. Ücretsizdir, varsayılan olarak kapalıdır.",
        "Fire ve sayım belgelerinin iptali: Bu belgeyi artık sunucunun kendisi iptal eder. İşlendikten sonra 7 gün içinde iptal edilebilir.",
        "Hızlı mal kabul sunucuda: «Hızlı mal kabul» sunucuya yazılır; sitede ve diğer kasalarda görünür.",
        "Konsinyasyon: Konsinye girişleri sunucuda işaretlenir; satılan miktar, mümkün olan yerde partilere göre hesaplanır.",
        "Satın alma: «Minimuma göre sipariş» tedarikçileri daha hızlı bulur. Vardiya dışından yapılan tedarikçi ödemesi şirket kasasına yazılır.",
        "Marketplace modülleri: Her modülün ne yaptığı ve aylık ücreti görünür. Modülü sahip veya yönetici, fiyatın gösterildiği pencereden sonra bağlayabilir.",
        "Personel yetkileri: Sahip, bir çalışanın yetkilerini daha ayrıntılı ayarlayabilir. İşlem yasaksa kasa hangi yetkinin eksik olduğunu yazar.",
    ];

    public static readonly string[] LatestUz =
    [
        "Cheksiz qarz va qarzni summa bilan to'lash: Boshqa dasturdan cheksiz ko'chirilgan qarz endi «Qarz to'lovi»da «Cheksiz qarz (ko'chirilgan)» qatori bo'lib ko'rinadi. Mijozning serverdagi qarzi ro'yxatdagi cheklardan katta bo'lsa yoki faqat cheksiz qarz bo'lsa, «Qarzni summa bilan to'lash» tugmasi chiqadi: summaning hammasini yoki bir qismini kiriting, server uni eski qarzlardan yangisiga qarab o'zi taqsimlaydi. Server bunday to'lovni qabul qilmasa, kassa pulni olmaslikni va qarzni NurCRM saytida qabul qilishni yozadi.",
        "Katalogdagi «i» belgisi va PLU raqami: Tovar plitkasida «i» («Batafsil») belgisi endi «PLU» belgisini va «Tortiladigan» yozuvini yopmaydi: ular yonma-yon turadi.",
        "Narx yorlig'i va yorliq chop etishda filtrlar: Narx yorlig'i va yorliq chop etishda, «Shtrix-kodlar»da va «Peshtaxta narx yorliqlari»da ombordagidek filtrlar paydo bo'ldi: «Sotish birligi» (Vaznli, Donali, Qadoqdan donalab) va «Mavjudlik» (Tugab bormoqda, Mavjud emas). Saralangan tovarlarni ro'yxatga birdaniga qo'shish mumkin («Hammasini qo'shish», bir safarda 1000 tagacha).",
        "Yagona narx yorlig'i shablonlari: Alohida «Narx yorliqlarini ommaviy chop etish» oynasi endi yo'q: undagi turlar (oddiy, shtrix-kodli, «Aksiya», batafsil, QR bilan, «Xo'jalik tovarlari») yagona muharrirning tayyor shablonlariga aylandi, «Chop etish» esa tanlangan shablonni chop etadi: ishchi, belgilar bo'yicha tezkor, tayyor yoki o'zingizniki. Avvalgi o'z narx yorlig'i shabloningiz «Mening shablonlarim»ga ko'chirildi («Mening narx yorlig'im (oldingi oynadan)»). Yangi shablonlarda «Aksiya»ning rangli foni, turkum qatori va qadoq narxi yo'q.",
        "Yorliq muharririda barcha shriftlar: Muharrirda «Barcha shriftlar: o'lcham, qalin, kursiv» ro'yxati bor: yorliqdagi barcha matnlar bir joydan sozlanadi, shu jumladan shtrix-kod ostidagi raqamlar va katta PLU raqami.",
        "Kassadagi summa tepada: Marketpleysda «Kassadagi summa tepada» funksiyasi bor: bosh ekranda hozir qutida qancha naqd pul borligi ko'rinadi. Bepul, boshida o'chirilgan.",
        "Hisobdan chiqarish va qayta sanash dalolatnomalarini bekor qilish: Bunday dalolatnomani endi serverning o'zi bekor qiladi. O'tkazilgandan keyin 7 kun ichida bekor qilish mumkin.",
        "Tezkor qabul serverda: «Tezkor qabul» serverga yoziladi va saytda hamda boshqa kassalarda ko'rinadi.",
        "Konsignatsiya: Konsignatsiya kirimlari serverda belgilanadi, sotilgani esa imkoni bor joyda partiyalar bo'yicha hisoblanadi.",
        "Xaridlar: «Minimum bo'yicha buyurtma» yetkazib beruvchilarni tezroq topadi. Smenadan tashqari yetkazib beruvchiga to'lov kompaniya kassasiga yoziladi.",
        "Marketpleysdagi modullar: Har bir modul nima qilishi va oyiga qancha turishi ko'rinadi. Modulni egasi yoki administrator narx ko'rsatilgan oynadan keyin ulashi mumkin.",
        "Xodimlar huquqlari: Egasi xodim huquqlarini aniqroq sozlashi mumkin. Amal taqiqlangan bo'lsa, kassa qaysi huquq yetishmasligini yozadi.",
    ];

    // 2026-10-05, владелец: «описание андройд выводи на андройд … не смешивай описание». На Android окно
    // «Касса обновлена» показывало пункты десктопа («на вашем компьютере», «сведения о компьютере») —
    // у Android свой список, тот же, что в выпуске Nurmarket-Android.
    // 2026-11-05: 1.17.76 (добавка 2, под сервер ceba67c) — сверху всех Latest* и AndroidLatest* пункты «Возврат долгового чека», «Приход, чек и ошибки сервера», «Округление весовых как на сервере».
    // 2026-11-05: 1.17.76 (добавка) — сверху всех Latest* пункты «Весы: единица суммы в штрихкоде» и «Внешние сервисы», сверху AndroidLatest* — «Внешние сервисы».
    // 2026-11-06: 1.17.77 (добавка) — первым пунктом всех Latest* и AndroidLatest* «Загрузка каталога» (срочный фикс Б-1).
    // 2026-11-06: 1.17.77 (добавка 3, тестовый канал) — после пункта «Загрузка каталога» в Latest*: приёмка без связи, «Неотправленное», защита входа, возврат долгового чека, окно оплаты, быстрее запуск, картинки/ИИ, наценка приёмки, программа владельца; в AndroidLatest* — первые шесть.
    // 2026-11-19: 1.17.87 (бывшая 2.0.0, добавка) — вторым пунктом всех Latest* «Новый вид кассы» и «Маркетплейс» (окно оплаты, плитки, чек; ссылка «Открыть на сайте»).
    // 2026-11-19: 1.17.87 (бывшая 2.0.0, тестовый канал; номер 2.0 отложен решением владельца) — сверху всех Latest* 16 пунктов (главный экран, дизайн, ошибки, весы CAS/Масса-К, автоотправка, перенос из 1С и др., офлайн, возвраты, отчёты, eKassa, доступы, слоты, поддержка, Ремонт/Trade-in, Электроника/строймаркет, Xprinter), сверху AndroidLatest* — 10 общих.
    // 2026-11-13: 1.17.86 (тестовый канал) — сверху всех Latest* 17 пунктов (остаток «приход в пути», карточки и счётчик штрихкодов, названия и тип 07 Rongta, весы Rongta/Штрих РС-200, продажа ниже закупки, лента main/changes и ETag, серийные номера и гарантия, упаковки строймаркета, слоты устройств, Ремонт и Trade-in, мастер Xprinter, возвраты и журнал смены, внешний вид, массовая загрузка, сферы), сверху AndroidLatest* — 8 общих.
    // 2026-11-11: 1.17.85 — срочное исправление: сверху всех Latest* 7 пунктов (приём товара: ошибка 1.17.82–1.17.84, ввод и скан, повторный скан и черновик, возвраты, окна, правка штрихкода, филиал), сверху AndroidLatest* — 3 общих.
    // 2026-11-09: 1.17.84 — сверху всех Latest* 4 пункта (приёмка: названия и источники, «Недостаточно прав», редактор этикетки в «Старт», размеры этикеток), сверху AndroidLatest* — 2 общих.
    // 2026-11-08: 1.17.83 (тестовый) — сверху всех Latest* 8 пунктов (табель, рабочее время кассиров, «WA» в долгах, согласия и сообщения, витрина, вид магазина под замком, замер скорости и «Своё», отклик касаний Android), сверху AndroidLatest* — 5 общих.
    // 2026-11-07: 1.17.82 (тестовый) — сверху всех Latest* 5 пунктов (упаковки в приёмке, точечное обновление товара, Склад → Приёмка, колонка «Наименование» в накладной, цена Rongta), сверху AndroidLatest* — 4 общих.
    // 2026-11-07: 1.17.81 — сверху всех Latest* 11 пунктов (цена приёмки, весы РС-200, цены выше 9999,99, главная касса, удаление товара, «№», Маркетплейс, печать и PDF, этикетки размеров, память, запуск), сверху AndroidLatest* — 8 общих.
    // 2026-11-06: 1.17.79 — сверху всех Latest* 10 пунктов (суммы в программе владельца, оплата долга, ревизия, прокат, смена, запуск и поиск, склад, весы РС-200, программа владельца, просроченный товар), сверху AndroidLatest* — 7 общих.
    // 2026-11-06: 1.17.78 — сверху всех Latest* 7 пунктов (этикетки размеров, весы Штрих РС-200, экран не «прыгает», Склад: код/штрихкод, возврат долгового чека, надёжность, PIN при запуске), сверху AndroidLatest* — 4 общих.
    // 2026-11-06: 1.17.77 — сверху всех Latest* и AndroidLatest* пункт «Исправлено по независимому аудиту» (аудит №5), в AndroidLatest* ещё «Android».
    // 2026-11-05: 1.17.76 — сверху всех Latest* (Windows) добавлено 10 пунктов (безопасные данные, защита денег и время сервера, антифрод и PIN старшего, чек в Telegram, просрочка, закупки и цены, «Пересчёт дня» и сверка выписки, память владельца, дизайн, скорость), сверху всех AndroidLatest* — 5 (Android, деньги, просрочка, дизайн, скорость).
    // 2026-11-05: 1.17.75 — сверху всех Latest* (Windows) добавлен пункт «Склад и печать стали аккуратнее» (аудит №3, добивка: Т3-06, Т3-08, Т3-10…Т3-12, Т3-15, С2-26, С2-28, С2-29, С2-31, С2-34, С2-39, С2-43, Н-7, Н-8, Д-6, Д-9).
    // 2026-11-05: 1.17.75 — сверху всех AndroidLatest* добавлен пункт «Сохранение файлов на Android» (А3-05 добивка, А3-10).
    // 2026-11-05: 1.17.75 — сверху всех AndroidLatest* добавлен пункт «Android-касса стала спокойнее» (аудит №3: А3-01…А3-06, А3-12).
    // 2026-11-05: 1.17.75 — сверху всех Latest* (Windows) добавлены 4 пункта: тихое закрытие и память, владелец (фильтры, диктор, ожидание сервера, язык), язык ИИ-звонка, команды языка Нур Советника (аудит №3).
    // 2026-11-05: 1.17.75 — сверху всех Latest*/AndroidLatest* добавлен пункт «Накладная на возврат поставщику» (печать, PDF, Word, Excel; на Android «Печать» сохраняет PDF).
    // 2026-11-05: 1.17.75 — сверху всех Latest* (Windows) добавлены 2 пункта про «Инвестиции и окупаемость» (даты вложений, один срок окупаемости, товар не во «Вложено», ведомость выплат).
    // 2026-11-03: 1.17.75 — сверху всех Latest* (Windows) добавлены 2 пункта «Деньги на медленном сервере» и «X-отчёт, история чеков без связи, неясный возврат» (аудит №3, Д3-01…Д3-05).
    // 2026-11-03: 1.17.75 — сверху всех Latest* (Windows) добавлены 2 пункта: «Удаление товара не удаляет остаток при неполном списании» и «Архив товаров грузится быстрее и отменяется» (аудит №3, Т3-01…Т3-04).
    // 2026-11-03: 1.17.74 — сверху всех Latest* добавлен пункт «Нур Советник ищет фото пачками» (память прогресса, лимит запросов, качество, описание); добавлен и в AndroidLatest* (Нур Советник есть в программе владельца на Android).
    // 2026-10-31: 1.17.70 — Latest*: сверху «Не округляем», весовые в приёмке, сверка итога накладной ИИ, документы перемещения («Создать документ»); в AndroidLatest* те же пункты (документы без печати/Word/Excel). «Воронка» только в Latest*.
    // 2026-10-31: 1.17.69 (+ «Воронка» только в Latest*, функция ПК) — сверху всех Latest*/AndroidLatest* добавлен короткий пункт про серийные ключи платных функций (перевыпуск ключей).
    // 2026-10-31: 1.17.68 приёмка — сверху Latest* добавлены «Правка накладной и Тех поддержка» и «Надёжность денег и данных»; в AndroidLatest* — их общая часть (без окна Тех поддержки и настроек владельца).
    // 2026-10-31: 1.17.68 — Latest* (Windows): сверху добавлен «Склад: «Выбрать из списка» без гигабайта памяти; заголовки «Истории списаний» не обрезаются» (стресс-тест «Главная и Товары»).
    // 2026-10-31: 1.17.68 — Latest* (Windows): сверху добавлен «Платные функции из Маркетплейса — с сервера» (ТЗ Умара: users/company/addons/, «Подключено», «Подключить»).
    // 2026-10-31: 1.17.68 + «Программа владельца: закрытые окна не остаются в памяти» (стресс-тест Продажи/Клиенты) первым пунктом всех Latest* (Windows).
    // 2026-10-30: 1.17.68 + «Сводка владельца: гонка периодов, ABC без подвисания, симулятор окупаемости» первым пунктом Latest* (стресс-тест «Отчёты и Сайт»).
    // 2026-10-30: 1.17.68 — Latest* (только Windows): сверху добавлены «Оплата долга не «зависает»» (полоса и секунды, запись после оплаты вне UI-потока) и «Приём товара: поля строки на одной линии».
    // 2026-11-03: 1.17.73 — сверху всех Latest*/AndroidLatest* добавлены 4 пункта «Медленный сервер больше не вешает кассу» (аудит «зависание при медленном сервере», срок ожидания 8 с).
    // 2026-11-02: 1.17.73 (приёмка круга 3) — сверху добавлены ещё 12 пунктов (файлы и антивирус, обмен и возврат, баллы, «Округление весовых», диктор, Excel владельца, архив товара, перемещения); остальное сохранено ниже. Android: без пунктов только для компьютера.
    // 2026-11-02: 1.17.73 — сверху добавлены изменения этой версии (смена и остаток, округление, возврат, накладная и склад, печать, сообщения, доступность); пункты 1.17.72 и старше сохранены ниже (список накопительный). Android: без программы владельца и редактора сайта.
    // 2026-11-01: 1.17.72 — сверху добавлены изменения этой версии (смена и остаток, округление чека, возврат, правка накладной, редактор сайта, настройки); пункты 1.17.71 и старше сохранены ниже (список накопительный). Android: без редактора сайта.
    // 2026-11-01: 1.17.71 — в списки Latest*/AndroidLatest* сверху добавлены изменения этой версии (деньги и возвраты, смены и офлайн, скорость, товары и склад, печать, дизайн); 12 новых пунктов 1.17.71 стоят сверху, пункты 1.17.70 и старше сохранены ниже (решение владельца: список накопительный).
    // 2026-10-30: 1.17.67 — Latest*/AndroidLatest*: пункты 1.17.66 сохранены, сверху добавлены Склад (сортировка), окна и окно оплаты, правка накладной, деньги и синхронизация, Нур Советник.
    // 2026-10-30: 1.17.66 — Latest*/AndroidLatest*: пункты 1.17.65 сохранены, сверху добавлены закупки ПР-, накладная прихода, реестр, Советник, каталог 15 тыс.
    // 2026-10-30: 1.17.65 + «Массовая загрузка быстрее» (параллельные запросы, приход пачкой по 8 строк, скорость и «Пауза») первым пунктом всех Latest*/AndroidLatest*.
    // 2026-10-30: 1.17.65 + «Надёжность» (занятый файл, двойная продажа, сессия, ярлык) первым пунктом всех Latest* (приёмка 1.17.65, важные замечания).
    // 2026-10-30: 1.17.65 + «Мастер загрузки: надёжность, права закупки» первым пунктом всех Latest*/AndroidLatest* (приёмка 1.17.65).
    // 2026-10-30: 1.17.65 + «Меньше нагрузки на процессор и батарею, установка легче на ~66 МБ» первым пунктом всех Latest*/AndroidLatest* (оптимизация кассы).
    // 2026-10-30: 1.17.65 + мастер «Массовая загрузка товаров» (столбцы, без количества, доп. штрихкоды, большие файлы) первым пунктом всех Latest*/AndroidLatest*.
    // 2026-10-30: 1.17.65 + «Поступления и партии» товара первым пунктом всех Latest*/AndroidLatest*.
    // 2026-10-30: 1.17.65 + «Тех поддержка»/разделы с блюром, окно кассы в пределах экрана, «Некорректные чеки» (кнопки по причинам) первым пунктом всех Latest*.
    // 2026-10-30: 1.17.65 + модалки всегда спереди, фон за ними размывается — первым пунктом всех Latest*/AndroidLatest* (срочный баг владельца).
    // 2026-10-29: 1.17.65 + «в долг», возврат и оплата долга без связи — первым пунктом всех Latest*/AndroidLatest* (владелец разрешил).
    // 2026-10-29: 1.17.65 — списки Latest*/AndroidLatest* заменены на изменения этой версии (офлайн и аварии, синхронизация, штрихкод, «Asu», CSV, ИИ, Linux/Mac, отчёты владельца).
    // 2026-10-29: 1.17.64 — списки Latest*/AndroidLatest* заменены на изменения этой версии (поиск, приёмка, упаковка, бонусы, зарплата, инвестиции, синхронизация).
    // 2026-10-27: интеграция итоговой 1.17.63 - добавлены пункты потоков (Советник, окно оплаты, накладные, темы сайта, смены, пачки); в Android - общие пункты оплаты, смен и этикеток.
    // 2026-10-27: Android 1.17.63 (тестовая) — общее с Windows в 1.17.63 (оплата, цены, смены, возвраты, отчёты, сканер, тёмная тема), без пунктов только для компьютера.
    // 2026-10-27: Android 1.17.62 (тестовая) — то же, что на Windows в 1.17.62, без пунктов только для компьютера (печать, второй монитор, удалённая помощь, чеки с телефона, Склад).
    // 2026-10-24: Android 1.17.60 (тестовая) — то же, что на Windows в 1.17.60, без пунктов только для компьютера (воронка, окна и панель задач, горячие клавиши, импорт) и без программы владельца.
    // 2026-10-21: Android 1.17.59 (тестовая) — то же, что на Windows в 1.17.59, без пунктов только для компьютера.
    // 2026-10-11: Android 1.17.58 (после 1.17.53 — всё, что вышло на Windows в 1.17.54–1.17.58).
    // 2026-10-05: Android 1.17.52. Без эмодзи — на Android их шрифт не рисует (снимок владельца: «Кнопка  в поиске»).
    public static readonly string[] AndroidLatest =
    [
        "Долг без чека и оплата долга суммой: Долг, перенесённый из другой программы без чека, теперь виден в «Оплате долга» строкой «Долг без чека (перенос)». Если на сервере долг клиента больше, чем по чекам в списке, или есть только долг без чека, появляется кнопка «Оплатить долг суммой»: введите всю сумму или часть, сервер сам распределит её от старых долгов к новым. Если сервер такую оплату не принимает, касса пишет не брать деньги и принять долг на сайте NurCRM.",
        "Значок «i» и номер PLU в каталоге: На плитке товара значок «i» («Подробнее») больше не закрывает бейдж «PLU» и значок «Весовой»: они стоят рядом.",
        "Права сотрудников: Владелец может точнее настроить права сотрудника. Если действие запрещено, касса пишет, какого права не хватает.",
    ];

    public static readonly string[] AndroidLatestKy =
    [
        "Чексиз карыз жана карызды сумма менен төлөө: Башка программадан чексиз которулуп келинген карыз эми «Карызды төлөөдө» «Чексиз карыз (которуп келинген)» деген сап менен көрүнөт. Сервердеги кардардын карызы тизмедеги чектерден көп болсо же чексиз карыз гана болсо, «Карызды сумма менен төлөө» баскычы чыгат: бардык сумманы же бир бөлүгүн жазыңыз, сервер аны эски карыздардан жаңыларына карай өзү бөлөт. Сервер мындай төлөмдү кабыл албаса, касса акчаны албай, карызды NurCRM сайтынан кабыл алууну жазат.",
        "Каталогдогу «i» белгиси жана PLU номери: Товардын плиткасында «i» белгиси («Толугураак») эми «PLU» белгисин жана «Салмактуу» белгисин жаппайт: алар жанаша турат.",
        "Кызматкерлердин укуктары: Ээси кызматкердин укуктарын так жөндөй алат. Аракетке тыюу салынса, касса кайсы укук жетишпей турганын жазат.",
    ];

    public static readonly string[] AndroidLatestEn =
    [
        "Debt without a receipt and paying a debt by amount: A debt transferred from another program without a receipt is now visible in “Debt payment” as the row “Debt without a receipt (transferred)”. If the client's debt on the server is larger than the receipts in the list cover, or there is only a debt without a receipt, the “Pay the debt by amount” button appears: enter the whole amount or a part, and the server applies it from the oldest debts to the newest. If the server does not accept such a payment, the till says not to take the money and to accept the debt on the NurCRM site.",
        "The “i” icon and the PLU number in the catalog: On a product tile the “i” (“Details”) icon no longer covers the “PLU” badge or the “Weighed” label: they now stand side by side.",
        "Employee permissions: The owner can set an employee's permissions more precisely. If an action is forbidden, the till says which permission is missing.",
    ];

    public static readonly string[] AndroidLatestTr =
    [
        "Fişsiz borç ve borcu tutarla ödeme: Başka bir programdan fişsiz aktarılan borç artık «Borç ödemesi»nde «Fişsiz borç (aktarılan)» satırı olarak görünür. Müşterinin sunucudaki borcu listedeki fişlerin toplamından büyükse veya yalnızca fişsiz borç varsa «Borcu tutarla öde» düğmesi çıkar: tutarın tamamını veya bir kısmını girin, sunucu eski borçlardan yeniye doğru kendisi dağıtır. Sunucu bu ödemeyi kabul etmezse kasa parayı almamanızı ve borcu NurCRM sitesinde almanızı yazar.",
        "Katalogda «i» simgesi ve PLU numarası: Ürün karosunda «i» («Ayrıntılar») simgesi artık «PLU» rozetini ve «Tartılı» etiketini kapatmıyor: yan yana duruyorlar.",
        "Personel yetkileri: Sahip, bir çalışanın yetkilerini daha ayrıntılı ayarlayabilir. İşlem yasaksa kasa hangi yetkinin eksik olduğunu yazar.",
    ];

    public static readonly string[] AndroidLatestUz =
    [
        "Cheksiz qarz va qarzni summa bilan to'lash: Boshqa dasturdan cheksiz ko'chirilgan qarz endi «Qarz to'lovi»da «Cheksiz qarz (ko'chirilgan)» qatori bo'lib ko'rinadi. Mijozning serverdagi qarzi ro'yxatdagi cheklardan katta bo'lsa yoki faqat cheksiz qarz bo'lsa, «Qarzni summa bilan to'lash» tugmasi chiqadi: summaning hammasini yoki bir qismini kiriting, server uni eski qarzlardan yangisiga qarab o'zi taqsimlaydi. Server bunday to'lovni qabul qilmasa, kassa pulni olmaslikni va qarzni NurCRM saytida qabul qilishni yozadi.",
        "Katalogdagi «i» belgisi va PLU raqami: Tovar plitkasida «i» («Batafsil») belgisi endi «PLU» belgisini va «Tortiladigan» yozuvini yopmaydi: ular yonma-yon turadi.",
        "Xodimlar huquqlari: Egasi xodim huquqlarini aniqroq sozlashi mumkin. Amal taqiqlangan bo'lsa, kassa qaysi huquq yetishmasligini yozadi.",
    ];

    public static string[] LatestForCurrentLanguage() =>
        OperatingSystem.IsAndroid()
            ? UserPreferences.Instance.Language switch
            {
                AppLanguage.Kyrgyz => AndroidLatestKy,
                AppLanguage.English => AndroidLatestEn,
                AppLanguage.Turkish => AndroidLatestTr,
                AppLanguage.Uzbek => AndroidLatestUz,
                _ => AndroidLatest,
            }
            : UserPreferences.Instance.Language switch
            {
                AppLanguage.Kyrgyz => LatestKy,
                AppLanguage.English => LatestEn,
                AppLanguage.Turkish => LatestTr,
                AppLanguage.Uzbek => LatestUz,
                _ => Latest,
            };

    public static string LatestAsBulletedText() =>
        string.Join("\n", System.Linq.Enumerable.Select(LatestForCurrentLanguage(), line => "• " + line));
}
