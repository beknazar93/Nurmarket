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
    // 2026-12-13: из Latest* 1.18.7 убраны упоминания Android — касса для Android в этот выпуск не входит (терминалы — мобильная программа).
    // 2026-12-13: к 1.18.7 — ещё 2 пункта в конце всех Latest* (купоны, учёт мяса по тушам); AndroidLatest* не менялись.
    // 2026-12-12: 1.18.7 (тестовый выпуск Android) — списки Latest*/AndroidLatest* заменены на изменения после 1.18.6: тариф «Старт» и платные модули Маркетплейса, «Доп. функции» убраны, компактная «Приёмка», сенсорный режим владельца, до 3 сотрудников на «Старте», «По категориям», APK по архитектурам, быстрее каталог, исправления; в AndroidLatest* — без сенсорного режима владельца.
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
        "Тариф «Старт» — самый минимум: На тарифе «Старт» в программе только самое нужное для продажи. Всё остальное подключается платными модулями в Маркетплейсе. Неподключённое скрыто из меню, склада и настроек.",
        "Модули подключаются после оплаты: Модуль включается после оплаты. Подключить его может владелец или администратор. Оплатить можно по QR прямо в программе: покажем сумму и до какого числа действует модуль, после оплаты он включится сам.",
        "Каждая функция — своей плиткой в Маркетплейсе: Пункта «Доп. функции» больше нет: каждая функция стала отдельной плиткой в Маркетплейсе с описанием, инструкцией и демонстрацией.",
        "Компактная «Приёмка»: В «Приёмке» параметры собраны в панель «Параметры ▾», строки товаров идут в одну линию: на экране помещается больше.",
        "Сенсорный режим программы владельца: Программа владельца удобнее на сенсорном экране: крупные кнопки и отступы.",
        "Сотрудники на «Старте»: На тарифе «Старт» можно добавить до 3 сотрудников.",
        "Функции «Старта» ещё 30 дней: У действующих клиентов «Старта» ревизия, перемещение, аналитика склада, срок годности, архив, дубли и варианты, массовая загрузка, сотрудники и доступы, проверка цены и «Отложить» работают ещё 30 дней после обновления. Уже настроенные весы, экран покупателя, принтер этикеток и выгрузка в 1С продолжают работать.",
        "Переключатель «По категориям» в каталоге: В каталоге кассы есть переключатель «По категориям»: товары можно смотреть по группам.",
        "Каталог загружается быстрее: Каталог товаров на кассе открывается и обновляется быстрее.",
        "Исправления: Исправлено окно просмотра чека.",
        "Скидочные купоны: владелец или администратор выпускает купоны на процент или сумму со сроком действия, кассир применяет их при оплате. Подключается в Маркетплейсе.",
        "Учёт мяса по тушам: приход туши, разделка на категории с точным распределением цены, списание при продаже, прибыль и остаток по каждой туше. Данные хранятся на этом компьютере. Включается в Маркетплейсе на тарифе «Стандарт».",
    ];

    public static readonly string[] LatestKy =
    [
        "«Старт» тарифи — эң минимум: «Старт» тарифинде программада сатуу үчүн эң керектүүсү гана бар. Калганынын баары Маркетплейстеги акы төлөнүүчү модулдар менен кошулат. Кошулбаганы менюдан, кампадан жана жөндөөлөрдөн жашырылган.",
        "Модулдар төлөмдөн кийин кошулат: Модуль төлөмдөн кийин күйгүзүлөт. Аны ээси же администратор кошо алат. Төлөмдү QR аркылуу түз эле программада жасаса болот: сумманы жана модуль качанга чейин иштээрин көрсөтөбүз, төлөгөндөн кийин ал өзү күйөт.",
        "Ар бир функция — Маркетплейсте өз плиткасы менен: «Кошумча функциялар» пункту жок: ар бир функция Маркетплейсте сүрөттөмөсү, колдонмосу жана көрсөтмөсү бар өзүнчө плитка болду.",
        "Ыкчам «Кабыл алуу»: «Кабыл алууда» параметрлер «Параметрлер ▾» панелине чогултулду, товар саптары бир сызыкка жайгашты: экранга көбүрөөк батат.",
        "Ээсинин программасынын сенсордук режими: Ээсинин программасы сенсордук экранда ыңгайлуураак: чоң баскычтар жана боштуктар.",
        "«Старт» тарифинде кызматкерлер: «Старт» тарифинде 3 кызматкерге чейин кошууга болот.",
        "«Старт» функциялары дагы 30 күн: «Старт» учурдагы кардарларында ревизия, жылдыруу, кампа аналитикасы, жарамдуулук мөөнөтү, архив, кайталанмалар жана варианттар, массалык жүктөө, кызматкерлер жана жеткиликтүүлүк, бааны текшерүү жана «Кийинкиге калтыруу» жаңыртуудан кийин дагы 30 күн иштейт. Мурда жөнгө салынган тараза, сатып алуучунун экраны, этикетка принтери жана 1С'ке чыгаруу иштей берет.",
        "Каталогдо «Категориялар боюнча» которгучу: Кассанын каталогунда «Категориялар боюнча» которгучу бар: товарларды топтор боюнча көрсө болот.",
        "Каталог тезирээк жүктөлөт: Кассадагы товарлар каталогу тезирээк ачылат жана жаңыланат.",
        "Оңдоолор: Чекти карап чыгуу терезеси оңдолду.",
        "Арзандатуу купондору: ээси же администратор пайызга же суммага мөөнөтү менен купон чыгарат, кассир аны төлөмдө колдонот. Маркетплейсте кошулат.",
        "Этти туша боюнча эсептөө: тушаны кабыл алуу, баасын так бөлүштүрүп категорияларга бөлүү, сатканда эсептен чыгаруу, ар бир туша боюнча пайда жана калдык. Маалымат ушул компьютерде сакталат. Маркетплейсте «Стандарт» тарифинде күйгүзүлөт.",
    ];

    public static readonly string[] LatestEn =
    [
        "The “Start” plan is the bare minimum: On the “Start” plan the program has only what is needed to sell. Everything else is added with paid modules in the Marketplace. Anything not connected is hidden from the menu, the warehouse and the settings.",
        "Modules connect after payment: A module is turned on after payment. The owner or an administrator can connect it. You can pay by QR right in the program: we show the amount and the date the module is valid until, and after payment it turns on by itself.",
        "Every feature has its own tile in the Marketplace: The “Extra features” item is gone: every feature is now a separate tile in the Marketplace with a description, instructions and a demonstration.",
        "Compact “Receiving”: In “Receiving” the options are gathered in a “Options ▾” panel and product rows sit on one line, so more fits on the screen.",
        "Touch mode in the owner program: The owner program is easier to use on a touch screen: larger buttons and spacing.",
        "Employees on “Start”: On the “Start” plan you can add up to 3 employees.",
        "Start features for 30 more days: For existing “Start” customers, stock count, transfers, warehouse analytics, expiry dates, archive, duplicates and variants, bulk import, staff and access, price check and “Hold” keep working for 30 days after the update. Scales, customer display, label printer and 1C export that were already set up keep working.",
        "“By categories” switch in the catalog: The till catalog has a “By categories” switch: products can be browsed by group.",
        "The catalog loads faster: The product catalog on the till opens and refreshes faster.",
        "Fixes: The receipt viewing window is fixed.",
        "Discount coupons: the owner or an administrator issues percentage or amount coupons with an expiry date, and the cashier applies them at payment. Connected in the Marketplace.",
        "Meat accounting by carcass: carcass receiving, cutting into categories with exact cost split, write-off on sale, profit and remaining stock for each carcass. Data is kept on this computer. Turned on in the Marketplace on the “Standard” plan.",
    ];

    public static readonly string[] LatestTr =
    [
        "«Başlangıç» tarifesi — asgari düzey: «Başlangıç» tarifesinde programda yalnızca satış için gerekenler bulunur. Geri kalan her şey Pazaryeri'ndeki ücretli modüllerle eklenir. Bağlanmamış olanlar menüden, depodan ve ayarlardan gizlenir.",
        "Modüller ödemeden sonra bağlanır: Modül ödemeden sonra açılır. Onu sahip veya yönetici bağlayabilir. Doğrudan programda QR ile ödeyebilirsiniz: tutarı ve modülün hangi tarihe kadar geçerli olduğunu gösteririz, ödemeden sonra kendiliğinden açılır.",
        "Her özellik Pazaryeri'nde kendi karosunda: «Ek özellikler» maddesi kaldırıldı: her özellik artık Pazaryeri'nde açıklama, kullanım talimatı ve gösterimi olan ayrı bir karo.",
        "Kompakt «Mal kabul»: «Mal kabul»de ayarlar «Ayarlar ▾» paneline toplandı, ürün satırları tek çizgide: ekrana daha fazlası sığar.",
        "Sahip programında dokunmatik mod: Sahip programı dokunmatik ekranda daha rahat: daha büyük düğmeler ve boşluklar.",
        "«Başlangıç»ta çalışanlar: «Başlangıç» tarifesinde 3 çalışana kadar eklenebilir.",
        "Start özellikleri 30 gün daha: Mevcut «Başlangıç» müşterilerinde sayım, transfer, depo analitiği, son kullanma tarihi, arşiv, tekrarlar ve varyantlar, toplu yükleme, personel ve erişim, fiyat sorgulama ve «Beklet» güncellemeden sonra 30 gün daha çalışır. Önceden kurulmuş tartı, müşteri ekranı, etiket yazıcısı ve 1C aktarımı çalışmaya devam eder.",
        "Katalogda «Kategorilere göre» anahtarı: Kasa kataloğunda «Kategorilere göre» anahtarı var: ürünler gruplara göre görüntülenebilir.",
        "Katalog daha hızlı yüklenir: Kasadaki ürün kataloğu daha hızlı açılır ve yenilenir.",
        "Düzeltmeler: Fiş görüntüleme penceresi düzeltildi.",
        "İndirim kuponları: sahip veya yönetici, son kullanma tarihli yüzde ya da tutar kuponu oluşturur; kasiyer ödemede uygular. Marketplace'ten eklenir.",
        "Karkas bazında et takibi: karkas kabulü, maliyeti tam bölerek kategorilere ayırma, satışta düşme, her karkas için kâr ve kalan. Veriler bu bilgisayarda saklanır. «Standart» tarifesinde Marketplace'ten açılır.",
    ];

    public static readonly string[] LatestUz =
    [
        "«Start» tarifi — eng kam imkoniyat: «Start» tarifida dasturda faqat sotish uchun zarur narsalar bor. Qolgan hamma narsa Marketpleysdagi pullik modullar bilan ulanadi. Ulanmagani menyudan, ombordan va sozlamalardan yashirilgan.",
        "Modullar to'lovdan keyin ulanadi: Modul to'lovdan keyin yoqiladi. Uni egasi yoki administrator ulashi mumkin. To'lovni to'g'ridan-to'g'ri dasturda QR orqali qilish mumkin: summani va modul qaysi sanagacha amal qilishini ko'rsatamiz, to'lovdan keyin u o'zi yoqiladi.",
        "Har bir funksiya — Marketpleysda o'z plitkasi bilan: «Qo'shimcha funksiyalar» bandi olib tashlandi: har bir funksiya Marketpleysda tavsif, yo'riqnoma va namoyishi bor alohida plitka bo'ldi.",
        "Ixcham «Qabul qilish»: «Qabul qilish»da parametrlar «Parametrlar ▾» panelida jamlandi, tovar qatorlari bir chiziqda: ekranga ko'proq sig'adi.",
        "Egasi dasturida sensorli rejim: Egasi dasturi sensorli ekranda qulayroq: yirik tugmalar va oraliqlar.",
        "«Start»da xodimlar: «Start» tarifida 3 tagacha xodim qo'shish mumkin.",
        "Start funksiyalari yana 30 kun: Mavjud «Start» mijozlarida inventarizatsiya, ko'chirish, ombor tahlili, yaroqlilik muddati, arxiv, takrorlar va variantlar, ommaviy yuklash, xodimlar va ruxsatlar, narxni tekshirish va «Kechiktirish» yangilanishdan keyin yana 30 kun ishlaydi. Oldin sozlangan tarozi, xaridor ekrani, yorliq printeri va 1C ga eksport ishlashda davom etadi.",
        "Katalogda «Kategoriyalar bo'yicha» almashtirgich: Kassa katalogida «Kategoriyalar bo'yicha» almashtirgichi bor: tovarlarni guruhlar bo'yicha ko'rish mumkin.",
        "Katalog tezroq yuklanadi: Kassadagi tovarlar katalogi tezroq ochiladi va yangilanadi.",
        "Tuzatishlar: Chekni ko'rish oynasi tuzatildi.",
        "Chegirma kuponlari: egasi yoki administrator foizli yoki summali, muddatli kupon chiqaradi, kassir uni to'lovda qo'llaydi. Marketpleysda ulanadi.",
        "Go'shtni tusha bo'yicha hisoblash: tushani qabul qilish, narxni aniq bo'lib toifalarga ajratish, sotuvda hisobdan chiqarish, har bir tusha bo'yicha foyda va qoldiq. Ma'lumot shu kompyuterda saqlanadi. «Standart» tarifida Marketpleysda yoqiladi.",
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
        "Тариф «Старт» — самый минимум: На тарифе «Старт» в программе только самое нужное для продажи. Всё остальное подключается платными модулями в Маркетплейсе. Неподключённое скрыто из меню, склада и настроек.",
        "Модули подключаются после оплаты: Модуль включается после оплаты. Подключить его может владелец или администратор.",
        "Каждая функция — своей плиткой в Маркетплейсе: Пункта «Доп. функции» больше нет: каждая функция стала отдельной плиткой в Маркетплейсе с описанием, инструкцией и демонстрацией.",
        "Компактная «Приёмка»: В «Приёмке» параметры собраны в панель «Параметры ▾», строки товаров идут в одну линию: на экране помещается больше.",
        "Сотрудники на «Старте»: На тарифе «Старт» можно добавить до 3 сотрудников.",
        "Переключатель «По категориям» в каталоге: В каталоге кассы есть переключатель «По категориям»: товары можно смотреть по группам.",
        "Android: APK под каждую архитектуру: Для Android теперь есть отдельные APK под 64-битные (arm64-v8a) и 32-битные (armeabi-v7a, например Sunmi T2 Mini) устройства. Касса сама выбирает подходящий файл при обновлении; общий APK остаётся.",
        "Каталог загружается быстрее: Каталог товаров на кассе открывается и обновляется быстрее.",
        "Исправления: На Android исправлена сумма строки в корзине. Исправлено окно просмотра чека.",
    ];

    public static readonly string[] AndroidLatestKy =
    [
        "«Старт» тарифи — эң минимум: «Старт» тарифинде программада сатуу үчүн эң керектүүсү гана бар. Калганынын баары Маркетплейстеги акы төлөнүүчү модулдар менен кошулат. Кошулбаганы менюдан, кампадан жана жөндөөлөрдөн жашырылган.",
        "Модулдар төлөмдөн кийин кошулат: Модуль төлөмдөн кийин күйгүзүлөт. Аны ээси же администратор кошо алат.",
        "Ар бир функция — Маркетплейсте өз плиткасы менен: «Кошумча функциялар» пункту жок: ар бир функция Маркетплейсте сүрөттөмөсү, колдонмосу жана көрсөтмөсү бар өзүнчө плитка болду.",
        "Ыкчам «Кабыл алуу»: «Кабыл алууда» параметрлер «Параметрлер ▾» панелине чогултулду, товар саптары бир сызыкка жайгашты: экранга көбүрөөк батат.",
        "«Старт» тарифинде кызматкерлер: «Старт» тарифинде 3 кызматкерге чейин кошууга болот.",
        "Каталогдо «Категориялар боюнча» которгучу: Кассанын каталогунда «Категориялар боюнча» которгучу бар: товарларды топтор боюнча көрсө болот.",
        "Android: ар бир архитектура үчүн APK: Android үчүн 64-биттик (arm64-v8a) жана 32-биттик (armeabi-v7a, мисалы Sunmi T2 Mini) түзмөктөргө өзүнчө APK бар. Жаңыртууда касса ылайыктуу файлды өзү тандайт; жалпы APK да калат.",
        "Каталог тезирээк жүктөлөт: Кассадагы товарлар каталогу тезирээк ачылат жана жаңыланат.",
        "Оңдоолор: Androidде себеттеги саптын суммасы оңдолду. Чекти карап чыгуу терезеси оңдолду.",
    ];

    public static readonly string[] AndroidLatestEn =
    [
        "The “Start” plan is the bare minimum: On the “Start” plan the program has only what is needed to sell. Everything else is added with paid modules in the Marketplace. Anything not connected is hidden from the menu, the warehouse and the settings.",
        "Modules connect after payment: A module is turned on after payment. The owner or an administrator can connect it.",
        "Every feature has its own tile in the Marketplace: The “Extra features” item is gone: every feature is now a separate tile in the Marketplace with a description, instructions and a demonstration.",
        "Compact “Receiving”: In “Receiving” the options are gathered in a “Options ▾” panel and product rows sit on one line, so more fits on the screen.",
        "Employees on “Start”: On the “Start” plan you can add up to 3 employees.",
        "“By categories” switch in the catalog: The till catalog has a “By categories” switch: products can be browsed by group.",
        "Android: a separate APK for each architecture: Android now has separate APKs for 64-bit (arm64-v8a) and 32-bit (armeabi-v7a, for example Sunmi T2 Mini) devices. The till picks the right file by itself when updating; the universal APK stays.",
        "The catalog loads faster: The product catalog on the till opens and refreshes faster.",
        "Fixes: On Android the line total in the basket is fixed. The receipt viewing window is fixed.",
    ];

    public static readonly string[] AndroidLatestTr =
    [
        "«Başlangıç» tarifesi — asgari düzey: «Başlangıç» tarifesinde programda yalnızca satış için gerekenler bulunur. Geri kalan her şey Pazaryeri'ndeki ücretli modüllerle eklenir. Bağlanmamış olanlar menüden, depodan ve ayarlardan gizlenir.",
        "Modüller ödemeden sonra bağlanır: Modül ödemeden sonra açılır. Onu sahip veya yönetici bağlayabilir.",
        "Her özellik Pazaryeri'nde kendi karosunda: «Ek özellikler» maddesi kaldırıldı: her özellik artık Pazaryeri'nde açıklama, kullanım talimatı ve gösterimi olan ayrı bir karo.",
        "Kompakt «Mal kabul»: «Mal kabul»de ayarlar «Ayarlar ▾» paneline toplandı, ürün satırları tek çizgide: ekrana daha fazlası sığar.",
        "«Başlangıç»ta çalışanlar: «Başlangıç» tarifesinde 3 çalışana kadar eklenebilir.",
        "Katalogda «Kategorilere göre» anahtarı: Kasa kataloğunda «Kategorilere göre» anahtarı var: ürünler gruplara göre görüntülenebilir.",
        "Android: her mimari için ayrı APK: Android için artık 64 bit (arm64-v8a) ve 32 bit (armeabi-v7a, örneğin Sunmi T2 Mini) cihazlara ayrı APK'lar var. Kasa güncellerken uygun dosyayı kendisi seçer; genel APK de kalır.",
        "Katalog daha hızlı yüklenir: Kasadaki ürün kataloğu daha hızlı açılır ve yenilenir.",
        "Düzeltmeler: Android'de sepetteki satır tutarı düzeltildi. Fiş görüntüleme penceresi düzeltildi.",
    ];

    public static readonly string[] AndroidLatestUz =
    [
        "«Start» tarifi — eng kam imkoniyat: «Start» tarifida dasturda faqat sotish uchun zarur narsalar bor. Qolgan hamma narsa Marketpleysdagi pullik modullar bilan ulanadi. Ulanmagani menyudan, ombordan va sozlamalardan yashirilgan.",
        "Modullar to'lovdan keyin ulanadi: Modul to'lovdan keyin yoqiladi. Uni egasi yoki administrator ulashi mumkin.",
        "Har bir funksiya — Marketpleysda o'z plitkasi bilan: «Qo'shimcha funksiyalar» bandi olib tashlandi: har bir funksiya Marketpleysda tavsif, yo'riqnoma va namoyishi bor alohida plitka bo'ldi.",
        "Ixcham «Qabul qilish»: «Qabul qilish»da parametrlar «Parametrlar ▾» panelida jamlandi, tovar qatorlari bir chiziqda: ekranga ko'proq sig'adi.",
        "«Start»da xodimlar: «Start» tarifida 3 tagacha xodim qo'shish mumkin.",
        "Katalogda «Kategoriyalar bo'yicha» almashtirgich: Kassa katalogida «Kategoriyalar bo'yicha» almashtirgichi bor: tovarlarni guruhlar bo'yicha ko'rish mumkin.",
        "Android: har bir arxitektura uchun APK: Android uchun endi 64-bitli (arm64-v8a) va 32-bitli (armeabi-v7a, masalan Sunmi T2 Mini) qurilmalarga alohida APK bor. Yangilashda kassa mos faylni o'zi tanlaydi; umumiy APK ham qoladi.",
        "Katalog tezroq yuklanadi: Kassadagi tovarlar katalogi tezroq ochiladi va yangilanadi.",
        "Tuzatishlar: Androidda savatdagi qator summasi tuzatildi. Chekni ko'rish oynasi tuzatildi.",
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
