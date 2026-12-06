## v1.18.4

Оплата без ожидания и быстрее на плохой связи, долг с предоплатой наличными или безналом, «Простая касса», приёмка, склад и печать чека. Всё изменённое после 1.17.99 — одним списком.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса для Windows (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.4.tar.gz`; Android — `nurmarket-kassa-android-1.18.4.apk`.

Обновление не сбрасывает ваши настройки и данные. На Android и Linux часть пунктов, относящихся к программе владельца и Windows, может отсутствовать.

---

# Русский

### Обратите внимание после обновления

- **Чек сразу после оплаты.** Напечатанный сразу после оплаты чек может быть без номера сервера и QR; денежный ящик открывается до печати. Чеки, которые сервер отклонил, попадают в «Требует проверки» — просматривайте этот список.
- **Тарифы «Мини» и «Своё» открывают только купленное.** Платные функции без покупки на этих тарифах закрыты. Долг (продажа «в долг», приём оплаты, список должников) — бесплатно, в том числе на «Старте». На «Стандарте» платные функции Маркетплейса открыты без ключей.
- **Весы с этикетками.** На «Стандарте» цены на весы отправляются из программы владельца (Настройки → Весы) — проверьте, что весы там настроены. На «Старте», «Мини» и «Своё» это платное дополнение (тем, кто уже пользовался, — 30 дней доступа), после покупки весы работают в кассе. В автономном режиме весы остаются в кассе. Если после обновления автоотправка из кассы остановилась, касса предупредит. Взвешивание и весовые штрихкоды бесплатны.
- **«Заканчивается».** Здесь теперь только товары, у которых задан минимальный остаток, а остаток больше нуля и не выше минимума. Товары без минимума в этом списке больше не показываются; нулевые и минусовые — в «Нет в наличии».
- **Вид магазина — с сайта.** Касса берёт вид магазина, выбранный на сайте NurCRM («Хозмаг», «Электроника», «Строймаг» и другие). Автозакрытие смены в 23:59 работает только в «Продуктовом», и предупреждение о нём больше не ждёт нажатия «ОК». Новую рассрочку можно оформить только в «Электронике», «Одежде» и «Строймаге».
- **«Расход» и trade-in в чеке.** На сервере они записываются как скидка на чек, поэтому на них действуют лимит скидки и запрет продажи ниже закупки. Если «Расход» или зачёт trade-in не меньше суммы товаров, чек не проводится.
- **Экран и лента.** «Режим слабого устройства» теперь называется «Лёгкий интерфейс» и не включает программную отрисовку (на Windows, если окно не откроется, касса вернёт её сама). Пустой ленты снизу чека меньше (по умолчанию 8 мм), QR крупнее; отступы настраиваются.

### Что нового

- **Оплата без ожидания.** Чек оформляется на кассе сразу — можно обслуживать следующего покупателя; на сервер он уходит в фоне и не задваивается. Если сервер чек не принял, кассир увидит причину. Там, где касса всё же ждёт сервер, на плохой связи ждать меньше: например, большой чек примерно через 6 секунд уходит в очередь вместо минуты.
- **Долг и деньги в смене.** Предоплату при продаже в долг можно принять наличными или безналом — безналичная часть не прибавляется к наличным смены. Чек целиком на 0 (скидка 100 % на всё) сервер не принимает: касса скажет об этом до оплаты, корзина останется. Весовой товар со скидкой 100 % в обычном чеке больше не даёт «минус 1 тыйын».
- **Смена и возвраты без связи.** X-отчёт по открытой смене формируется и без интернета, по данным этой кассы. «Ещё не на сервере» учитывает возвраты и оплаты долгов, сделанные без связи. Исправлен возврат без связи весового товара — со скидкой около 100 % и при округлении вниз.
- **Понятные отказы сервера.** При продаже ниже закупки без права видно название товара. Повторный номер накладной у поставщика, цена 0, цена ниже закупки и штрихкод с ошибкой в контрольной цифре — программа спросит, сохранить ли всё равно.
- **Простая касса и удобства.** Облегчённый вид с крупными кнопками (по умолчанию выключен). Проверка цены без чека, изменение цены в чеке по праву сотрудника, отложенный чек и «запомнить поиск» (включаются в настройках), поиск товаров без подвисаний, своя экранная клавиатура (по умолчанию выключена).
- **Сенсорный экран и корзина.** Режим «Авто / Включён / Выключен» в «Настройки → Экран»; на небольших экранах без признаков сенсора касса один раз спросит. Крупнее кнопки и строки. Товар удаляется из чека двумя нажатиями и в длинном чеке.
- **Печать чека и QR.** QR печатается картинкой — работает и на принтерах, где вместо него выходил текст. Настройки размера, положения и подписи QR, отступов сверху и снизу. При включённом компактном чеке PDF тоже компактный.
- **Моноблоки со встроенным LPT-принтером.** В выборе принтера добавлены поиск параллельных портов и ручной выбор порта. На таком моноблоке это ещё не проверено — если не печатает, напишите в поддержку.
- **Приёмка и закупки.** Товар можно изменить прямо из приёмки; черновики приходов, выбор товаров пачкой, сверка сканером, «Бонус» и скидка, скидка из файла накладной учитывается в долге поставщику. Накопитель сканов с телефона. Итог прихода «Выход мяса» сходится до копейки.
- **Склад и ценники.** «Проверка магазина» (товары без цены, штрихкода, с минусом и другое), акт списания из нескольких товаров, действия над отмеченными товарами, фото товара, короткая форма нового товара, новое окно «Ценники на полки».
- **Программа владельца и сотрудники.** Колокольчик (сроки годности и остатки), избранные разделы, памятка входа и QR-бейдж сотрудника, обращение в поддержку.
- **Оплаты долгов в аналитике.** Новый блок «Оплаты долгов за период» — наличными, безналом и всего: в кассе на вкладке «Аналитика», в программе владельца — в «Выручка и оплаты». В отчёте Word из аналитики — отдельными строками.
- **Настройки без повторов.** Убраны дубли кнопок: «Горячие» и пункт меню ☰ открывают одну страницу «Настройки → Клавиши», на странице «Монитор» — одна кнопка «Показать на мониторе / Скрыть», размер шрифта чека выбирается в одном месте.
- **Запросы Нур Советника.** В программе владельца на пустом экране советника — готовые запросы по разделам: запрос встаёт в поле, отправляете вы.
- **Номер телефона.** Владельца и администратора программа может попросить указать номер телефона — продажам это не мешает. При создании сотрудника телефон обязателен.
- **Исправления.** «Без категории» действительно снимает категорию; процент бонусов в «Настройки → Операции» сохраняется; долг поставщику обновляется сразу после приёмки; в истории оплаты долга видны погашенные долги; при частичной оплате долга поставщику программа больше не пишет ошибочно, что расход в кассу не записан; подписи соответствуют виду магазина.
- **Подписка.** Если срок подписки истёк, программа возвращает на вход с понятным сообщением; данные и неотправленные продажи сохраняются.
- **Разное.** Меньше причин для подвисаний на слабых моноблоках; новая версия видна без перезапуска; на Linux «Проверить обновления» даёт скачать новую версию; новые страницы функций в Маркетплейсе; новый филиал добавляется через поддержку; обновлено руководство по весам.

### Проверено перед выпуском

- Автоматические тесты расчётов: 6908 из 6908.
- Тесты окон: 4693 из 4698 с первого прогона, 4 пропущены, 1 повторён отдельно и прошёл; после последних исправлений повторно прогнаны разделы склада, приёмки, накладных и поставщиков (749 из 749) и программы владельца (415 из 416, 1 пропущен).
- Снимки экранов: 300 из 300.
- Сборки Windows, Android и Linux без ошибок.
- Вживую на тестовой учётной записи (Windows): продажи наличными, безналом и смешанные; долг с предоплатой наличными и безналом — наличные смены растут только на наличную часть; отказ при скидке 100 % с сохранением корзины; «Расход» в чеке; полный возврат; оплата долга наличными и безналом, блок «Оплаты долгов за период» в программе владельца и отчёт Word; X-отчёт; автозакрытие вчерашней смены; компактный PDF чека; окно «Весы» без отправки; отказы по карточке товара; приход с оплатой сразу и в долг; повторный номер накладной («Не проводить» и «Провести ещё раз»); оплата долга поставщику частью и целиком.
- Не проверено вживую: фискальный чек eKassa; печать на настоящем принтере (чек, этикетки, QR); моноблок со встроенным LPT-принтером; весы и отправка цен на них; Android и Linux на устройствах; вкладка «Аналитика» в кассе; тарифы «Мини» и «Своё»; обрыв связи на оплате и отказы сервера для чеков из очереди; кассир с лимитом скидки или без права продавать ниже закупки; бонусы при возврате.

# Кыргызча

### Жаңыртуудан кийин көңүл буруңуз

- **Төлөмдөн кийинки чек.** Төлөмдөн кийин дароо басылган чекте сервердин номери жана QR болбой калышы мүмкүн; акча кутусу басуудан мурун ачылат. Сервер четке каккан чектер «Текшерүү керек» тизмесине түшөт — бул тизмени карап туруңуз.
- **«Мини» жана «Өзүмдүкү» тарифтери сатып алынганды гана ачат.** Бул тарифтерде сатып алынбаган акылуу функциялар жабык. Карыз (карызга сатуу, төлөм кабыл алуу, карызкорлор тизмеси) — бекер, «Стартта» да. «Стандартта» Маркетплейстин акылуу функциялары ачкычсыз ачык.
- **Этикеткалуу таразалар.** «Стандартта» баалар таразага ээсинин программасынан жөнөтүлөт (Жөндөөлөр → Тараза) — тараза ал жерде жөндөлгөнүн текшериңиз. «Старт», «Мини» жана «Өзүмдүкү» тарифтеринде бул акылуу кошумча (мурун колдонгондорго — 30 күн), сатып алгандан кийин тараза кассада иштейт. Автономдуу режимде тараза кассада калат. Жаңыртуудан кийин кассадан автожөнөтүү токтосо, касса эскертет. Тартуу жана салмактык штрих-коддор бекер.
- **«Түгөнүп баратат».** Эми бул жерде минималдуу калдыгы коюлган, калдыгы нөлдөн чоң жана минимумдан жогору эмес товарлар гана. Минимуму жок товарлар бул тизмеде көрүнбөйт; нөл жана минус калдыктар — «Калдыкта жок» тизмесинде.
- **Дүкөндүн түрү — сайттан.** Касса NurCRM сайтында тандалган дүкөн түрүн алат («Хозмаг», «Электроника», «Строймаг» жана башкалар). Сменаны 23:59да автоматтык жабуу «Продуктовыйда» гана иштейт, ал тууралуу эскертүү эми «ОК» басууну күтпөйт. Жаңы бөлүп төлөөнү «Электроника», «Одежда» жана «Строймагда» гана тариздөөгө болот.
- **Чектеги «Чыгаша» жана trade-in.** Серверде алар чекке арзандатуу катары жазылат, ошондуктан аларга арзандатуу чеги жана сатып алуу баасынан төмөн сатууга тыюу колдонулат. «Чыгаша» же trade-in эсебинен чегерүү товарлардын суммасынан кем болбосо, чек өткөрүлбөйт.
- **Экран жана лента.** «Алсыз түзмөк режими» эми «Жеңил интерфейс» деп аталат жана программалык тартууну иштетпейт (Windows'то терезе ачылбаса, касса аны өзү кайтарат). Чектин астындагы бош лента азайды (демейки 8 мм), QR чоңураак; четтери жөндөлөт.

### Эмнелер жаңы

- **Төлөм күттүрбөйт.** Чек кассада дароо таризделет — кийинки кардарды тейлей берсеңиз болот; серверге ал фондо жөнөтүлөт жана эки жолу жазылбайт. Сервер чекти кабыл албаса, кассир себебин көрөт. Касса серверди баары бир күткөн жерлерде начар байланышта күтүү кыскарды: мисалы, чоң чек бир мүнөттүн ордуна болжол менен 6 секунддан кийин кезекке кетет.
- **Карыз жана сменадагы акча.** Карызга сатууда алдын ала төлөмдү накталай же накталай эмес кабыл алууга болот — накталай эмес бөлүгү сменанын накталай акчасына кошулбайт. Бүтүндөй 0 болгон чекти (баарына 100 % арзандатуу) сервер кабыл албайт: касса аны төлөмгө чейин айтат, себет сакталат. Кадимки чекте 100 % арзандатылган салмактык товар эми «минус 1 тыйын» бербейт.
- **Байланышсыз смена жана кайтаруу.** Ачык сменанын X-отчёту интернетсиз да, ушул кассанын маалыматы боюнча түзүлөт. «Серверге жете элек» сап байланышсыз жасалган кайтарууларды жана карыз төлөмдөрүн эске алат. Салмактык товарды байланышсыз кайтаруу оңдолду — 100 %га жакын арзандатууда жана төмөн тегеректөөдө.
- **Сервердин түшүнүктүү баш тартуулары.** Укуксуз сатып алуу баасынан төмөн сатууда товардын аталышы көрүнөт. Жеткирүүчүдө накладной номери кайталанса, баа 0 же сатып алуу баасынан төмөн болсо, штрих-коддун текшерүү цифрасы туура эмес болсо — программа баары бир сактоону сурайт.
- **Жөнөкөй касса жана ыңгайлуулуктар.** Чоң баскычтуу жеңил көрүнүш (демейки өчүк). Чексиз бааны текшерүү, кызматкердин укугу менен чекте бааны өзгөртүү, калтырылган чек жана «издөөнү эстеп калуу» (жөндөөлөрдөн иштетилет), токтоп калбаган издөө, программанын өз экрандык клавиатурасы (демейки өчүк).
- **Сенсордук экран жана себет.** «Жөндөөлөр → Экран» бөлүмүндө «Авто / Күйүк / Өчүк» режими; сенсор белгиси жок кичине экрандарда касса бир жолу сурайт. Баскычтар жана саптар чоңураак. Узун чекте да товар эки басуу менен өчүрүлөт.
- **Чек жана QR басуу.** QR сүрөт катары басылат — анын ордуна текст чыккан принтерлерде да иштейт. QR өлчөмү, жайгашуусу, жазуусу, үстүнкү жана астыңкы четтер жөндөлөт. Компакттуу чек иштетилсе, PDF да компакттуу.
- **Ичине LPT-принтер орнотулган моноблоктор.** Принтер тандоодо параллелдүү портторду издөө жана портту кол менен тандоо кошулду. Мындай моноблокто бул али текшериле элек — баспаса, колдоо кызматына жазыңыз.
- **Кабыл алуу жана сатып алуулар.** Товарды кабыл алуудан эле өзгөртүүгө болот; кириштердин долбоорлору, товарларды топтоп тандоо, сканер менен салыштыруу, «Бонус» жана арзандатуу, накладной файлындагы арзандатуу жеткирүүчүгө карызда эске алынат. Телефондон скан топтогуч. «Эттин чыгышы» кириши тыйынына чейин дал келет.
- **Кампа жана баа белгилери.** «Дүкөндү текшерүү» (баасы, штрих-коду жок, минустагы товарлар жана башкалар), бир нече товардан эсептен чыгаруу актысы, белгиленген товарлар үчүн аракеттер, товардын сүрөттөрү, жаңы товардын кыска формасы, жаңы «Текчелерге баа белгилери» терезеси.
- **Ээсинин программасы жана кызматкерлер.** Коңгуроо (жарактуулук мөөнөттөрү жана калдыктар), тандалма бөлүмдөр, кызматкердин кирүү эскертмеси жана QR-бейджи, колдоо кызматына кайрылуу.
- **Аналитикадагы карыз төлөмдөрү.** Жаңы «Мезгилдеги карыз төлөмдөрү» блогу — накталай, накталай эмес жана баары: кассада «Аналитика» өтмөгүндө, ээсинин программасында «Түшүм жана төлөмдөр» бөлүмүндө. Аналитиканын Word отчётунда — өзүнчө саптар менен.
- **Кайталоосуз жөндөөлөр.** Кайталанган баскычтар алынды: «Ысык баскычтар» жана ☰ менюсунун пункту бир эле «Жөндөөлөр → Баскычтар» барагын ачат, «Монитор» барагында бир гана «Мониторго көрсөтүү / Жашыруу» баскычы бар, чектин шрифт өлчөмү бир жерде тандалат.
- **Нур Кеңешчинин даяр суроолору.** Ээсинин программасында кеңешчинин бош экранында бөлүмдөр боюнча даяр суроолор бар: суроо талаага коюлат, өзүңүз жөнөтөсүз.
- **Телефон номери.** Программа ээсинен жана администратордон телефон номерин көрсөтүүнү сурашы мүмкүн — бул сатууга тоскоол болбойт. Кызматкер түзүүдө телефон милдеттүү.
- **Оңдоолор.** «Категориясыз» категорияны чындап алып салат; «Жөндөөлөр → Операциялар» бөлүмүндөгү бонус пайызы сакталат; жеткирүүчүгө карыз кабыл алуудан кийин дароо жаңырат; карыз төлөө тарыхында жабылган карыздар көрүнөт; жеткирүүчүгө карызды бөлүп төлөгөндө программа чыгым кассага жазылган жок деп жаңылыш жазбайт; жазуулар дүкөндүн түрүнө туура келет.
- **Жазылуу.** Жазылуу мөөнөтү бүтсө, программа түшүнүктүү билдирүү менен кирүү экранына кайтарат; маалыматтар жана жөнөтүлө элек сатуулар сакталат.
- **Башкалар.** Алсыз моноблоктордо токтоп калуу себептери азайды; жаңы версия кайра иштетпестен көрүнөт; Linux'та «Жаңыртууларды текшерүү» жаңы версияны жүктөп алууга мүмкүндүк берет; Маркетплейсте функциялардын жаңы беттери; жаңы филиал колдоо кызматы аркылуу кошулат; таразалар боюнча колдонмо жаңыртылды.

### Чыгаруудан мурун текшерилди

- Эсептөөлөрдүн автоматтык тесттери: 6908 ичинен 6908.
- Терезе тесттери: биринчи жолу 4698 ичинен 4693, 4 өткөрүп жиберилди, 1 тест өзүнчө кайталанып өттү; акыркы оңдоолордон кийин кампа, кабыл алуу, накладнойлор жана жеткирүүчүлөр бөлүмдөрү (749 ичинен 749) жана ээсинин программасы (416 ичинен 415, 1 өткөрүп жиберилди) кайра текшерилди.
- Экран сүрөттөрү: 300 ичинен 300.
- Windows, Android жана Linux жыйнактары катасыз.
- Тест эсебинде жандуу (Windows): накталай, накталай эмес жана аралаш сатуулар; накталай жана накталай эмес алдын ала төлөм менен карыз — сменанын накталай акчасы накталай бөлүккө гана көбөйөт; 100 % арзандатууда баш тартуу, себет сакталат; чектеги «Чыгаша»; толук кайтаруу; карызды накталай жана накталай эмес төлөө, ээсинин программасындагы «Мезгилдеги карыз төлөмдөрү» блогу жана Word отчёту; X-отчёт; кечээки сменанын автоматтык жабылышы; чектин компакттуу PDF'и; «Тараза» терезеси жөнөтүүсүз; товар карточкасы боюнча баш тартуулар; дароо төлөнгөн жана карызга кириш; кайталанган накладной номери («Өткөрбөө» жана «Кайра өткөрүү»); жеткирүүчүгө карызды бөлүп жана толук төлөө.
- Жандуу текшерилген жок: eKassa фискалдык чеги; чыныгы принтерде басуу (чек, этикетка, QR); ичине LPT-принтер орнотулган моноблок; таразалар жана аларга баа жөнөтүү; түзмөктөрдө Android жана Linux; кассадагы «Аналитика» өтмөгү; «Мини» жана «Өзүмдүкү» тарифтери; төлөм учурунда байланыштын үзүлүшү жана кезектеги чектерге сервердин баш тартуулары; арзандатуу чеги бар же сатып алуу баасынан төмөн сатууга укугу жок кассир; кайтаруудагы бонустар.

# English

### Please note after updating

- **The receipt right after payment.** A receipt printed immediately after payment may have no server number or QR; the cash drawer opens before printing. Receipts rejected by the server go to “Needs review” — check that list.
- **“Mini” and “Custom” plans open only what was bought.** Paid features that were not bought are closed on these plans. Debts (credit sales, taking payments, the debtor list) are free, on “Start” too. On “Standard” the paid Marketplace features are open without keys.
- **Label scales.** On “Standard” prices are sent to the scales from the owner program (Settings → Scales) — check that the scales are set up there. On “Start”, “Mini” and “Custom” this is a paid add-on (30 days of access for those who already used it); once bought, the scales work in the till. In offline (standalone) mode the scales stay in the till. If auto-send from the till stops after the update, the till warns you. Weighing and weight barcodes are free.
- **“Running low”.** Only products with a minimum stock set, and a stock above zero but not above that minimum, are shown here now. Products without a minimum no longer appear in this list; zero and negative stock is under “Out of stock”.
- **The shop type comes from the website.** The till takes the shop type chosen on the NurCRM website (hardware, electronics, building materials and others). Automatic shift closing at 23:59 works only for “Grocery”, and its warning no longer waits for “OK”. A new instalment plan can be created only in “Electronics”, “Clothing” and “Building materials” shops.
- **“Expense” and trade-in on a receipt.** The server records them as a receipt discount, so the discount limit and the below-cost ban apply to them. If the expense or trade-in credit is not smaller than the goods total, the receipt is not recorded.
- **Screen and tape.** “Low-power device mode” is now called “Light interface” and no longer turns on software rendering (on Windows, if the window does not open, the till brings it back by itself). There is less blank tape at the bottom of a receipt (8 mm by default), the QR is larger, and margins are adjustable.

### What's new

- **Payment without waiting.** The receipt is completed on the till at once, so you can serve the next customer; it goes to the server in the background and is not duplicated. If the server does not accept it, the cashier sees the reason. Where the till still waits for the server, the wait on a poor connection is shorter: for example, a large receipt goes to the queue after about 6 seconds instead of a minute.
- **Debts and shift cash.** A down payment on a credit sale can be taken in cash or non-cash — the non-cash part is not added to the shift cash. The server does not accept a receipt totalling 0 (100% discount on everything): the till says so before payment and keeps the cart. A weighed item with a 100% discount in an ordinary receipt no longer gives “minus 0.01”.
- **Shift and returns without a connection.** The X report for an open shift is now built without internet too, from this till's data. “Not yet on the server” includes returns and debt payments made offline. Offline returns of weighed goods are fixed — with a discount near 100% and with rounding down.
- **Clearer server refusals.** When a below-cost sale is refused for lack of permission, the product name is shown. For a repeated supplier invoice number, a zero price, a price below cost or a barcode with a wrong check digit, the program asks whether to save anyway.
- **Simple register and everyday comforts.** A lighter view with large buttons (off by default). Price check without a receipt, price change on the receipt with the employee's permission, held receipt and “remember search” (turned on in settings), product search without freezes, the program's own on-screen keyboard (off by default).
- **Touch screen and cart.** “Auto / On / Off” mode in “Settings → Screen”; on small screens with no sign of touch the till asks once. Larger buttons and rows. An item is removed with two taps in a long receipt too.
- **Receipt and QR printing.** The QR is printed as a picture, so it works on printers that printed text instead. Settings for QR size, position and caption and for top and bottom margins. With the compact receipt on, the PDF is compact too.
- **All-in-ones with a built-in LPT printer.** Printer selection now searches for parallel ports and lets you choose a port by hand. This has not yet been tested on such a machine — if it does not print, contact support.
- **Receiving and purchases.** Edit a product right from receiving; receipt drafts, picking many products at once, scanner check, “Bonus” and discount, and the discount from an invoice file is reflected in the supplier debt. Phone scan collector. The “Meat yield” receiving total matches to the last tyiyn.
- **Stock and price tags.** “Shop check” (products without a price or barcode, negative stock and more), one write-off document for several products, actions on ticked products, product photos, a short form for a new product, a new “Shelf price tags” window.
- **Owner program and staff.** A notification bell (expiry dates and stock), favorite sections, a sign-in memo and QR badge for an employee, messaging support.
- **Debt payments in analytics.** A new “Debt payments for the period” block shows cash, non-cash and total: on the till in the “Analytics” tab, in the owner program under “Revenue & payments”. The analytics Word report lists them as separate rows.
- **Settings without duplicates.** Duplicate buttons are removed: “Hotkeys” and the ☰ menu item open one page, “Settings → Keys”; the “Monitor” page has a single “Show on monitor / Hide” button; the receipt font size is chosen in one place.
- **Ready prompts in Nur Advisor.** In the owner program the advisor's empty screen has ready prompts by section: a prompt goes into the input box and you send it.
- **Phone number.** The program may ask the owner and administrator to add a phone number — it does not get in the way of sales. A phone number is required when creating an employee.
- **Fixes.** “No category” really removes the category; the bonus percentage in “Settings → Operations” is saved; the supplier debt updates right after receiving; paid-off debts are visible in the debt payment history; after a partial payment of a supplier debt the program no longer wrongly says the cash expense was not recorded; wording matches the shop type.
- **Subscription.** If the subscription has expired, the program returns to sign-in with a clear message; data and unsent sales are kept.
- **Other.** Fewer causes of freezes on weak all-in-ones; a new version shows up without a restart; on Linux “Check for updates” lets you download the new version; new feature pages in the Marketplace; a new branch is added through support; the scales guide is updated.

### Checked before release

- Automated calculation tests: 6908 of 6908.
- Window tests: 4693 of 4698 on the first run, 4 skipped, 1 re-run separately and passed; after the last fixes the warehouse, receiving, invoice and supplier sections (749 of 749) and the owner program (415 of 416, 1 skipped) were run again.
- Screen snapshots: 300 of 300.
- Windows, Android and Linux builds without errors.
- Live on a test account (Windows): cash, non-cash and mixed sales; credit sales with a cash and a non-cash down payment — shift cash grows only by the cash part; refusal at a 100% discount with the cart kept; “Expense” on a receipt; full return; debt payment in cash and non-cash, the “Debt payments for the period” block in the owner program and the Word report; X report; automatic closing of the previous day's shift; compact receipt PDF; the “Scales” window without sending; product card refusals; receiving paid at once and on credit; a repeated invoice number (“Do not post” and “Post again”); paying a supplier debt partly and in full.
- Not checked live: the eKassa fiscal receipt; printing on a real printer (receipt, labels, QR); an all-in-one with a built-in LPT printer; scales and sending prices to them; Android and Linux on devices; the “Analytics” tab on the till; the “Mini” and “Custom” plans; a dropped connection during payment and server refusals for queued receipts; a cashier with a discount limit or without the below-cost permission; bonuses on returns.

# Türkçe

### Güncellemeden sonra dikkat edin

- **Ödemeden hemen sonraki fiş.** Ödemeden hemen sonra basılan fişte sunucu numarası ve QR olmayabilir; para çekmecesi baskıdan önce açılır. Sunucunun reddettiği fişler «Kontrol gerekli» listesine düşer — bu listeyi kontrol edin.
- **«Mini» ve «Özel» tarifeleri yalnızca satın alınanı açar.** Bu tarifelerde satın alınmayan ücretli özellikler kapalıdır. Veresiye (veresiye satış, ödeme alma, borçlu listesi) ücretsizdir, «Start»ta da. «Standart»ta Marketplace'in ücretli özellikleri anahtarsız açıktır.
- **Etiketli teraziler.** «Standart»ta fiyatlar terazilere sahip programından gönderilir (Ayarlar → Tartılar) — terazilerin orada ayarlı olduğunu kontrol edin. «Start», «Mini» ve «Özel» tarifelerinde bu ücretli bir ektir (daha önce kullananlara 30 gün erişim); satın alındıktan sonra teraziler kasada çalışır. Bağımsız modda teraziler kasada kalır. Güncellemeden sonra kasadan otomatik gönderim durursa kasa uyarır. Tartma ve ağırlık barkodları ücretsizdir.
- **«Tükenmek üzere».** Burada artık yalnızca asgari stoğu tanımlı, stoğu sıfırdan büyük ve asgariyi aşmayan ürünler var. Asgarisi olmayan ürünler bu listede görünmez; sıfır ve eksi stoklar «Stokta yok» altındadır.
- **Mağaza türü web sitesinden gelir.** Kasa, NurCRM sitesinde seçilen mağaza türünü alır (nalbur, elektronik, yapı market ve diğerleri). 23:59'da otomatik vardiya kapanışı yalnızca «Market» türünde çalışır ve uyarısı artık «Tamam» beklemez. Yeni taksit yalnızca «Elektronik», «Giyim» ve «Yapı market» türlerinde açılabilir.
- **Fişte «Gider» ve trade-in.** Sunucuya fiş indirimi olarak yazılır, bu yüzden indirim sınırı ve alış fiyatının altında satış yasağı onlar için de geçerlidir. Gider veya trade-in mahsubu ürün tutarından küçük değilse fiş kaydedilmez.
- **Ekran ve fiş kâğıdı.** «Zayıf cihaz modu» artık «Hafif arayüz» adını taşıyor ve yazılımsal çizimi açmıyor (Windows'ta pencere açılmazsa kasa onu kendisi geri getirir). Fişin altında daha az boş kâğıt kalır (varsayılan 8 mm), QR daha büyük; boşluklar ayarlanabilir.

### Yenilikler

- **Beklemeden ödeme.** Fiş kasada hemen tamamlanır, sıradaki müşteriye geçebilirsiniz; sunucuya arka planda gider ve çift kaydedilmez. Sunucu fişi kabul etmezse kasiyer nedenini görür. Kasanın yine de sunucuyu beklediği yerlerde zayıf bağlantıda bekleme kısaldı: örneğin büyük fiş bir dakika yerine yaklaşık 6 saniye sonra sıraya girer.
- **Veresiye ve vardiya nakdi.** Veresiye satışta peşinat nakit veya nakit dışı alınabilir — nakit dışı kısım vardiya nakdine eklenmez. Toplamı 0 olan fişi (her şeye %100 indirim) sunucu kabul etmez: kasa bunu ödemeden önce söyler, sepet kalır. Normal fişte %100 indirimli tartılı ürün artık «eksi 0,01» vermez.
- **Bağlantısız vardiya ve iade.** Açık vardiyanın X raporu internetsiz de, bu kasanın verileriyle oluşturulur. «Henüz sunucuda değil» bağlantısız yapılan iadeleri ve borç ödemelerini de sayar. Tartılı ürünün bağlantısız iadesi düzeltildi — %100'e yakın indirimde ve aşağı yuvarlamada.
- **Daha anlaşılır sunucu redleri.** Yetkisiz alış fiyatının altında satışta ürün adı görünür. Tedarikçide tekrarlanan fatura numarası, 0 fiyat, alış altı fiyat ve kontrol basamağı hatalı barkod için program yine de kaydedilsin mi diye sorar.
- **Basit kasa ve kolaylıklar.** Büyük düğmeli sade görünüm (varsayılan kapalı). Fişsiz fiyat sorgulama, çalışan yetkisiyle fişte fiyat değiştirme, bekletilen fiş ve «aramayı hatırla» (ayarlardan açılır), takılmayan ürün araması, programın kendi ekran klavyesi (varsayılan kapalı).
- **Dokunmatik ekran ve sepet.** «Ayarlar → Ekran»da «Otomatik / Açık / Kapalı» modu; dokunmatik belirtisi olmayan küçük ekranlarda kasa bir kez sorar. Daha büyük düğme ve satırlar. Uzun fişte de ürün iki dokunuşla silinir.
- **Fiş ve QR baskısı.** QR resim olarak basılır — QR yerine metin çıkaran yazıcılarda da çalışır. QR boyutu, konumu, yazısı ve üst-alt boşluk ayarları. Kompakt fiş açıksa PDF de kompakttır.
- **Dahili LPT yazıcılı hepsi bir arada cihazlar.** Yazıcı seçimine paralel port arama ve elle port seçimi eklendi. Bu henüz böyle bir cihazda denenmedi — yazdırmazsa desteğe yazın.
- **Mal kabul ve satın alma.** Ürün doğrudan mal kabulünden düzenlenir; giriş taslakları, toplu ürün seçimi, okuyucuyla kontrol, «Bonus» ve indirim, fatura dosyasındaki indirim tedarikçi borcuna yansır. Telefondan okutma biriktirici. «Et verimi» giriş toplamı kuruşuna kadar tutar.
- **Depo ve etiketler.** «Mağaza kontrolü» (fiyatsız, barkodsuz, eksi stoklu ürünler ve diğerleri), birden çok ürünlü düşüm belgesi, işaretli ürünlerde işlemler, ürün fotoğrafları, yeni ürün için kısa form, yeni «Raf etiketleri» penceresi.
- **Sahip programı ve çalışanlar.** Bildirim zili (son kullanma tarihleri ve stok), favori bölümler, çalışan için giriş notu ve QR rozeti, desteğe başvuru.
- **Analizde borç ödemeleri.** Yeni «Dönemdeki borç ödemeleri» bloğu nakit, nakitsiz ve toplamı gösterir: kasada «Analiz» sekmesinde, sahip programında «Ciro ve ödemeler» bölümünde. Analizin Word raporunda ayrı satırlar halindedir.
- **Tekrarsız ayarlar.** Yinelenen düğmeler kaldırıldı: «Kısayollar» ve ☰ menü maddesi tek sayfayı açar («Ayarlar → Tuşlar»), «Monitör» sayfasında tek bir «Monitörde göster / Gizle» düğmesi var, fiş yazı boyutu tek yerde seçilir.
- **Nur Danışman'da hazır istekler.** Sahip programında danışmanın boş ekranında bölümlere göre hazır istekler var: istek kutuya yazılır, siz gönderirsiniz.
- **Telefon numarası.** Program sahip ve yöneticiden telefon numarası girmesini isteyebilir — satışa engel olmaz. Çalışan oluştururken telefon zorunludur.
- **Düzeltmeler.** «Kategorisiz» kategoriyi gerçekten kaldırır; «Ayarlar → İşlemler»deki bonus yüzdesi kaydedilir; tedarikçi borcu mal kabulden hemen sonra güncellenir; borç ödeme geçmişinde kapanmış borçlar görünür; tedarikçi borcunun kısmi ödemesinden sonra program artık yanlışlıkla kasa giderinin kaydedilmediğini yazmaz; yazılar mağaza türüne uygundur.
- **Abonelik.** Abonelik süresi dolmuşsa program anlaşılır bir mesajla giriş ekranına döner; veriler ve gönderilmemiş satışlar korunur.
- **Diğer.** Zayıf cihazlarda takılma nedenleri azaldı; yeni sürüm yeniden başlatmadan görünür; Linux'ta «Güncellemeleri denetle» yeni sürümü indirmenizi sağlar; Marketplace'te yeni işlev sayfaları; yeni şube destek üzerinden eklenir; terazi kılavuzu güncellendi.

### Sürümden önce kontrol edildi

- Otomatik hesaplama testleri: 6908 testten 6908'i.
- Pencere testleri: ilk çalıştırmada 4698 testten 4693'i, 4 atlandı, 1 test ayrı çalıştırıldığında geçti; son düzeltmelerden sonra depo, mal kabul, fatura ve tedarikçi bölümleri (749/749) ile sahip programı (416 testten 415'i, 1 atlandı) yeniden çalıştırıldı.
- Ekran görüntüleri: 300/300.
- Windows, Android ve Linux derlemeleri hatasız.
- Test hesabında canlı (Windows): nakit, nakitsiz ve karma satışlar; nakit ve nakitsiz peşinatlı veresiye — vardiya nakdi yalnızca nakit kısım kadar artar; %100 indirimde ret, sepet korunur; fişte «Gider»; tam iade; borcun nakit ve nakitsiz ödenmesi, sahip programında «Dönemdeki borç ödemeleri» bloğu ve Word raporu; X raporu; önceki günün vardiyasının otomatik kapanışı; kompakt fiş PDF'i; gönderim yapmadan «Tartılar» penceresi; ürün kartı retleri; hemen ödenen ve veresiye mal kabul; tekrarlanan fatura numarası («İşleme» ve «Yine de işle»); tedarikçi borcunun kısmi ve tam ödenmesi.
- Canlı kontrol edilmedi: eKassa mali fişi; gerçek yazıcıda baskı (fiş, etiket, QR); dahili LPT yazıcılı cihaz; teraziler ve onlara fiyat gönderimi; cihazlarda Android ve Linux; kasadaki «Analiz» sekmesi; «Mini» ve «Özel» tarifeleri; ödeme sırasında bağlantı kopması ve sıradaki fişlere sunucu retleri; indirim sınırı olan veya alış altı satış yetkisi olmayan kasiyer; iadede bonuslar.

# O'zbekcha

### Yangilanishdan keyin e'tibor bering

- **To'lovdan keyingi chek.** To'lovdan so'ng darhol chop etilgan chekda server raqami va QR bo'lmasligi mumkin; pul qutisi chop etishdan oldin ochiladi. Server rad etgan cheklar «Tekshirish kerak» ro'yxatiga tushadi — bu ro'yxatni ko'rib turing.
- **«Mini» va «O‘zimniki» tariflari faqat sotib olinganini ochadi.** Bu tariflarda sotib olinmagan pullik funksiyalar yopiq. Qarz (qarzga sotuv, to'lov qabul qilish, qarzdorlar ro'yxati) — bepul, «Start»da ham. «Standart»da Marketpleysning pullik funksiyalari kalitsiz ochiq.
- **Yorliqli tarozilar.** «Standart»da narxlar taroziga egasi dasturidan yuboriladi (Sozlamalar → Tarozilar) — tarozi o'sha yerda sozlanganini tekshiring. «Start», «Mini» va «O‘zimniki» tariflarida bu pullik qo'shimcha (avval foydalanganlarga 30 kun), sotib olingach tarozi kassada ishlaydi. Avtonom rejimda tarozi kassada qoladi. Yangilanishdan keyin kassadan avtoyuborish to'xtasa, kassa ogohlantiradi. Tortish va vaznli shtrix-kodlar bepul.
- **«Tugab bormoqda».** Bu yerda endi faqat minimal qoldig'i belgilangan, qoldig'i noldan katta va minimumdan oshmagan tovarlar bor. Minimumi yo'q tovarlar bu ro'yxatda ko'rinmaydi; nol va minus qoldiqlar — «Mavjud emas»da.
- **Do'kon turi — saytdan.** Kassa NurCRM saytida tanlangan do'kon turini oladi (xo'jalik mollari, elektronika, qurilish mollari va boshqalar). Smenani 23:59 da avtomatik yopish faqat «Oziq-ovqat»da ishlaydi va uning ogohlantirishi endi «OK»ni kutmaydi. Yangi bo'lib to'lashni faqat «Elektronika», «Kiyim» va «Qurilish mollari»da rasmiylashtirish mumkin.
- **Chekdagi «Xarajat» va trade-in.** Serverda ular chek chegirmasi sifatida yoziladi, shuning uchun ularga chegirma limiti va xarid narxidan past sotish taqiqi amal qiladi. «Xarajat» yoki trade-in hisobi tovarlar summasidan kam bo'lmasa, chek o'tkazilmaydi.
- **Ekran va lenta.** «Zaif qurilma rejimi» endi «Yengil interfeys» deb ataladi va dasturiy chizishni yoqmaydi (Windows'da oyna ochilmasa, kassa uni o'zi qaytaradi). Chek ostida bo'sh lenta kamaydi (odatda 8 mm), QR kattaroq; chekkalar sozlanadi.

### Yangiliklar

- **Kutishsiz to'lov.** Chek kassada darhol rasmiylashtiriladi — keyingi xaridorga xizmat qilish mumkin; serverga u fonda yuboriladi va ikki marta yozilmaydi. Server chekni qabul qilmasa, kassir sababini ko'radi. Kassa serverni baribir kutadigan joylarda yomon aloqada kutish qisqardi: masalan, katta chek bir daqiqa o'rniga taxminan 6 soniyadan keyin navbatga o'tadi.
- **Qarz va smenadagi pul.** Qarzga sotuvda oldindan to'lovni naqd yoki naqdsiz qabul qilish mumkin — naqdsiz qismi smena naqd puliga qo'shilmaydi. Jami 0 bo'lgan chekni (hammasiga 100 % chegirma) server qabul qilmaydi: kassa buni to'lovdan oldin aytadi, savat saqlanadi. Oddiy chekda 100 % chegirmali vaznli tovar endi «minus 1 tiyin» bermaydi.
- **Aloqasiz smena va qaytarish.** Ochiq smenaning X hisoboti internetsiz ham, shu kassa ma'lumotlari bo'yicha tuziladi. «Hali serverda emas» aloqasiz qilingan qaytarishlar va qarz to'lovlarini hisobga oladi. Vaznli tovarni aloqasiz qaytarish tuzatildi — 100 % ga yaqin chegirmada va pastga yaxlitlashda.
- **Serverning tushunarli rad javoblari.** Huquqsiz xarid narxidan past sotuvda tovar nomi ko'rinadi. Yetkazib beruvchida takroriy yuk xati raqami, 0 narx, xarid narxidan past narx va nazorat raqami xato shtrix-kodda dastur baribir saqlashni so'raydi.
- **Oddiy kassa va qulayliklar.** Yirik tugmali yengil ko'rinish (odatda o'chiq). Cheksiz narxni tekshirish, xodim huquqi bilan chekda narxni o'zgartirish, kutishdagi chek va «qidiruvni eslab qolish» (sozlamalardan yoqiladi), qotib qolmaydigan qidiruv, dasturning o'z ekran klaviaturasi (odatda o'chiq).
- **Sensorli ekran va savat.** «Sozlamalar → Ekran»da «Avto / Yoqilgan / O'chirilgan» rejimi; sensor belgisi yo'q kichik ekranlarda kassa bir marta so'raydi. Tugma va qatorlar yirikroq. Uzun chekda ham tovar ikki bosishda o'chiriladi.
- **Chek va QR chop etish.** QR rasm sifatida chop etiladi — uning o'rniga matn chiqargan printerlarda ham ishlaydi. QR o'lchami, joyi, yozuvi hamda yuqori va pastki chekkalar sozlanadi. Ixcham chek yoqilgan bo'lsa, PDF ham ixcham.
- **Ichki LPT-printerli monobloklar.** Printer tanlashga parallel portlarni qidirish va portni qo'lda tanlash qo'shildi. Bunday monoblokda bu hali tekshirilmagan — chop etmasa, qo'llab-quvvatlashga yozing.
- **Qabul va xaridlar.** Mahsulotni to'g'ridan-to'g'ri qabuldan o'zgartirish mumkin; kirim qoralamalari, mahsulotlarni to'plab tanlash, skaner bilan solishtirish, «Bonus» va chegirma, yuk xati faylidagi chegirma yetkazib beruvchi qarzida hisobga olinadi. Telefondan skan to'plagich. «Go'sht chiqishi» kirimi tiyinigacha to'g'ri keladi.
- **Ombor va narx yorliqlari.** «Do'konni tekshirish» (narxsiz, shtrix-kodsiz, minusdagi tovarlar va boshqalar), bir nechta mahsulotli hisobdan chiqarish akti, belgilangan mahsulotlar ustida amallar, mahsulot rasmlari, yangi mahsulot uchun qisqa forma, yangi «Peshtaxta narx yorliqlari» oynasi.
- **Egasi dasturi va xodimlar.** Qo'ng'iroqcha (yaroqlilik muddatlari va qoldiqlar), sevimli bo'limlar, xodim uchun kirish eslatmasi va QR-beydj, qo'llab-quvvatlashga murojaat.
- **Tahlilda qarz to'lovlari.** Yangi «Davr bo'yicha qarz to'lovlari» bloki naqd, naqdsiz va jami summani ko'rsatadi: kassada «Analitika» varag'ida, egasi dasturida «Tushum va to'lovlar» bo'limida. Tahlilning Word hisobotida — alohida qatorlarda.
- **Takrorsiz sozlamalar.** Takroriy tugmalar olib tashlandi: «Tezkor tugmalar» va ☰ menyu bandi bitta «Sozlamalar → Tugmalar» sahifasini ochadi, «Monitor» sahifasida bitta «Monitorda ko‘rsatish / Yashirish» tugmasi bor, chek shrifti o‘lchami bir joyda tanlanadi.
- **Nur Maslahatchida tayyor so'rovlar.** Egasi dasturida maslahatchining bo'sh ekranida bo'limlar bo'yicha tayyor so'rovlar bor: so'rov maydonga yoziladi, o'zingiz yuborasiz.
- **Telefon raqami.** Dastur egasi va administratordan telefon raqamini ko'rsatishni so'rashi mumkin — bu sotuvga xalaqit bermaydi. Xodim yaratishda telefon majburiy.
- **Tuzatishlar.** «Kategoriyasiz» kategoriyani haqiqatan olib tashlaydi; «Sozlamalar → Amallar»dagi bonus foizi saqlanadi; yetkazib beruvchiga qarz qabuldan keyin darhol yangilanadi; qarz to'lovi tarixida yopilgan qarzlar ko'rinadi; yetkazib beruvchi qarzi qisman to'langanda dastur endi kassa xarajati yozilmagan deb xato yozmaydi; yozuvlar do'kon turiga mos.
- **Obuna.** Obuna muddati tugagan bo'lsa, dastur tushunarli xabar bilan kirish ekraniga qaytaradi; ma'lumotlar va yuborilmagan sotuvlar saqlanadi.
- **Boshqalar.** Zaif monobloklarda qotish sabablari kamaydi; yangi versiya qayta ishga tushirmasdan ko'rinadi; Linux'da «Yangilanishlarni tekshirish» yangi versiyani yuklab olishga imkon beradi; Marketpleysda funksiyalarning yangi sahifalari; yangi filial qo'llab-quvvatlash orqali qo'shiladi; tarozilar bo'yicha qo'llanma yangilandi.

### Chiqarishdan oldin tekshirildi

- Hisob-kitoblarning avtomatik testlari: 6908 tadan 6908 tasi.
- Oyna testlari: birinchi ishga tushirishda 4698 tadan 4693 tasi, 4 tasi o‘tkazib yuborildi, 1 ta test alohida takrorlanganda o‘tdi; oxirgi tuzatishlardan keyin ombor, qabul, yuk xatlari va yetkazib beruvchilar bo‘limlari (749 tadan 749) va egasi dasturi (416 tadan 415, 1 tasi o‘tkazib yuborildi) qayta tekshirildi.
- Ekran suratlari: 300 tadan 300.
- Windows, Android va Linux yig‘malari xatosiz.
- Sinov hisobida jonli (Windows): naqd, naqdsiz va aralash sotuvlar; naqd va naqdsiz oldindan to‘lovli qarzga sotuv — smena naqd puli faqat naqd qismiga ko‘payadi; 100 % chegirmada rad, savat saqlanadi; chekdagi «Xarajat»; to‘liq qaytarish; qarzni naqd va naqdsiz to‘lash, egasi dasturidagi «Davr bo‘yicha qarz to‘lovlari» bloki va Word hisoboti; X-hisobot; kechagi smenaning avtomatik yopilishi; ixcham chek PDF'i; yubormasdan «Tarozilar» oynasi; mahsulot kartochkasi bo‘yicha rad javoblari; darhol to‘langan va qarzga qabul; takroriy yuk xati raqami («O‘tkazmaslik» va «Yana o‘tkazish»); yetkazib beruvchi qarzini qisman va to‘liq to‘lash.
- Jonli tekshirilmadi: eKassa fiskal cheki; haqiqiy printerda chop etish (chek, yorliq, QR); ichki LPT-printerli monoblok; tarozilar va ularga narx yuborish; qurilmalarda Android va Linux; kassadagi «Analitika» varag‘i; «Mini» va «O‘zimniki» tariflari; to‘lov paytida aloqa uzilishi va navbatdagi cheklarga server rad javoblari; chegirma limiti bor yoki xarid narxidan past sotish huquqi yo‘q kassir; qaytarishdagi bonuslar.
