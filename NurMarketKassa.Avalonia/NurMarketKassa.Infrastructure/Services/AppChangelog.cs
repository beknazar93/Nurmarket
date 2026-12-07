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
        "Чек с неизвестным исходом: Если связь оборвалась в момент отправки чека и касса не знает, принял ли его сервер, такой чек помечается «Исход неизвестен — сверьте с сайтом» и не отправляется второй раз вслепую. Сверьте его с «Продажами» на сайте и отметьте «Проведён на сервере» или отправьте заново. При закрытии смены касса предупреждает о таких чеках и о чеках, которые сервер отклонил после оплаты: называет их число и сумму.",
        "Понятные сообщения об ошибках: В смене, оплате долга и «Некорректных чеках» вместо технического текста касса пишет, что случилось и что делать, например: нет связи или сервер не ответил вовремя. Подробности по-прежнему сохраняются в журнале для техподдержки.",
        "Оплата долга: способ оплаты: Когда в «Оплате долга» нажимаете «Оплатить» у отдельной строки (чека), касса спрашивает способ: «Наличные», «Безнал» или «Смешанно». Если список долгов не загрузился, есть кнопка «Повторить».",
        "Ревизия вслепую (по настройке): В Настройки → Операции можно включить «Ревизию вслепую». Тогда кассир при пересчёте склада не видит учётный остаток, разницу и деньги по расхождению, а остатки на вкладке «Склад» скрыты, пока идёт ревизия. Расхождения открываются после PIN или бейджа владельца либо администратора. По умолчанию выключено; настройка общая для всех касс магазина.",
        "Заказ поставщику по минимальному остатку: В «Закупках» кнопка «Ниже минимума» собирает товары, остаток которых ниже «Минимального остатка» в карточке, считает, сколько заказать до минимума, и раскладывает по поставщикам. Количество можно изменить; заказ сохраняется во вкладке «Заказы поставщикам».",
        "Быстрая приёмка одной суммой: В «Закупках» кнопка «Быстрая приёмка» записывает приход одной суммой, без строк товара: выберите поставщика, введите сумму и способ оплаты (из кассы компании, из ящика смены, частично или в долг). Остатки товаров не меняются. Документ хранится в журнале закупок на этом компьютере; долг поставщику и расход видны на всех кассах и на сайте.",
        "Отмена актов списания и ревизии: Владелец и администратор могут отменить проведённый акт списания или ревизии: касса проводит обратный акт с причиной, а исходный акт не удаляется. Если после акта товар уже продан и отмена увела бы остаток в минус, отмена не проводится — показан список таких товаров. Кассир отменять акты не может.",
        "Консигнация: товар на реализации: В «Закупках» кнопка «Консигнация» показывает товар от поставщика, взятый на реализацию: сколько получено, продано и осталось. Владелец или администратор может начислить долг поставщику за проданное по мере продажи и вернуть непроданное. Журнал консигнации хранится на этом компьютере; долг и возврат записываются на сервер.",
        "Мастер первого запуска: В конце мастера есть список «Первые 7 шагов» с галочками: вид магазина, принтер чеков, весы, три товара, учебная продажа, открытие смены и первая настоящая продажа. Пока нужное действие не сделано, главная жёлтая кнопка — само действие, а «Пропустить» — запасная.",
        "«Сенсорный» вид: жёлтый акцент: Главная кнопка («Оплатить») и выбранные вкладки в «Сенсорном» виде стали фирменного жёлтого цвета, как в остальных видах (раньше были синими).",
        "Исправления интерфейса: «Приёмка» на малом экране прячет редкие поля, чтобы поместились главные; в «Финансах» убрана вертикальная линия через «Повторить»; в боковом меню владельца на сенсорном экране есть подписи под значками; очистка памяти в программе владельца больше не прерывает ввод.",
    ];

    public static readonly string[] LatestKy =
    [
        "Натыйжасы белгисиз чек: Чек жөнөтүлүп жатканда байланыш үзүлүп, сервер аны кабыл алды-алган жокпу — касса билбей калса, мындай чекке «Натыйжасы белгисиз — сайт менен салыштырыңыз» деген белги коюлат жана ал сокур түрдө экинчи жолу жөнөтүлбөйт. Аны сайттагы «Сатуулар» менен салыштырып, «Серверде өткөрүлгөн» деп белгилеңиз же кайра жөнөтүңүз. Сменаны жапканда касса мындай чектер жана төлөмдөн кийин сервер четке каккан чектер тууралуу эскертет: алардын санын жана суммасын айтат.",
        "Түшүнүктүү ката билдирүүлөрү: Сменада, карызды төлөөдө жана «Туура эмес чектерде» техникалык текст ордуна касса эмне болгонун жана эмне кылуу керектигин жазат, мисалы: байланыш жок же сервер убагында жооп берген жок. Майда-чүйдөсү мурдагыдай эле техкызматка арналган журналда сакталат.",
        "Карызды төлөө: төлөм ыкмасы: «Карызды төлөөдө» өзүнчө саптын (чектин) жанындагы «Төлөө» баскычын бассаңыз, касса төлөм ыкмасын сурайт: «Накталай», «Накталай эмес» же «Аралаш». Карыздар тизмеси жүктөлбөсө, «Кайталоо» баскычы бар.",
        "Сокур ревизия (жөндөө боюнча): Жөндөөлөр → Операциялар бөлүмүндө «Сокур ревизияны» күйгүзсө болот. Анда кассир кампаны кайра санаганда эсептик калдыкты, айырманы жана айырма боюнча акчаны көрбөйт, ал эми «Склад» өтмөгүндөгү калдыктар ревизия жүрүп жатканда жашырылат. Айырмалар ээсинин же администратордун PIN-кодунан же бейджинен кийин ачылат. Демейде өчүк; жөндөө дүкөндүн бардык кассасында бирдей.",
        "Минималдуу калдык боюнча жеткирүүчүгө заказ: «Сатып алуулар» бөлүмүндөгү «Минимумдан төмөн» баскычы карточкадагы «Минималдуу калдыктан» аз калган товарларды чогултат, минимумга чейин канчадан заказ берүү керектигин эсептейт жана жеткирүүчүлөр боюнча бөлөт. Санын өзгөртсө болот; заказ «Жеткирүүчүлөргө заказдар» өтмөгүндө сакталат.",
        "Тез кабыл алуу бир сумма менен: «Сатып алуулар» бөлүмүндөгү «Тез кабыл алуу» баскычы кирүүнү товар саптарысыз, бир сумма менен жазат: жеткирүүчүнү тандап, сумманы жана төлөм ыкмасын киргизиңиз (компаниянын кассасынан, смена ящигинен, жарым-жартылай же карызга). Товар калдыктары өзгөрбөйт. Документ ушул компьютердеги сатып алуулар журналында сакталат; жеткирүүчүгө карыз жана чыгым бардык кассаларда жана сайтта көрүнөт.",
        "Эсептен чыгаруу жана ревизия актыларын жокко чыгаруу: Ээси жана администратор өткөрүлгөн эсептен чыгаруу же ревизия актысын жокко чыгара алат: касса себеби менен тескери акт өткөрөт, баштапкы акт өчүрүлбөйт. Актыдан кийин товар сатылып калып, жокко чыгаруу калдыкты минуска чыгарса, жокко чыгаруу өткөрүлбөйт — мындай товарлардын тизмеси көрсөтүлөт. Кассир актыларды жокко чыгара албайт.",
        "Консигнация: сатууга алынган товар: «Сатып алуулар» бөлүмүндөгү «Консигнация» баскычы жеткирүүчүдөн сатууга алынган товарды көрсөтөт: канча алынган, сатылган жана калган. Ээси же администратор сатылганы үчүн жеткирүүчүгө карызды сатылган сайын эсептей алат жана сатылбаганын кайтарат. Консигнация журналы ушул компьютерде сакталат; карыз жана кайтаруу серверге жазылат.",
        "Биринчи ишке түшүрүү устасы: Устанын аягында белгилери бар «Алгачкы 7 кадам» тизмеси бар: дүкөндүн түрү, чек принтери, таразалар, үч товар, окуу сатуусу, сменаны ачуу жана алгачкы чыныгы сатуу. Керектүү иш аткарылмайынча башкы сары баскыч — ошол иштин өзү, «Өткөрүп жиберүү» — запастагы вариант.",
        "«Сенсордук» көрүнүш: сары акцент: «Сенсордук» көрүнүштө башкы баскыч («Төлөө») жана тандалган өтмөктөр башка көрүнүштөрдөгүдөй фирмалык сары түскө өттү (мурун көк болчу).",
        "Интерфейстеги оңдоолор: Кичине экрандагы «Кабыл алууда» сейрек талаалар жашырылып, башкылары батат; «Финансыда» «Кайталоону» кесип өткөн тик сызык алынды; сенсордук экрандагы ээсинин каптал менюсунда белгилердин астында жазуулар бар; ээсинин программасында эсти тазалоо киргизүүнү бөлбөйт.",
    ];

    public static readonly string[] LatestEn =
    [
        "Receipts with an unknown outcome: If the connection drops while a receipt is being sent and the till does not know whether the server accepted it, the receipt is marked “Outcome unknown — check the website” and is not blindly sent a second time. Compare it with “Sales” on the website and mark it “Posted on the server” or send it again. When you close the shift, the till warns about such receipts and about receipts the server rejected after payment, and shows their number and total.",
        "Clear error messages: In the shift, in debt payment and in “Irregular receipts” the till now says what happened and what to do instead of showing technical text, for example: no connection or the server did not answer in time. The details are still saved in the log for technical support.",
        "Debt payment: choosing the method: When you press “Pay” on a single row (receipt) in “Debt payment”, the till asks for the method: “Cash”, “Non-cash” or “Mixed”. If the debt list did not load, there is a “Retry” button.",
        "Blind stocktake (optional setting): In Settings → Operations you can turn on “Blind stocktake”. Then the cashier does not see the book quantity, the difference or the money for the discrepancy while counting, and stock on the “Warehouse” tab is hidden while the stocktake is in progress. Discrepancies open after the PIN or badge of the owner or an administrator. Off by default; the setting is shared by all tills of the store.",
        "Supplier order by minimum stock: In “Purchases” the “Below minimum” button collects the products whose stock is below the “Minimum stock” of the product card, works out how much to order up to the minimum and groups them by supplier. You can change the quantities; the order is saved in the “Supplier orders” tab.",
        "Quick receiving with a single sum: In “Purchases” the “Quick receiving” button records a delivery as one sum, without product lines: choose the supplier, enter the sum and the payment method (from the company cash desk, from the shift drawer, partly, or on debt). Product stock does not change. The document is kept in the purchase log on this computer; the debt to the supplier and the expense are visible on all tills and on the website.",
        "Cancelling write-off and stocktake acts: The owner and an administrator can cancel a posted write-off or stocktake act: the till posts a reverse act with a reason, and the original act is not deleted. If a product has already been sold after the act and the cancellation would push its stock below zero, the cancellation is not posted and the list of such products is shown. A cashier cannot cancel acts.",
        "Consignment: goods on sale: In “Purchases” the “Consignment” button shows goods taken from a supplier on consignment: how much was received, sold and is left. The owner or an administrator can charge the debt to the supplier for what has been sold, as it sells, and return the unsold goods. The consignment log is kept on this computer; the debt and the return are recorded on the server.",
        "First-run wizard: At the end of the wizard there is a “First 7 steps” checklist: store type, receipt printer, scales, three products, a training sale, opening the shift and the first real sale. Until the needed action is done, the main yellow button is the action itself and “Skip” is the secondary one.",
        "“Touch” look: yellow accent: In the “Touch” look the main button (“Pay”) and the selected tabs are now the brand yellow, like in the other looks (they used to be blue).",
        "Interface fixes: “Receiving” on a small screen hides the rarely used fields so the main ones fit; in “Finance” the vertical line across “Retry” is gone; the owner side menu on a touch screen has labels under the icons; memory cleanup in the owner program no longer interrupts typing.",
    ];

    public static readonly string[] LatestTr =
    [
        "Sonucu belirsiz fişler: Fiş gönderilirken bağlantı koparsa ve kasa sunucunun fişi kabul edip etmediğini bilmiyorsa, fiş «Sonuç belirsiz — siteyle karşılaştırın» olarak işaretlenir ve körü körüne ikinci kez gönderilmez. Fişi sitedeki «Satışlar» ile karşılaştırıp «Sunucuda işlendi» olarak işaretleyin veya yeniden gönderin. Vardiyayı kapatırken kasa bu tür fişler ve ödemeden sonra sunucunun reddettiği fişler hakkında uyarır: sayılarını ve tutarlarını gösterir.",
        "Anlaşılır hata mesajları: Vardiyada, borç ödemesinde ve «Düzensiz fişler»de kasa teknik metin yerine ne olduğunu ve ne yapılacağını yazar, örneğin: bağlantı yok veya sunucu zamanında yanıt vermedi. Ayrıntılar teknik destek için günlükte kaydedilmeye devam eder.",
        "Borç ödemesi: ödeme yöntemi seçimi: «Borç ödemesi»nde tek bir satırın (fişin) yanındaki «Öde» düğmesine bastığınızda kasa yöntemi sorar: «Nakit», «Nakitsiz» veya «Karma». Borç listesi yüklenmediyse «Tekrar dene» düğmesi vardır.",
        "Kör sayım (ayara bağlı): Ayarlar → İşlemler bölümünde «Kör sayım» açılabilir. Bu durumda kasiyer sayım sırasında kayıtlı stoğu, farkı ve fark tutarını görmez; «Depo» sekmesindeki stoklar da sayım sürerken gizlenir. Farklar, sahibin veya yöneticinin PIN'i ya da rozetiyle açılır. Varsayılan olarak kapalıdır; ayar mağazanın tüm kasalarında ortaktır.",
        "Minimum stoğa göre tedarikçi siparişi: «Alımlar»da «Minimumun altında» düğmesi, stoğu kartındaki «Minimum stok»un altına düşen ürünleri toplar, minimuma kadar ne kadar sipariş edileceğini hesaplar ve tedarikçilere göre gruplar. Miktarlar değiştirilebilir; sipariş «Tedarikçi siparişleri» sekmesine kaydedilir.",
        "Tek tutarla hızlı mal kabul: «Alımlar»da «Hızlı mal kabul» düğmesi girişi ürün satırları olmadan tek tutar olarak kaydeder: tedarikçiyi seçin, tutarı ve ödeme yöntemini girin (şirket kasasından, vardiya çekmecesinden, kısmen veya borca). Ürün stokları değişmez. Belge bu bilgisayardaki alım günlüğünde saklanır; tedarikçiye borç ve gider tüm kasalarda ve sitede görünür.",
        "Silme ve sayım belgelerinin iptali: Sahip ve yönetici, işlenmiş bir silme veya sayım belgesini iptal edebilir: kasa nedeniyle birlikte ters belge işler, asıl belge silinmez. Belgeden sonra ürün satılmışsa ve iptal stoğu eksiye düşürecekse, iptal yapılmaz — bu ürünlerin listesi gösterilir. Kasiyer belgeleri iptal edemez.",
        "Konsinyasyon: satışa alınan ürünler: «Alımlar»da «Konsinyasyon» düğmesi tedarikçiden satışa alınan ürünleri gösterir: ne kadar alındı, satıldı ve kaldı. Sahip veya yönetici, satıldıkça satılanlar için tedarikçiye borç işleyebilir ve satılmayanı iade edebilir. Konsinyasyon günlüğü bu bilgisayarda saklanır; borç ve iade sunucuya kaydedilir.",
        "İlk çalıştırma sihirbazı: Sihirbazın sonunda işaretli bir «İlk 7 adım» listesi vardır: mağaza türü, fiş yazıcısı, teraziler, üç ürün, eğitim satışı, vardiya açma ve ilk gerçek satış. Gerekli işlem yapılana kadar ana sarı düğme işlemin kendisidir, «Atla» ise ikincil düğmedir.",
        "«Dokunmatik» görünüm: sarı vurgu: «Dokunmatik» görünümde ana düğme («Öde») ve seçili sekmeler, diğer görünümlerdeki gibi marka sarısı oldu (eskiden maviydi).",
        "Arayüz düzeltmeleri: Küçük ekranda «Mal kabul» seyrek kullanılan alanları gizler, böylece asıl alanlar sığar; «Finans»ta «Tekrar dene»nin üzerinden geçen dikey çizgi kaldırıldı; dokunmatik ekranda sahip yan menüsünde simgelerin altında etiketler var; sahip programında bellek temizliği artık yazmayı kesmiyor.",
    ];

    public static readonly string[] LatestUz =
    [
        "Natijasi noma'lum chek: Chek yuborilayotganda aloqa uzilib, kassa server uni qabul qilganini bilmasa, bunday chek «Natijasi noma'lum — sayt bilan solishtiring» deb belgilanadi va ko'r-ko'rona ikkinchi marta yuborilmaydi. Uni saytdagi «Sotuvlar» bilan solishtirib, «Serverda o'tkazilgan» deb belgilang yoki qayta yuboring. Smenani yopishda kassa bunday cheklar va to'lovdan keyin server rad etgan cheklar haqida ogohlantiradi: ularning soni va summasini aytadi.",
        "Tushunarli xato xabarlari: Smenada, qarz to'lovida va «Noto'g'ri cheklar»da kassa texnik matn o'rniga nima bo'lganini va nima qilish kerakligini yozadi, masalan: aloqa yo'q yoki server o'z vaqtida javob bermadi. Tafsilotlar avvalgidek texnik yordam uchun jurnalda saqlanadi.",
        "Qarz to'lovi: to'lov usulini tanlash: «Qarz to'lovi»da alohida qator (chek) yonidagi «To'lash» tugmasini bossangiz, kassa usulni so'raydi: «Naqd», «Naqd pulsiz» yoki «Aralash». Qarzlar ro'yxati yuklanmasa, «Qayta urinish» tugmasi bor.",
        "Ko'r inventarizatsiya (sozlama bo'yicha): Sozlamalar → Operatsiyalar bo'limida «Ko'r inventarizatsiya»ni yoqish mumkin. Unda kassir sanash paytida hisobdagi qoldiqni, farqni va farq bo'yicha pulni ko'rmaydi, «Ombor» yorlig'idagi qoldiqlar ham inventarizatsiya davomida yashiriladi. Farqlar egasi yoki administratorning PIN-kodi yoki beyjidan keyin ochiladi. Odatda o'chirilgan; sozlama do'konning barcha kassalarida umumiy.",
        "Minimal qoldiq bo'yicha yetkazib beruvchiga buyurtma: «Xaridlar»dagi «Minimumdan past» tugmasi kartochkadagi «Minimal qoldiq»dan kam qolgan tovarlarni yig'adi, minimumgacha qancha buyurtma berish kerakligini hisoblaydi va yetkazib beruvchilar bo'yicha taqsimlaydi. Miqdorni o'zgartirish mumkin; buyurtma «Yetkazib beruvchilarga buyurtmalar» yorlig'ida saqlanadi.",
        "Bitta summa bilan tezkor qabul: «Xaridlar»dagi «Tezkor qabul» tugmasi kirimni tovar qatorlarisiz, bitta summa bilan yozadi: yetkazib beruvchini tanlang, summa va to'lov usulini kiriting (kompaniya kassasidan, smena g'aznasidan, qisman yoki qarzga). Tovar qoldiqlari o'zgarmaydi. Hujjat shu kompyuterdagi xaridlar jurnalida saqlanadi; yetkazib beruvchiga qarz va xarajat barcha kassalarda va saytda ko'rinadi.",
        "Hisobdan chiqarish va inventarizatsiya aktlarini bekor qilish: Egasi va administrator o'tkazilgan hisobdan chiqarish yoki inventarizatsiya aktini bekor qila oladi: kassa sabab ko'rsatilgan teskari akt o'tkazadi, asl akt o'chirilmaydi. Aktdan keyin tovar sotilgan bo'lsa va bekor qilish qoldiqni minusga tushirsa, bekor qilish o'tkazilmaydi — bunday tovarlar ro'yxati ko'rsatiladi. Kassir aktlarni bekor qila olmaydi.",
        "Konsignatsiya: sotuvga olingan tovar: «Xaridlar»dagi «Konsignatsiya» tugmasi yetkazib beruvchidan sotuvga olingan tovarni ko'rsatadi: qancha olingan, sotilgan va qolgan. Egasi yoki administrator sotilgani uchun yetkazib beruvchiga qarzni sotilgan sari hisoblashi va sotilmaganini qaytarishi mumkin. Konsignatsiya jurnali shu kompyuterda saqlanadi; qarz va qaytarish serverga yoziladi.",
        "Birinchi ishga tushirish ustasi: Usta oxirida belgilari bor «Birinchi 7 qadam» ro'yxati bor: do'kon turi, chek printeri, tarozilar, uchta tovar, o'quv sotuvi, smenani ochish va birinchi haqiqiy sotuv. Kerakli ish bajarilmaguncha asosiy sariq tugma — shu ishning o'zi, «O'tkazib yuborish» esa ikkinchi darajali.",
        "«Sensorli» ko'rinish: sariq urg'u: «Sensorli» ko'rinishda asosiy tugma («To'lash») va tanlangan yorliqlar boshqa ko'rinishlardagidek firma sariq rangiga o'tdi (avval ko'k edi).",
        "Interfeys tuzatishlari: Kichik ekrandagi «Qabul»da kam ishlatiladigan maydonlar yashiriladi, asosiylari sig'adi; «Moliya»da «Qayta urinish»dan o'tgan vertikal chiziq olib tashlandi; sensorli ekranda egasining yon menyusida belgilar ostida yozuvlar bor; egasi dasturida xotirani tozalash endi yozishni to'xtatmaydi.",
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
        "Чек с неизвестным исходом: Если связь оборвалась в момент отправки чека и касса не знает, принял ли его сервер, такой чек помечается «Исход неизвестен — сверьте с сайтом» и не отправляется второй раз вслепую. Сверьте его с «Продажами» на сайте и отметьте «Проведён на сервере» или отправьте заново. При закрытии смены касса предупреждает о таких чеках и о чеках, которые сервер отклонил после оплаты: называет их число и сумму.",
        "Понятные сообщения об ошибках: В смене, оплате долга и «Некорректных чеках» вместо технического текста касса пишет, что случилось и что делать, например: нет связи или сервер не ответил вовремя. Подробности по-прежнему сохраняются в журнале для техподдержки.",
        "Оплата долга: способ оплаты: Когда в «Оплате долга» нажимаете «Оплатить» у отдельной строки (чека), касса спрашивает способ: «Наличные», «Безнал» или «Смешанно». Если список долгов не загрузился, есть кнопка «Повторить».",
    ];

    public static readonly string[] AndroidLatestKy =
    [
        "Натыйжасы белгисиз чек: Чек жөнөтүлүп жатканда байланыш үзүлүп, сервер аны кабыл алды-алган жокпу — касса билбей калса, мындай чекке «Натыйжасы белгисиз — сайт менен салыштырыңыз» деген белги коюлат жана ал сокур түрдө экинчи жолу жөнөтүлбөйт. Аны сайттагы «Сатуулар» менен салыштырып, «Серверде өткөрүлгөн» деп белгилеңиз же кайра жөнөтүңүз. Сменаны жапканда касса мындай чектер жана төлөмдөн кийин сервер четке каккан чектер тууралуу эскертет: алардын санын жана суммасын айтат.",
        "Түшүнүктүү ката билдирүүлөрү: Сменада, карызды төлөөдө жана «Туура эмес чектерде» техникалык текст ордуна касса эмне болгонун жана эмне кылуу керектигин жазат, мисалы: байланыш жок же сервер убагында жооп берген жок. Майда-чүйдөсү мурдагыдай эле техкызматка арналган журналда сакталат.",
        "Карызды төлөө: төлөм ыкмасы: «Карызды төлөөдө» өзүнчө саптын (чектин) жанындагы «Төлөө» баскычын бассаңыз, касса төлөм ыкмасын сурайт: «Накталай», «Накталай эмес» же «Аралаш». Карыздар тизмеси жүктөлбөсө, «Кайталоо» баскычы бар.",
    ];

    public static readonly string[] AndroidLatestEn =
    [
        "Receipts with an unknown outcome: If the connection drops while a receipt is being sent and the till does not know whether the server accepted it, the receipt is marked “Outcome unknown — check the website” and is not blindly sent a second time. Compare it with “Sales” on the website and mark it “Posted on the server” or send it again. When you close the shift, the till warns about such receipts and about receipts the server rejected after payment, and shows their number and total.",
        "Clear error messages: In the shift, in debt payment and in “Irregular receipts” the till now says what happened and what to do instead of showing technical text, for example: no connection or the server did not answer in time. The details are still saved in the log for technical support.",
        "Debt payment: choosing the method: When you press “Pay” on a single row (receipt) in “Debt payment”, the till asks for the method: “Cash”, “Non-cash” or “Mixed”. If the debt list did not load, there is a “Retry” button.",
    ];

    public static readonly string[] AndroidLatestTr =
    [
        "Sonucu belirsiz fişler: Fiş gönderilirken bağlantı koparsa ve kasa sunucunun fişi kabul edip etmediğini bilmiyorsa, fiş «Sonuç belirsiz — siteyle karşılaştırın» olarak işaretlenir ve körü körüne ikinci kez gönderilmez. Fişi sitedeki «Satışlar» ile karşılaştırıp «Sunucuda işlendi» olarak işaretleyin veya yeniden gönderin. Vardiyayı kapatırken kasa bu tür fişler ve ödemeden sonra sunucunun reddettiği fişler hakkında uyarır: sayılarını ve tutarlarını gösterir.",
        "Anlaşılır hata mesajları: Vardiyada, borç ödemesinde ve «Düzensiz fişler»de kasa teknik metin yerine ne olduğunu ve ne yapılacağını yazar, örneğin: bağlantı yok veya sunucu zamanında yanıt vermedi. Ayrıntılar teknik destek için günlükte kaydedilmeye devam eder.",
        "Borç ödemesi: ödeme yöntemi seçimi: «Borç ödemesi»nde tek bir satırın (fişin) yanındaki «Öde» düğmesine bastığınızda kasa yöntemi sorar: «Nakit», «Nakitsiz» veya «Karma». Borç listesi yüklenmediyse «Tekrar dene» düğmesi vardır.",
    ];

    public static readonly string[] AndroidLatestUz =
    [
        "Natijasi noma'lum chek: Chek yuborilayotganda aloqa uzilib, kassa server uni qabul qilganini bilmasa, bunday chek «Natijasi noma'lum — sayt bilan solishtiring» deb belgilanadi va ko'r-ko'rona ikkinchi marta yuborilmaydi. Uni saytdagi «Sotuvlar» bilan solishtirib, «Serverda o'tkazilgan» deb belgilang yoki qayta yuboring. Smenani yopishda kassa bunday cheklar va to'lovdan keyin server rad etgan cheklar haqida ogohlantiradi: ularning soni va summasini aytadi.",
        "Tushunarli xato xabarlari: Smenada, qarz to'lovida va «Noto'g'ri cheklar»da kassa texnik matn o'rniga nima bo'lganini va nima qilish kerakligini yozadi, masalan: aloqa yo'q yoki server o'z vaqtida javob bermadi. Tafsilotlar avvalgidek texnik yordam uchun jurnalda saqlanadi.",
        "Qarz to'lovi: to'lov usulini tanlash: «Qarz to'lovi»da alohida qator (chek) yonidagi «To'lash» tugmasini bossangiz, kassa usulni so'raydi: «Naqd», «Naqd pulsiz» yoki «Aralash». Qarzlar ro'yxati yuklanmasa, «Qayta urinish» tugmasi bor.",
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
