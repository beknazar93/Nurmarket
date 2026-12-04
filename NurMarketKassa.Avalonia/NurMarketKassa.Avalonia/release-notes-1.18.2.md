## v1.18.2

**ТЕСТОВАЯ ВЕРСИЯ — проверка перед выпуском клиентам.** Сынамык версия — кардарларга чыгаруудан мурун текшерүү. Test version — checked before release to customers.

Оплата проходит моментально — чек уходит на сервер в фоне. В тарифе «Стандарт» открыты платные функции. Новая «Простая касса», долг на «Старте» бесплатно, удобнее приёмка, склад и ценники, колокольчик уведомлений в программе владельца. Всё из 1.18.1 сохраняется.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса для Windows (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.2.tar.gz`; Android — `nurmarket-kassa-android-1.18.2.apk`.

Обновление не сбрасывает ваши настройки и данные. Новые возможности с переключателем («Простая касса», своя экранная клавиатура, «Запомнить последний поиск», отложенный чек, короткая форма товара) по умолчанию выключены. На Android и Linux часть пунктов, относящихся к программе владельца и Windows, может отсутствовать.

---

# Русский

### Что нового

#### Главное

- **Оплата моментальная: чек уходит на сервер в фоне.** Нажали «Оплатить» — чек сразу оформлен, ящик открыт, можно обслуживать следующего покупателя; на сервер чек отправляется в фоне с тем же ключом (продажа не задваивается), пока идёт отправка — статус «Отправляется…», а не «офлайн». Медленный ответ сервера больше не переводит кассу в «Автономно». Если сервер не принял чек (цена, лимит долга, закрытая смена и т. п.), кассир сразу видит уведомление с причиной, чек — в «Требует проверки». Так работают наличные, безнал, смешанная и «в долг» (если клиент и лимит известны кассе); чек с бонусами клиента и фискальный чек eKassa ждут ответ сервера, как раньше.
- **В тарифе «Стандарт» открыто всё.** Весы, языковой пакет, редактор этикеток, ценники, аналитика склада, учёт сотрудников, Excel/Word, Телеграм-бот и другие платные функции Маркетплейса работают без ключей и покупок — «Входит в ваш тариф». Другие тарифы не изменились.
- **Простая касса.** Облегчённый вид с крупными кнопками: быстрые товары, количество, +, −, изменить товар, отложка, доп. функции, универсальный товар, удалить, оплата; чек таблицей, «Итого / Получено / Сдача». Набор и порядок кнопок, клавиши F1–F12 с подписями и «Моя панель» с товарами настраиваются. По умолчанию выключено: Настройки → Экран → «Простая касса»; назад — кнопка «Обычная касса».
- **Долг на «Старте» — бесплатно.** На тарифе «Старт» без доплаты: продажа «в долг» (покупатель по имени и телефону, частичная предоплата наличными или безналом), приём оплаты долга и список должников с суммами и чеками. Напоминания должникам, долги по давности и отложенные чеки — в пакете «Долги и отложенные чеки» и на «Стандарте». Права сотрудников действуют.

#### Касса

- **Проверка цены без чека.** В меню ☰ → «Проверка цены»: отсканируйте товар или наберите название — крупно цена, за какую единицу, оптовая цена и остаток. Чек не меняется.
- **Изменить цену товара в чеке.** В окне скидки на позицию — «Изменить цену товара» (по праву сотрудника, а при включённой защите — по коду владельца). Цена меняется только в этом чеке, кто, когда, было и стало — в журнале.
- **Отложенный чек.** В «Настройки → Операции» можно включить «Отложенный чек остаётся отложенным, пока не откроют сами». По умолчанию выключено.
- **Запомнить последний поиск.** Настройки → Операции: набранное в поиске кассы не стирается после добавления товара и остаётся после перезапуска. Текст выделен — новый набор заменяет его, скан в поиск не записывается. По умолчанию выключено.
- **Своя экранная клавиатура.** Настройки → Экран → «Своя экранная клавиатура» (по умолчанию выключена, клавиатура Windows остаётся): русская, кыргызская (ө, ү, ң) и английская раскладки, цифры, крупные клавиши. Не забирает фокус, не закрывает поле ввода, не мешает сканеру и обычной клавиатуре. Кнопки «Оплатить» и «Отмена» остаются над клавиатурой, первый набор в выделенной сумме «Получено» заменяет её.
- **Рассрочка — по виду магазина.** Флажок «Рассрочка» при продаже «в долг» есть в «Электронике», «Одежде» и «Строймаге» — на любом тарифе, и на «Старте» без пакета долгов. В остальных видах магазина новую рассрочку оформить нельзя; уже оформленные показываются и оплачиваются как раньше.

#### Приёмка и закупки

- **Изменить товар прямо из приёмки.** Кнопка «✎ Изменить товар» у строки приёмки, закупки по накладной и накладной прихода открывает карточку товара; после сохранения строка и каталог обновляются, приёмка не теряется.
- **Приёмка: черновики, выбор пачкой, сверка.** В «Закупках → Приём» приход можно отложить («Черновики») и начать другой, выбрать сразу несколько товаров поставщика, изменить поставщика на месте, написать комментарий и сверить принятое сканером. В списке закупок — «Итоги по дням». Наценка в карточке товара пересчитывается сразу при изменении цен.
- **Закупки → Приём.** Кнопки «Из списка» и «+ Новый товар», можно вписать сумму строки, отметить «Бонус» (без долга поставщику) или дать скидку процентом либо ценой. «Загрузить накладную» — в программе владельца.
- **Накопитель сканов с телефона.** Обойдите зал с телефоном и перенесите всё разом в приёмку, ревизию или чек. Включается в меню кассы «Накопитель сканов с телефона…».
- **Двойное нажатие — изменить.** Двойное нажатие на поставщика или на товар в карточке поставщика открывает окно изменения (с учётом прав).

#### Склад, ценники, весы

- **Проверка магазина.** Кнопка «Проверка магазина» в шапке склада: товары без цены, штрихкода и категории, минусовые остатки, цена ниже закупки, сроки годности, неотправленные чеки, давно не было копии базы. У каждой находки — переход к исправлению. Проверка только смотрит и сама ничего не меняет.
- **Акт списания из нескольких товаров.** В «Списании» можно списать несколько товаров одним документом: причины, в том числе «Подарок», и итог списаний за выбранный период. Нужна связь с сервером.
- **Действия над отмеченными товарами.** На складе отметьте товары — «Действия ▾»: сменить категорию, изменить цену, отправить в архив (только товары без остатка, с подтверждением). Выгрузка в Excel — по категории.
- **Фото товара.** В «⋯» товара — все фото: «Сделать главным» и «Удалить» (с подтверждением).
- **Короткая форма нового товара.** В окне нового товара — кнопка «Короткая форма»: только основные поля, остальное под «Дополнительно». По умолчанию выключена, выбор запоминается.
- **Одна «Печать» и «Ценники на полки».** В «Штрихкодах и ценниках» быстрая и подробная печать объединены: «Печать», а подробные настройки — кнопка «Все настройки печати». Новое окно «Ценники на полки»: поиск и сканер, категория, «Изменились цены», печать. Ваши шаблоны и настройки не менялись.
- **Окно «Весы» проще.** Редкие настройки убраны под «Дополнительно». У новых весов автоотправка цен включена и начинает работать после первой отправки кнопкой; у уже настроенных всё осталось как было.

#### Программа владельца, сотрудники, поддержка

- **Колокольчик уведомлений в программе владельца: сроки годности и остатки.** Просроченные и истекающие за 7/30 дней товары, «нет в наличии», «заканчивается», «в минусе»; клик открывает «Склад» с товаром или фильтром; в сводке — «Требует внимания».
- **Избранное и недавние разделы у владельца.** В программе владельца под меню — «Избранное и недавние»: отметьте нужные разделы звёздочкой и возвращайтесь к последним открытым. Поиск раздела по-прежнему Ctrl+K.
- **Готовые запросы Нур Советника.** На пустом экране — разделы «Продажи», «Товары», «Склад», «Финансы», «Долги», «Смены» с подробными запросами. Запрос и прежние карточки теперь встают в поле — отправляете вы. Под ответом — «Почему так?» и «Дальше», пока советник работает — видно, что он смотрит, на вопрос про неделю — выручка, чеки и средний чек к прошлой неделе.
- **Памятка входа для сотрудника.** После создания сотрудника — памятка: логин, пароль (только в этот момент), адрес входа и QR-бейдж; печать или PDF. Программа пароль нигде не сохраняет — храните памятку надёжно.
- **Сообщить об ошибке или предложить функцию.** В окне «Тех. поддержка»: опишите — программа соберёт текст с версией и видом магазина, скроет пароли, телефоны и номера карт. Его можно открыть в WhatsApp поддержки или скопировать; сама программа ничего не отправляет.
- **Новая версия видна без перезапуска.** Касса проверяет обновления не только при запуске, но и раз в несколько часов. Появляется только значок «Доступна версия» в шапке: сама ничего не ставит и окон не открывает.

### Что станет иначе в привычной работе

- Оплата проходит сразу, а ответ сервера приходит позже. Если сервер откажет, вы увидите уведомление с причиной, а чек будет в «Требует проверки». Чек, напечатанный сразу, может быть без номера сервера и QR. Фискальный чек eKassa и чек с бонусами клиента по-прежнему ждут сервер.
- Денежный ящик открывается сразу после записи чека, до печати.
- Тариф «Стандарт»: платные функции открыты без ключей. «Лояльность», «Ремонт» и «Trade-in» сами не включаются — есть кнопка «Включить». Начисления за модули считает сервер: после включения проверьте сумму тарифа на сайте.
- Новую рассрочку можно оформить только в «Электронике», «Одежде» и «Строймаге».
- «Быстрая» и подробная печать ценников объединены в «Печать»; в окне «Весы» редкие настройки — под «Дополнительно». У новых весов автоотправка цен включена и начинает работать после первой отправки кнопкой.
- В Нур Советнике карточки-подсказки вставляют запрос в поле — отправляете вы.

### Исправлено

| Было | Стало |
|---|---|
| Смена в 23:59 не закрывалась, пока не нажать «ОК» на предупреждении | Предупреждение показывается в углу, закрытие идёт само |
| Колонки со скидкой в файле накладной пропускались | Закупочная цена и долг поставщику считаются со скидкой |
| Весовой товар со скидкой около 100 % не возвращался без связи | Возвращается |
| Медленный сервер задерживал окно оплаты | Сверка смены перед оплатой ждёт не дольше секунды |
| Ссылка QR электронного чека и сеть могли задерживать печать | Ссылку ждём не дольше секунды; не успела — чек без QR |
| При наборе в поиске ввод подвисал, Enter сразу после набора мог открыть оплату | Список обновляется легче; Enter добавляет набранный товар |
| Подсказка поиска висела поверх первого ряда товаров | На сенсорном экране не всплывает, с мышью — над полем |
| В «Оплата долга → История» не было погашенных долгов | Они видны в «Погашенных продажах» |
| Раскрытие разделов настроек считалось несохранённым изменением | Больше не считается |
| На 1024×640 строка приёмки с упаковками не помещалась | Помещается; кнопки стали удобнее |
| На слабых моноблоках касса сама запускала полную очистку памяти, останавливающую экран | Не запускает; клавиатура Windows открывается в фоне. Пропадут ли зависания на вашем компьютере, нужно проверить после обновления |
| Долг поставщику обновлялся не сразу после приёмки | Обновляется сразу |

### Проверено перед выпуском

- Автоматические тесты расчётов: 6369 из 6369.
- Тесты окон по изменённым разделам: 2335 из 2340 с первого прогона, 1 пропущен; 4 упавших повторены отдельно и прошли; поставщики, долг и возврат поставщику: 29 из 29.
- Снимки экранов: 300 из 300.
- Сборки Windows, Android и Linux.
- Вживую на тестовой учётной записи (Windows): оплата в фоне, долг и оплата долга, приёмка, «Простая касса», проверка цены, своя клавиатура — часть исправлений после этой проверки подтверждена только тестами.
- Не проверено вживую: настоящие принтер, денежный ящик, весы и eKassa, работа при отключённой сети, Android и Linux на устройствах.

---

# Кыргызча

### Эмнелер жаңы

#### Негизгиси

- **Төлөм заматта: чек серверге фондо кетет.** «Төлөө» басылды — чек дароо түзүлдү, суурма ачылды; чек серверге ошол эле ачкыч менен фондо жөнөтүлөт (сатуу эки эселенбейт), абалы «Жөнөтүлүүдө…», «офлайн» эмес. Жай жооп кассаны «Автономдуу» режимге которбойт. Сервер чекти кабыл албаса, кассир себеби менен билдирүүнү дароо көрөт, чек — «Текшерүү керек». Бонустары бар чек жана eKassa фискалдык чеги серверди мурдагыдай күтөт.
- **«Стандарт» тарифинде баары ачык.** Маркетплейстин акылуу функциялары ачкычсыз иштейт — «Тарифиңизге кирет».
- **Жөнөкөй касса.** Чоң баскычтуу жеңилдетилген көрүнүш: ыкчам товарлар, саны, +, −, товарды өзгөртүү, кийинкиге, кошумча функциялар, универсалдуу товар, өчүрүү, төлөө; чек таблица түрүндө, «Жыйынтыгы / Алынды / Кайтарым». Баскычтардын топтому жана тартиби, F1–F12 клавишалары жазуулары менен жана товарлуу «Менин панелим» ыңгайлаштырылат. Демейки өчүк: Жөндөөлөр → Экран → «Жөнөкөй касса»; кайтуу — «Кадимки касса» баскычы.
- **«Старт» тарифинде карыз — бекер.** «Старт» тарифинде кошумча төлөмсүз: «карызга» сатуу (кардар аты жана телефону менен, жарым-жартылай накталай же накталай эмес алдын ала төлөм), карыз төлөмүн кабыл алуу жана суммалары менен чектери бар карыздарлар тизмеси. Карыздарларга эскертүү, карыздар эскилиги боюнча жана калтырылган чектер — «Карыздар жана кийинкиге калтырылган чектер» топтомунда жана «Стандарт» тарифинде. Кызматкерлердин укуктары сакталат.

#### Касса

- **Чексиз бааны текшерүү.** ☰ менюсу → «Бааны текшерүү»: товарды сканерлеңиз же аталышын жазыңыз — баасы чоң, кайсы бирдик үчүн, дүң баасы жана калдыгы. Чек өзгөрбөйт.
- **Чекте товардын баасын өзгөртүү.** Позицияга арзандатуу терезесинде — «Товардын баасын өзгөртүү» (кызматкердин укугу боюнча, коргоо күйсө — ээсинин коду менен). Баа ушул чекте гана өзгөрөт, ким, качан, мурда жана азыр — журналда.
- **Калтырылган чек.** «Жөндөөлөр → Операциялар» бөлүмүндө «Калтырылган чек өзүңүз ачканга чейин калтырылган бойдон калат» күйгүзсө болот. Демейде өчүк.
- **Акыркы издөөнү эстеп калуу.** Жөндөөлөр → Операциялар: кассанын издөөсүнө жазылган текст товар кошулгандан кийин өчпөйт жана кайра ишке киргизгенде да калат. Текст белгиленген — жаңы жазуу аны алмаштырат, скан издөөгө жазылбайт. Демейде өчүк.
- **Программанын өз экрандык клавиатурасы.** Жөндөөлөр → Экран → «Программанын өз экрандык клавиатурасы» (демейде өчүк, Windows клавиатурасы калат): орусча, кыргызча (ө, ү, ң), англисче жана сандар, чоң баскычтар. Фокусту албайт, киргизүү талаасын жаппайт, сканерге жана кадимки клавиатурага тоскоол болбойт. «Төлөө» жана «Жокко чыгаруу» баскычтары клавиатуранын үстүндө калат, белгиленген «Алынды» суммасына биринчи жазуу аны алмаштырат.
- **Бөлүп төлөө — дүкөндүн түрүнө жараша.** «Карызга» сатууда «Бөлүп төлөө» белгиси «Электроника», «Кийим» жана «Курулуш материалдары» дүкөндөрүндө бар — каалаган тарифте, «Старт» тарифинде карыз топтомусуз да. Башка дүкөн түрлөрүндө жаңы бөлүп төлөө түзүлбөйт; мурда түзүлгөндөрү мурдагыдай көрсөтүлөт жана төлөнөт.

#### Кабыл алуу жана сатып алуулар

- **Товарды кабыл алуудан эле өзгөртүү.** Кабыл алуу сабындагы «✎ Товарды өзгөртүү» баскычы товардын карточкасын ачат; сап жана каталог жаңыланат.
- **Кабыл алуу: долбоорлор, топтоп тандоо, салыштыруу.** «Сатып алуулар → Кабыл алуу» бөлүмүндө киримди кийинге калтырып («Долбоорлор»), башкасын баштаса, жеткирүүчүнүн бир нече товарын бир жолу тандаса, жеткирүүчүнү ошол жерден өзгөртсө, комментарий жазса жана кабыл алынганды сканер менен салыштырса болот. Сатып алуулар тизмесинде — «Күндүк жыйынтык». Товар карточкасындагы үстөк баа өзгөргөндө дароо кайра эсептелет.
- **Сатып алуулар → Кабыл алуу.** «Тизмеден» жана «+ Жаңы товар» баскычтары, саптын суммасын жазса, «Бонус» (жеткирүүчүгө карызсыз) белгилесе же пайыз же баа менен арзандатуу берсе болот. «Накладнойду жүктөө» — ээсинин программасында.
- **Телефондон скан топтогуч.** Залды телефон менен кыдырып, баарын бир жолу кабыл алууга, ревизияга же чекке которуңуз. Кассанын менюсунан «Телефон скан топтогучу…» аркылуу күйгүзүлөт.
- **Эки жолу басуу — өзгөртүү.** Жеткирүүчүнү же анын карточкасындагы товарды эки жолу басуу өзгөртүү терезесин ачат (укуктарга жараша).

#### Кампа, баа энбелгилери, таразалар

- **Дүкөндү текшерүү.** Кампанын жогору жагындагы «Дүкөндү текшерүү» баскычы: баасы, штрихкоду жана категориясы жок товарлар, терс калдыктар, сатып алуудан төмөн баа, жарамдуулук мөөнөтү, жөнөтүлбөгөн чектер, базанын көчүрмөсү көптөн бери жок. Ар бир табылгадан оңдоого өтүүгө болот. Текшерүү жөн гана карайт, өзү эч нерсени өзгөртпөйт.
- **Бир нече товардан эсептен чыгаруу актысы.** «Эсептен чыгаруу» бөлүмүндө бир нече товарды бир документ менен эсептен чыгарууга болот: себептер, анын ичинде «Белек», жана тандалган мезгил боюнча жыйынтык. Сервер менен байланыш керек.
- **Белгиленген товарлар үчүн аракеттер.** Кампада товарларды белгилеңиз — «Аракеттер ▾»: категорияны алмаштыруу, бааны өзгөртүү, архивге жөнөтүү (калдыгы жок товарлар гана, ырастоо менен). Excelге категория боюнча жүктөө.
- **Товардын сүрөттөрү.** Товардын «⋯» менюсунда — бардык сүрөттөр: «Негизги кылуу» жана «Өчүрүү» (ырастоо менен).
- **Жаңы товардын кыска формасы.** Жаңы товар терезесинде — «Кыска форма» баскычы: негизги талаалар гана, калганы «Кошумча» астында. Демейде өчүк, тандоо эсте калат.
- **Бир «Басуу» жана «Текчелерге баа белгилери».** «Штрихкоддор жана баа энбелгилери» бөлүмүндө тез жана толук басуу бириктирилди; толук жөндөөлөр — «Басуунун бардык жөндөөлөрү». Жаңы «Текчелерге баа белгилери» терезеси: издөө жана сканер, категория, баасы өзгөргөндөр, басуу. Сиздин калыптар жана жөндөөлөр өзгөргөн жок.
- **«Таразалар» терезеси жөнөкөй.** Сейрек жөндөөлөр «Кошумча» астына жашырылды. Жаңы таразаларда бааларды автожөнөтүү күйгүзүлгөн жана баскыч менен биринчи жөнөтүүдөн кийин иштей баштайт; мурда жөндөлгөндөрдө баары мурдагыдай.

#### Ээсинин программасы, кызматкерлер, колдоо

- **Ээсинин программасында билдирүү коңгуроосу.** Жарамдуулук мөөнөттөрү жана калдыктар (жок, түгөнүп баратат, минуста).
- **Ээсинде тандалма жана акыркы бөлүмдөр.** Ээсинин программасында менюнун астында — «Тандалмалар жана акыркылар»: керектүү бөлүмдөрдү жылдызча менен белгилеңиз жана акыркы ачылгандарга кайтыңыз. Бөлүм издөө мурдагыдай Ctrl+K.
- **Нур Кеңешчинин даяр суроолору.** Бош экранда «Сатуу», «Товарлар», «Кампа», «Финансы», «Карыздар», «Сменалар» бөлүмдөрү жана толук суроолор бар. Суроо жана мурунку карточкалар эми талаага коюлат — өзүңүз жөнөтөсүз. Жооптун астында — «Эмне үчүн мындай?» жана кийинки кадам, кеңешчи иштеп жатканда эмнени карап жатканы көрүнөт, жума жөнүндө суроого — киреше, чектер жана орточо чек өткөн жумага салыштырмалуу.
- **Кызматкер үчүн кирүү эскертмеси.** Кызматкер түзүлгөндөн кийин — эскертме: логин, пароль (ушул учурда гана), кирүү дареги жана QR-бейдж; басып чыгаруу же PDF. Программа паролду эч жерде сактабайт — эскертмени бекем сактаңыз.
- **Ката тууралуу билдирүү же функция сунуштоо.** «Тех. колдоо» терезесинде: жазып бериңиз — программа версия жана дүкөндүн түрү менен текст түзөт, паролдорду, телефондорду жана карта номерлерин жашырат. Аны колдоонун WhatsApp'ында ачууга же көчүрүүгө болот; программа өзү эч нерсе жөнөтпөйт.
- **Жаңы версия кайра иштетпестен көрүнөт.** Касса жаңыртууларды ачылганда гана эмес, бир нече саатта бир текшерет. Жогорку тилкеде «Жаңы версия бар» белгиси гана чыгат: өзү эч нерсе орнотпойт жана терезе ачпайт.

### Көнүмүш иште эмне башкача болот

- Төлөм дароо өтөт, сервердин жообу кийин келет. Сервер баш тартса, себеби менен билдирүү көрөсүз, чек «Текшерүү керек» бөлүмүндө болот. Дароо басылган чекте сервердин номери жана QR болбошу мүмкүн. eKassa фискалдык чеги жана кардардын бонустары бар чек серверди мурдагыдай күтөт.
- Акча суурмасы чек жазылгандан кийин дароо, басып чыгаруудан мурун ачылат.
- «Стандарт» тарифи: акылуу функциялар ачкычсыз ачык. «Лоялдуулук», «Оңдоо» жана «Trade-in» өзү күйбөйт — «Күйгүзүү» баскычы бар. Модулдар үчүн төлөмдү сервер эсептейт: күйгүзгөндөн кийин сайттан тарифтин суммасын текшериңиз.
- Жаңы бөлүп төлөөнү «Электроника», «Кийим» жана «Курулуш материалдары» дүкөндөрүндө гана түзүүгө болот.
- Баа энбелгилерин тез жана толук басуу «Басуу» болуп бириктирилди; «Таразалар» терезесинде сейрек жөндөөлөр «Кошумча» астында. Жаңы таразаларда бааларды автожөнөтүү күйгүзүлгөн жана баскыч менен биринчи жөнөтүүдөн кийин иштейт.
- Нур Кеңешчиде кеңеш карточкалары суроону талаага коет — өзүңүз жөнөтөсүз.

### Оңдолду

| Мурда | Эми |
|---|---|
| Эскертүүдө «ОК» басылмайынча 23:59дагы смена жабылчу эмес | Эскертүү бурчта көрсөтүлөт, жабуу өзү жүрөт |
| Накладной файлындагы арзандатуу мамычалары калтырылчу | Сатып алуу баасы жана жеткирүүчүгө карыз арзандатуу менен эсептелет |
| 100 % жакын арзандатылган тартылма товар байланышсыз кайтарылчу эмес | Кайтарылат |
| Жай сервер төлөм терезесин кармачу | Төлөм алдында сменаны салыштыруу бир секунддан ашык күтпөйт |
| Электрондук чектин QR шилтемеси жана тармак басууну кармашы мүмкүн эле | Шилтеме бир секунддан ашык күтүлбөйт; үлгүрбөсө — чек QR жок |
| Издөөгө жазганда киргизүү токтоп, жазгандан кийинки Enter төлөмдү ачышы мүмкүн эле | Тизме жеңил жаңыланат; Enter жазылган товарды кошот |
| Издөө кеңеши товарлардын биринчи катарын жапчу | Сенсордук экранда чыкпайт, чычкан менен — талаанын үстүндө |
| «Карыз төлөө → Тарых» бөлүмүндө жабылган карыздар жок эле | «Жабылган сатууларда» көрүнөт |
| Жөндөө бөлүмдөрүн ачуу сакталбаган өзгөртүү деп эсептелчү | Эми эсептелбейт |
| 1024×640 экранда таңгактуу кабыл алуу сабы батчу эмес | Батат; баскычтар ыңгайлуу болду |
| Алсыз моноблоктордо касса экранды токтоткон эс тутумду толук тазалоону өзү баштачу | Баштабайт; Windows клавиатурасы фондо ачылат. Сиздин компьютерде катып калуу жоголгонун жаңыртуудан кийин текшерүү керек |
| Жеткирүүчүгө карыз кабыл алуудан кийин дароо жаңыланчу эмес | Дароо жаңыланат |

### Чыгаруудан мурун текшерилди

- Эсептөөлөрдүн автоматтык тесттери: 6369дан 6369.
- Өзгөргөн бөлүмдөр боюнча терезе тесттери: биринчи прогондо 2340тан 2335, 1 өткөрүлдү; жыгылган 4өө өзүнчө кайталанып өттү; жеткирүүчүлөр, карыз жана жеткирүүчүгө кайтаруу: 29дан 29.
- Экран сүрөттөрү: 300дөн 300.
- Windows, Android жана Linux жыйнактары.
- Тесттик эсепте жандуу (Windows): фондогу төлөм, карыз жана карыз төлөө, кабыл алуу, «Жөнөкөй касса», бааны текшерүү, программанын клавиатурасы — бул текшерүүдөн кийинки оңдоолордун бир бөлүгү тесттер менен гана ырасталган.
- Жандуу текшерилген жок: чыныгы принтер, акча суурмасы, таразалар жана eKassa, тармак өчүк учурдагы иш, түзмөктөрдөгү Android жана Linux.

---

# English

### What's new

#### Highlights

- **Instant payment: the receipt goes to the server in the background.** Press “Pay” — the receipt is completed at once and the drawer opens; it is sent to the server in the background with the same key (never doubled), status “Sending…”, not “offline”. A slow reply no longer switches the till to “Autonomous”. If the server rejects the receipt, the cashier sees a notice with the reason and the receipt goes to “Needs review”. A receipt with bonus points and the eKassa fiscal receipt wait for the server as before.
- **Everything is open on the “Standard” plan.** Paid Marketplace features work without keys — “Included in your plan”.
- **Simple register.** A lighter view with large buttons: quick products, quantity, +, −, change item, hold, more, custom item, delete, pay; the receipt as a table with “Total / Received / Change”. The set and order of buttons, F1–F12 keys with labels and “My panel” with products can be customised. Off by default: Settings → Screen → “Simple register”; to go back use the “Standard register” button.
- **Debts on “Start” — free.** On the “Start” plan at no extra charge: selling on credit (customer by name and phone, partial cash or non-cash prepayment), taking debt payments and a debtor list with sums and receipts. Debt reminders, debts by age and parked receipts stay in the “Debts and parked receipts” pack and in “Standard”. Staff rights apply.

#### Till

- **Price check without a receipt.** ☰ menu → “Price check”: scan a product or type its name to see the price in large type, the unit, wholesale price and stock. The receipt stays unchanged.
- **Change a product price on the receipt.** The line discount window now has “Change the product price” (staff right, or the owner code when the guard is on). The price changes on this receipt only; who, when, old and new price are logged.
- **Held receipt.** In “Settings → Operations” you can turn on “A held receipt stays held until you open it yourself”. Off by default.
- **Remember the last search.** Settings → Operations: text typed in the till search is not cleared after adding a product and survives a restart. It stays selected, so new typing replaces it, and a scan is not saved into the search. Off by default.
- **The program's own on-screen keyboard.** Settings → Screen → “The program's own on-screen keyboard” (off by default, the Windows keyboard stays): Russian, Kyrgyz (ө, ү, ң) and English layouts, digits, large keys. It does not take the focus, does not cover the input field and does not disturb the scanner or a physical keyboard. “Pay” and “Cancel” stay above the keyboard, and the first typing into the selected “Received” amount replaces it.
- **Instalments depend on the shop type.** The “Instalments” box in a sale on credit is there in electronics, clothing and building-materials shops — on any plan, including “Start” without the debts pack. Other shop types cannot create new instalments; existing ones are shown and paid as before.

#### Receiving and purchases

- **Edit a product right from receiving.** The “✎ Edit product” button on a receiving line opens the product card; the line and catalogue update.
- **Receiving: drafts, multi-select, verification.** In Purchases → Receiving you can put a receipt aside (Drafts) and start another, pick several supplier products at once, edit the supplier in place, add a comment and verify the goods with the scanner. The purchases list has Daily totals. The markup in the product card is recalculated as soon as prices change.
- **Purchases → Receiving.** “From list” and “+ New product” buttons, type the line total, mark a “Bonus” (no supplier debt) or give a discount as a percent or a price. “Load an invoice” is in the owner program.
- **Phone scan collector.** Walk the floor with the phone and move everything at once into receiving, stock count or the receipt. Turn it on in the till menu: Phone scan collector…
- **Double click to edit.** A double click on a supplier or on a product in the supplier card opens the edit window (according to rights).

#### Warehouse, price tags, scales

- **Shop check.** The “Shop check” button in the warehouse header: products without a price, barcode or category, negative stock, price below cost, expiry dates, unsent receipts, no database backup for a long time. Each finding leads to the fix. The check only looks and changes nothing by itself.
- **Write-off document with several products.** In “Write-off” several products can be written off in one document: reasons, including “Gift”, and the total for the chosen period. A server connection is required.
- **Actions on ticked products.** Tick products in the warehouse — “Actions ▾”: change the category, change the price, archive (only products with no stock, with confirmation). Excel export by category.
- **Product photos.** In the product “⋯” menu — all photos: “Make main” and “Delete” (with confirmation).
- **Short form for a new product.** The new product window has a “Short form” button: only the main fields, the rest under “More”. Off by default, the choice is remembered.
- **One “Print” and “Shelf price tags”.** In barcodes and price tags the quick and the detailed print are merged: “Print”, with the detailed settings behind “All print settings”. A new shelf price tags window: search and scanner, category, changed prices, printing. Your templates and settings are unchanged.
- **A simpler “Scales” window.** Rare settings moved under “More options”. For new scales auto-sending of prices is on and starts after the first manual send; scales already set up stay as they were.

#### Owner program, staff, support

- **Notification bell in the owner program.** Expiry dates and stock (out of stock, running low, negative).
- **Favorite and recent sections for the owner.** In the owner program under the menu — “Favorites and recent”: star the sections you need and return to the last opened ones. Section search is still Ctrl+K.
- **Ready prompts in Nur Advisor.** The empty screen has sections Sales, Products, Stock, Finance, Debts and Shifts with detailed prompts. A prompt and the former cards now go into the input box — you send them. Under an answer there are “Why so?” and a next step, while it works you see what it is looking at, and a question about the week shows revenue, receipts and average receipt against the previous week.
- **Sign-in memo for an employee.** After creating an employee — a memo: login, password (only at that moment), sign-in address and a QR badge; print or PDF. The program does not save the password anywhere — keep the memo safe.
- **Report a problem or suggest a feature.** In the “Tech support” window: describe it — the program builds a text with the version and shop type and hides passwords, phones and card numbers. Open it in the support WhatsApp or copy it; the program sends nothing by itself.
- **A new version shows up without a restart.** The till checks for updates not only at start but also every few hours. Only the “Version is available” badge appears in the header: nothing is installed by itself and no windows pop up.

### What works differently now

- Payment completes at once and the server reply comes later. If the server rejects a receipt you see a notice with the reason and the receipt goes to “Needs review”. A receipt printed at once may have no server number or QR. The eKassa fiscal receipt and a receipt with customer bonus points wait for the server as before.
- The cash drawer opens right after the receipt is saved, before printing.
- “Standard” plan: paid features are open without keys. Loyalty, Repair and Trade-in do not turn on by themselves — there is a “Turn on” button. Module charges are calculated by the server: check the plan amount on the website after turning one on.
- New instalments can be created only in electronics, clothing and building-materials shops.
- Quick and detailed price tag printing are merged into “Print”; rare scale settings are under “More options”. New scales have price auto-sending on; it starts after the first manual send.
- In Nur Advisor the prompt cards put the text into the input box — you send it.

### Fixed

| Before | Now |
|---|---|
| The 23:59 shift did not close until OK was pressed on the warning | The warning sits in the corner and closing goes on |
| Discount columns in invoice files were skipped | Purchase price and supplier debt include the discount |
| A weighed product with a discount of about 100 % could not be returned offline | It can be returned |
| A slow server delayed the payment window | The shift check before payment waits at most a second |
| The e-receipt QR link and the network could delay printing | The link is awaited for at most a second; otherwise the receipt has no QR |
| Typing in the search stalled, and Enter right after typing could open payment | The list updates more lightly; Enter adds the typed product |
| The search hint covered the first row of products | No pop-up on touch screens; with a mouse it is above the field |
| Paid debts were missing in “Debt payment → History” | They are shown under “Paid sales” |
| Expanding settings sections counted as an unsaved change | It no longer does |
| At 1024×640 a receiving line with packs did not fit | It fits; buttons are more convenient |
| On weak all-in-one PCs the till started a full memory clean-up that stopped the screen | It no longer does; the Windows keyboard opens in the background. Whether freezes are gone on your PC has to be checked after the update |
| A supplier debt did not update right after receiving | It updates at once |

### Checked before release

- Automated calculation tests: 6369 of 6369.
- Window tests for the changed areas: 2335 of 2340 on the first run, 1 skipped; the 4 failures passed when rerun separately; suppliers, debt and supplier return: 29 of 29.
- Screen snapshots: 300 of 300.
- Windows, Android and Linux builds.
- Live on a test account (Windows): background payment, debt and debt payment, receiving, Simple register, price check, own keyboard — some fixes made after that pass are confirmed by tests only.
- Not checked live: real printer, cash drawer, scales and eKassa, work with the network off, Android and Linux on devices.

---

# Türkçe

### Yenilikler

#### Öne çıkanlar

- **Anında ödeme: fiş sunucuya arka planda gider.** «Öde»ye basın — fiş hemen düzenlenir, çekmece açılır; fiş aynı anahtarla arka planda gönderilir (ikilenmez), durum «Gönderiliyor…», «çevrimdışı» değil. Yavaş yanıt kasayı «Otonom» moda geçirmez. Sunucu fişi kabul etmezse kasiyer nedenini hemen görür, fiş «Kontrol gerekli» olur. Bonuslu fiş ve eKassa mali fişi sunucuyu eskisi gibi bekler.
- **«Standart» tarifede her şey açık.** Pazaryerinin ücretli özellikleri anahtarsız çalışır — «Tarifenize dahil».
- **Basit kasa.** Büyük düğmeli sade görünüm: hızlı ürünler, miktar, +, −, ürünü değiştir, beklet, ek işlevler, serbest ürün, sil, ödeme; fiş tablo halinde, «Toplam / Alınan / Para üstü». Düğmelerin seti ve sırası, etiketli F1–F12 tuşları ve ürünlü «Panelim» ayarlanabilir. Varsayılan kapalı: Ayarlar → Ekran → «Basit kasa»; geri dönmek için «Normal kasa» düğmesi.
- **«Start» tarifesinde veresiye ücretsiz.** «Start» tarifesinde ek ücretsiz: veresiye satış (ad ve telefonla müşteri, nakit veya nakitsiz kısmi ön ödeme), borç ödemesi alma ve tutar ile fişleri gösteren borçlu listesi. Borç hatırlatmaları, süreye göre borçlar ve bekletilen fişler «Borçlar ve bekletilen fişler» paketinde ve «Standart»ta. Personel yetkileri geçerlidir.

#### Kasa

- **Fişsiz fiyat sorgulama.** ☰ menüsü → «Fiyat sorgulama»: ürünü okutun veya adını yazın — büyük yazıyla fiyat, birim, toptan fiyat ve stok. Fiş değişmez.
- **Fişte ürün fiyatını değiştirme.** Satır indirimi penceresinde «Ürün fiyatını değiştir» (personel yetkisiyle, koruma açıksa sahip koduyla). Fiyat yalnızca bu fişte değişir; kim, ne zaman, eski ve yeni fiyat günlüğe yazılır.
- **Bekletilen fiş.** «Ayarlar → İşlemler» bölümünde «Bekletilen fiş siz açana kadar bekletilmiş kalır» açılabilir. Varsayılan olarak kapalı.
- **Son aramayı hatırla.** Ayarlar → İşlemler: kasa aramasına yazılan metin ürün eklendikten sonra silinmez ve yeniden başlatınca da kalır. Metin seçili durur — yeni yazı onun yerine geçer, barkod okutma aramaya kaydedilmez. Varsayılan olarak kapalı.
- **Programın kendi ekran klavyesi.** Ayarlar → Ekran → «Programın kendi ekran klavyesi» (varsayılan olarak kapalı, Windows klavyesi duruyor): Rusça, Kırgızca (ө, ү, ң), İngilizce ve rakamlar, büyük tuşlar. Odağı almaz, giriş alanını kapatmaz, barkod okuyucuya ve fiziksel klavyeye engel olmaz. «Öde» ve «İptal» klavyenin üstünde kalır; seçili «Alınan» tutara ilk yazım onun yerine geçer.
- **Taksit mağaza türüne göre.** Veresiye satıştaki «Taksit» kutusu elektronik, giyim ve yapı malzemesi mağazalarında vardır — her tarifede, borç paketi olmayan «Start»ta da. Diğer mağaza türlerinde yeni taksit oluşturulamaz; mevcut taksitler eskisi gibi görünür ve ödenir.

#### Mal kabul ve satın alma

- **Ürünü doğrudan mal kabulünden düzenleyin.** Kabul satırındaki «✎ Ürünü düzenle» düğmesi ürün kartını açar; satır ve katalog güncellenir.
- **Mal kabul: taslaklar, toplu seçim, sayım doğrulama.** Satın Alma → Mal Kabul'de kabulü bekletip («Taslaklar») başkasına başlayabilir, tedarikçinin birkaç ürününü birlikte seçebilir, tedarikçiyi yerinde düzenleyebilir, yorum yazabilir ve gelen malı okuyucuyla doğrulayabilirsiniz. Satın alma listesinde «Günlük toplamlar» var. Ürün kartındaki kâr payı fiyat değişince hemen yeniden hesaplanır.
- **Satın alma → Mal kabul.** «Listeden» ve «+ Yeni ürün» düğmeleri; satır tutarı yazılabilir, «Bonus» (tedarikçiye borçsuz) işaretlenebilir veya yüzde ya da fiyatla indirim verilebilir. «Fatura yükle» sahip programındadır.
- **Telefondan okutma biriktirici.** Reyonları telefonla gezin ve hepsini tek seferde mal kabule, sayıma veya fişe aktarın. Kasa menüsünden «Telefon okutma biriktirici…» ile açılır.
- **Çift tıklama ile düzenleme.** Tedarikçiye veya tedarikçi kartındaki ürüne çift tıklamak düzenleme penceresini açar (yetkilere göre).

#### Depo, fiyat etiketleri, teraziler

- **Mağaza kontrolü.** Depo başlığındaki «Mağaza kontrolü» düğmesi: fiyatsız, barkodsuz ve kategorisiz ürünler, eksi stok, alış altı fiyat, son kullanma tarihleri, gönderilmemiş fişler, uzun süredir alınmamış veritabanı yedeği. Her bulgudan düzeltmeye geçilir. Kontrol yalnızca inceler, kendisi hiçbir şeyi değiştirmez.
- **Birden çok ürünlü düşüm belgesi.** «Düşüm» bölümünde birkaç ürün tek belgeyle düşülebilir: «Hediye» dahil nedenler ve seçilen dönemin toplamı. Sunucu bağlantısı gerekir.
- **İşaretli ürünlerde işlemler.** Depoda ürünleri işaretleyin — «İşlemler ▾»: kategori değiştirme, fiyat değiştirme, arşive gönderme (yalnızca stoku olmayan ürünler, onayla). Kategoriye göre Excel'e aktarma.
- **Ürün fotoğrafları.** Ürünün «⋯» menüsünde tüm fotoğraflar: «Ana yap» ve «Sil» (onayla).
- **Yeni ürün için kısa form.** Yeni ürün penceresinde «Kısa form» düğmesi: yalnızca temel alanlar, diğerleri «Ek alanlar» altında. Varsayılan olarak kapalı, seçim hatırlanır.
- **Tek «Yazdır» ve raf etiketleri.** Barkod ve fiyat etiketlerinde hızlı ve ayrıntılı yazdırma birleşti: «Yazdır», ayrıntılı ayarlar «Tüm yazdırma ayarları» düğmesinde. Yeni raf fiyat etiketi penceresi: arama ve okuyucu, kategori, değişen fiyatlar, yazdırma. Şablonlarınız ve ayarlarınız değişmedi.
- **Daha sade «Teraziler» penceresi.** Nadir ayarlar «Ek seçenekler» altına taşındı. Yeni terazilerde fiyatların otomatik gönderimi açıktır ve ilk elle gönderimden sonra çalışmaya başlar; önceden ayarlanmış teraziler olduğu gibi kaldı.

#### Sahip programı, personel, destek

- **Sahip programında bildirim zili.** Son kullanma tarihleri ve stok (stokta yok, azalıyor, eksi).
- **Sahip için favori ve son bölümler.** Sahip programında menünün altında «Favoriler ve son açılanlar»: gerekli bölümleri yıldızlayın ve son açılanlara dönün. Bölüm arama yine Ctrl+K.
- **Nur Danışman'da hazır istekler.** Boş ekranda Satışlar, Ürünler, Depo, Finans, Borçlar ve Vardiyalar bölümleri ve ayrıntılı istekler var. İstek ve eski kartlar artık kutuya yazılır — siz gönderirsiniz. Yanıtın altında «Neden böyle?» ve sonraki adım; çalışırken neye baktığı görünür; hafta sorusunda ciro, fiş sayısı ve ortalama fiş geçen haftayla karşılaştırılır.
- **Çalışan için giriş notu.** Çalışan oluşturulduktan sonra bir not: kullanıcı adı, parola (yalnızca o anda), giriş adresi ve QR kart; yazdırma veya PDF. Program parolayı hiçbir yere kaydetmez — notu güvenli saklayın.
- **Hata bildirin veya özellik önerin.** «Teknik destek» penceresinde: anlatın — program sürüm ve mağaza türüyle bir metin hazırlar, parolaları, telefonları ve kart numaralarını gizler. Destek WhatsApp'ında açabilir veya kopyalayabilirsiniz; program kendisi hiçbir şey göndermez.
- **Yeni sürüm yeniden başlatmadan görünür.** Kasa güncellemeleri yalnızca açılışta değil, birkaç saatte bir de denetler. Üst çubukta yalnızca «Yeni sürüm mevcut» işareti çıkar: kendiliğinden hiçbir şey kurulmaz ve pencere açılmaz.

### Alışılmış işleyişte değişenler

- Ödeme hemen tamamlanır, sunucunun yanıtı sonra gelir. Sunucu reddederse nedeniyle birlikte bildirim görürsünüz, fiş «Kontrol gerekli» olur. Hemen yazdırılan fişte sunucu numarası ve QR olmayabilir. eKassa mali fişi ve müşteri bonuslu fiş sunucuyu eskisi gibi bekler.
- Para çekmecesi fiş kaydedildikten hemen sonra, yazdırmadan önce açılır.
- «Standart» tarife: ücretli özellikler anahtarsız açık. «Sadakat», «Tamir» ve «Trade-in» kendiliğinden açılmaz — «Aç» düğmesi vardır. Modül ücretini sunucu hesaplar: açtıktan sonra sitede tarife tutarını kontrol edin.
- Yeni taksit yalnızca elektronik, giyim ve yapı malzemesi mağazalarında oluşturulabilir.
- Hızlı ve ayrıntılı etiket yazdırma «Yazdır»da birleşti; «Teraziler» penceresinde nadir ayarlar «Ek seçenekler» altında. Yeni terazilerde otomatik fiyat gönderimi açıktır ve ilk elle gönderimden sonra çalışır.
- Nur Danışman'da öneri kartları isteği kutuya yazar — siz gönderirsiniz.

### Düzeltildi

| Önce | Şimdi |
|---|---|
| Uyarıda «Tamam»a basılmadan 23:59 vardiyası kapanmıyordu | Uyarı köşede gösterilir, kapanış kendiliğinden yürür |
| Fatura dosyasındaki indirim sütunları atlanıyordu | Alış fiyatı ve tedarikçi borcu indirimle hesaplanır |
| Yaklaşık %100 indirimli tartılı ürün bağlantısız iade edilemiyordu | İade edilebiliyor |
| Yavaş sunucu ödeme penceresini geciktiriyordu | Ödeme öncesi vardiya kontrolü en çok bir saniye bekler |
| E-fiş QR bağlantısı ve ağ yazdırmayı geciktirebiliyordu | Bağlantı en çok bir saniye beklenir; yetişmezse fiş QR'sız |
| Aramaya yazarken takılma oluyor, hemen basılan Enter ödemeyi açabiliyordu | Liste daha hafif güncellenir; Enter yazılan ürünü ekler |
| Arama ipucu ilk ürün sırasını kapatıyordu | Dokunmatik ekranda açılmaz, fareyle alanın üstündedir |
| «Borç ödeme → Geçmiş»te kapatılan borçlar yoktu | «Ödenen satışlar»da görünür |
| Ayar bölümlerini açmak kaydedilmemiş değişiklik sayılıyordu | Artık sayılmıyor |
| 1024×640 ekranda kolili mal kabul satırı sığmıyordu | Sığıyor; düğmeler daha rahat |
| Zayıf bilgisayarlarda kasa ekranı durduran tam bellek temizliğini kendisi başlatıyordu | Başlatmıyor; Windows klavyesi arka planda açılır. Bilgisayarınızda donmaların geçip geçmediği güncellemeden sonra kontrol edilmeli |
| Tedarikçi borcu mal kabulünden hemen sonra güncellenmiyordu | Hemen güncellenir |

### Sürümden önce kontrol edildi

- Otomatik hesap testleri: 6369/6369.
- Değişen bölümlerin pencere testleri: ilk çalıştırmada 2335/2340, 1 atlandı; başarısız 4 test ayrı çalıştırıldığında geçti; tedarikçiler, borç ve tedarikçiye iade: 29/29.
- Ekran görüntüleri: 300/300.
- Windows, Android ve Linux derlemeleri.
- Test hesabında canlı (Windows): arka planda ödeme, borç ve borç ödemesi, mal kabul, Basit kasa, fiyat sorgulama, program klavyesi — bu kontrolden sonraki bazı düzeltmeler yalnızca testlerle doğrulandı.
- Canlı kontrol edilmedi: gerçek yazıcı, para çekmecesi, teraziler ve eKassa, ağ kapalıyken çalışma, cihazlarda Android ve Linux.

---

# O'zbekcha

### Yangiliklar

#### Asosiysi

- **To'lov bir zumda: chek serverga fonda ketadi.** «To'lash» bosildi — chek darhol rasmiylashtirildi, quti ochildi; chek o'sha kalit bilan fonda yuboriladi (ikki baravar bo'lmaydi), holati «Yuborilmoqda…», «oflayn» emas. Sekin javob kassani «Avtonom» rejimga o'tkazmaydi. Server chekni qabul qilmasa, kassir sababini darhol ko'radi, chek «Tekshirish kerak» bo'ladi. Bonusli chek va eKassa fiskal cheki serverni avvalgidek kutadi.
- **«Standart» tarifida hammasi ochiq.** Marketpleysning pullik funksiyalari kalitsiz ishlaydi — «Tarifingizga kiradi».
- **Oddiy kassa.** Katta tugmali yengil ko'rinish: tezkor mahsulotlar, miqdor, +, −, mahsulotni o'zgartirish, kechiktirish, qo'shimcha, universal mahsulot, o'chirish, to'lov; chek jadval ko'rinishida, «Jami / Olindi / Qaytim». Tugmalar to'plami va tartibi, yozuvli F1–F12 klavishalari va mahsulotli «Mening panelim» sozlanadi. Standart holatda o'chiq: Sozlamalar → Ekran → «Oddiy kassa»; qaytish — «Odatiy kassa» tugmasi.
- **«Start» tarifida qarz — bepul.** «Start» tarifida qo'shimcha to'lovsiz: qarzga sotish (xaridor ismi va telefoni bilan, naqd yoki naqdsiz qisman oldindan to'lov), qarz to'lovini qabul qilish va summalari hamda cheklari bilan qarzdorlar ro'yxati. Qarz eslatmalari, qarzlar muddati bo'yicha va kechiktirilgan cheklar «Qarzlar va kechiktirilgan cheklar» paketida va «Standart»da. Xodimlar huquqlari amal qiladi.

#### Kassa

- **Cheksiz narxni tekshirish.** ☰ menyusi → «Narxni tekshirish»: tovarni skanerlang yoki nomini yozing — yirik yozuvda narx, birlik, ulgurji narx va qoldiq. Chek o'zgarmaydi.
- **Chekda mahsulot narxini o'zgartirish.** Qator chegirmasi oynasida «Mahsulot narxini o'zgartirish» (xodim huquqi bo'yicha, himoya yoqilgan bo'lsa — egasi kodi bilan). Narx faqat shu chekda o'zgaradi; kim, qachon, eski va yangi narx jurnalga yoziladi.
- **Kutishdagi chek.** «Sozlamalar → Operatsiyalar» bo'limida «Kutishdagi chek o'zingiz ochmaguningizcha kutishda qoladi» ni yoqish mumkin. Odatda o'chiq.
- **Oxirgi qidiruvni eslab qolish.** Sozlamalar → Operatsiyalar: kassa qidiruviga yozilgan matn tovar qo'shilgandan keyin o'chmaydi va qayta ishga tushirilganda ham qoladi. Matn belgilangan turadi — yangi yozuv uning o'rnini egallaydi, skan qidiruvga yozilmaydi. Sukut bo'yicha o'chiq.
- **Dasturning o'z ekran klaviaturasi.** Sozlamalar → Ekran → «Dasturning o'z ekran klaviaturasi» (odatda o'chiq, Windows klaviaturasi qoladi): rus, qirg'iz (ө, ү, ң), ingliz tillari va raqamlar, katta tugmalar. Fokusni olmaydi, kiritish maydonini yopmaydi, skaner va oddiy klaviaturaga xalaqit bermaydi. «To'lash» va «Bekor qilish» klaviatura ustida qoladi, belgilangan «Olindi» summasiga birinchi yozuv uning o'rnini egallaydi.
- **Bo'lib to'lash — do'kon turiga qarab.** Qarzga sotishdagi «Bo'lib to'lash» belgisi elektronika, kiyim va qurilish mollari do'konlarida bor — istalgan tarifda, qarz paketisiz «Start»da ham. Boshqa do'kon turlarida yangi bo'lib to'lash rasmiylashtirilmaydi; avvalgilari avvalgidek ko'rsatiladi va to'lanadi.

#### Qabul va xaridlar

- **Mahsulotni to'g'ridan-to'g'ri qabuldan o'zgartirish.** Qabul qatoridagi «✎ Mahsulotni o'zgartirish» tugmasi mahsulot kartasini ochadi; qator va katalog yangilanadi.
- **Qabul: qoralamalar, bir nechtasini tanlash, tekshiruv.** Xaridlar → Qabul bo'limida kirimni keyinga qoldirib («Qoralamalar») boshqasini boshlash, yetkazib beruvchining bir nechta mahsulotini birdan tanlash, yetkazib beruvchini joyida o'zgartirish, izoh yozish va qabul qilinganni skaner bilan tekshirish mumkin. Xaridlar ro'yxatida «Kunlik jamlar» bor. Mahsulot kartochkasidagi ustama narx o'zgarishi bilan qayta hisoblanadi.
- **Xaridlar → Qabul qilish.** «Ro'yxatdan» va «+ Yangi mahsulot» tugmalari, qator summasini yozish, «Bonus» (yetkazib beruvchiga qarzsiz) belgilash yoki foiz yoxud narx bilan chegirma berish mumkin. «Yuk xatini yuklash» — egasi dasturida.
- **Telefondan skan to'plagich.** Zalni telefon bilan aylanib, hammasini bir yo'la qabulga, inventarizatsiyaga yoki chekka o'tkazing. Kassa menyusidagi «Telefon skan to'plagichi…» orqali yoqiladi.
- **Ikki marta bosish — tahrirlash.** Yetkazib beruvchini yoki uning kartasidagi mahsulotni ikki marta bosish tahrirlash oynasini ochadi (huquqlarga qarab).

#### Ombor, narx yorliqlari, tarozilar

- **Do'konni tekshirish.** Ombor sarlavhasidagi «Do'konni tekshirish» tugmasi: narxsiz, shtrix-kodsiz va kategoriyasiz mahsulotlar, manfiy qoldiq, xariddan past narx, yaroqlilik muddatlari, yuborilmagan cheklar, baza nusxasi ko'pdan beri yo'q. Har bir topilmadan tuzatishga o'tiladi. Tekshiruv faqat ko'radi, o'zi hech narsani o'zgartirmaydi.
- **Bir nechta mahsulotli hisobdan chiqarish akti.** «Hisobdan chiqarish» bo'limida bir nechta mahsulotni bitta hujjat bilan chiqarish mumkin: sabablar, jumladan «Sovg'a», va tanlangan davr bo'yicha jami. Server bilan aloqa kerak.
- **Belgilangan mahsulotlar ustida amallar.** Omborda mahsulotlarni belgilang — «Amallar ▾»: kategoriyani almashtirish, narxni o'zgartirish, arxivga yuborish (faqat qoldig'i yo'q mahsulotlar, tasdiq bilan). Excelga kategoriya bo'yicha eksport.
- **Mahsulot rasmlari.** Mahsulotning «⋯» menyusida barcha rasmlar: «Asosiy qilish» va «O'chirish» (tasdiq bilan).
- **Yangi mahsulot uchun qisqa forma.** Yangi mahsulot oynasida «Qisqa forma» tugmasi: faqat asosiy maydonlar, qolgani «Qo'shimcha» ostida. Odatda o'chiq, tanlov eslab qolinadi.
- **Bitta «Chop etish» va peshtaxta narx yorliqlari.** Shtrix-kodlar va narx yorliqlarida tez va batafsil chop etish birlashtirildi: «Chop etish», batafsil sozlamalar «Barcha chop etish sozlamalari» tugmasida. Yangi peshtaxta narx yorliqlari oynasi: qidiruv va skaner, toifa, o'zgargan narxlar, chop etish. Shablon va sozlamalaringiz o'zgarmadi.
- **Soddaroq «Tarozilar» oynasi.** Kam ishlatiladigan sozlamalar «Qo‘shimcha» ostiga olindi. Yangi tarozilarda narxlarni avtomatik yuborish yoqilgan va tugma bilan birinchi yuborishdan keyin ishlaydi; oldin sozlanganlari avvalgidek qoldi.

#### Egasi dasturi, xodimlar, yordam

- **Egasi dasturida bildirishnoma qo'ng'irog'i.** Yaroqlilik muddatlari va qoldiqlar (mavjud emas, tugayapti, minusda).
- **Egasi uchun sevimli va so'nggi bo'limlar.** Egasi dasturida menyu ostida — «Sevimlilar va so'nggilar»: kerakli bo'limlarni yulduzcha bilan belgilang va oxirgi ochilganlarga qayting. Bo'lim qidirish avvalgidek Ctrl+K.
- **Nur Maslahatchida tayyor so'rovlar.** Bo'sh ekranda Savdo, Mahsulotlar, Ombor, Moliya, Qarzlar va Smenalar bo'limlari va batafsil so'rovlar bor. So'rov va avvalgi kartochkalar endi maydonga yoziladi — o'zingiz yuborasiz. Javob ostida «Nega shunday?» va keyingi qadam; ishlayotganda nimaga qarayotgani ko'rinadi; hafta haqidagi savolda tushum, cheklar va o'rtacha chek o'tgan haftaga solishtiriladi.
- **Xodim uchun kirish eslatmasi.** Xodim yaratilgandan keyin — eslatma: login, parol (faqat shu paytda), kirish manzili va QR-beyj; chop etish yoki PDF. Dastur parolni hech qayerda saqlamaydi — eslatmani ishonchli saqlang.
- **Xato haqida xabar berish yoki funksiya taklif qilish.** «Texnik yordam» oynasida: yozib bering — dastur versiya va do'kon turi bilan matn tayyorlaydi, parollar, telefonlar va karta raqamlarini yashiradi. Uni yordam WhatsApp'ida ochish yoki nusxalash mumkin; dastur o'zi hech narsa yubormaydi.
- **Yangi versiya qayta ishga tushirmasdan ko'rinadi.** Kassa yangilanishlarni nafaqat ishga tushganda, balki bir necha soatda bir marta ham tekshiradi. Sarlavhada faqat «Yangi versiya mavjud» belgisi chiqadi: o'zi hech narsa o'rnatmaydi va oyna ochmaydi.

### Odatiy ishda nima boshqacha bo'ladi

- To'lov bir zumda o'tadi, server javobi keyin keladi. Server rad etsa, sababi bilan bildirishnoma ko'rasiz, chek «Tekshirish kerak» bo'ladi. Darhol chop etilgan chekda server raqami va QR bo'lmasligi mumkin. eKassa fiskal cheki va mijoz bonusli chek serverni avvalgidek kutadi.
- Pul qutisi chek yozilgandan keyin darhol, chop etishdan oldin ochiladi.
- «Standart» tarifi: pullik funksiyalar kalitsiz ochiq. «Sodiqlik», «Ta'mir» va «Trade-in» o'zi yoqilmaydi — «Yoqish» tugmasi bor. Modullar to'lovini server hisoblaydi: yoqqandan keyin saytda tarif summasini tekshiring.
- Yangi bo'lib to'lash faqat elektronika, kiyim va qurilish mollari do'konlarida rasmiylashtiriladi.
- Narx yorliqlarini tez va batafsil chop etish «Chop etish»ga birlashtirildi; «Tarozilar» oynasida kam ishlatiladigan sozlamalar «Qo'shimcha» ostida. Yangi tarozilarda narxlarni avtomatik yuborish yoqilgan va tugma bilan birinchi yuborishdan keyin ishlaydi.
- Nur Maslahatchida maslahat kartochkalari so'rovni maydonga yozadi — o'zingiz yuborasiz.

### Tuzatildi

| Avval | Endi |
|---|---|
| Ogohlantirishda «OK» bosilmaguncha 23:59 dagi smena yopilmasdi | Ogohlantirish burchakda, yopish o'zi davom etadi |
| Yuk xati faylidagi chegirma ustunlari tashlab ketilardi | Xarid narxi va yetkazib beruvchiga qarz chegirma bilan hisoblanadi |
| Taxminan 100 % chegirmali tortiladigan mahsulot aloqasiz qaytarilmasdi | Qaytariladi |
| Sekin server to'lov oynasini kechiktirardi | To'lov oldidan smena tekshiruvi ko'pi bilan bir soniya kutadi |
| Elektron chek QR havolasi va tarmoq chop etishni kechiktirishi mumkin edi | Havola ko'pi bilan bir soniya kutiladi; ulgurmasa chek QR'siz |
| Qidiruvga yozishda qotish bo'lar, darhol bosilgan Enter to'lovni ochishi mumkin edi | Ro'yxat yengilroq yangilanadi; Enter yozilgan mahsulotni qo'shadi |
| Qidiruv maslahati mahsulotlarning birinchi qatorini yopardi | Sensorli ekranda chiqmaydi, sichqoncha bilan maydon tepasida |
| «Qarz to'lovi → Tarix»da yopilgan qarzlar yo'q edi | «Yopilgan savdolar»da ko'rinadi |
| Sozlama bo'limlarini ochish saqlanmagan o'zgarish hisoblanardi | Endi hisoblanmaydi |
| 1024×640 ekranda qadoqli qabul qatori sig'masdi | Sig'adi; tugmalar qulayroq |
| Zaif monobloklarda kassa ekranni to'xtatadigan to'liq xotira tozalashni o'zi boshlardi | Boshlamaydi; Windows klaviaturasi fonda ochiladi. Kompyuteringizda qotishlar yo'qolganini yangilanishdan keyin tekshirish kerak |
| Yetkazib beruvchiga qarz qabuldan keyin darhol yangilanmasdi | Darhol yangilanadi |

### Chiqarishdan oldin tekshirildi

- Hisob-kitoblarning avtomatik testlari: 6369/6369.
- O'zgargan bo'limlar bo'yicha oyna testlari: birinchi yurgizishda 2335/2340, 1 tasi o'tkazib yuborildi; yiqilgan 4 tasi alohida qayta yurgizilganda o'tdi; yetkazib beruvchilar, qarz va qaytarish: 29/29.
- Ekran suratlari: 300/300.
- Windows, Android va Linux yig'malari.
- Sinov hisobida jonli (Windows): fondagi to'lov, qarz va qarz to'lovi, qabul, Oddiy kassa, narxni tekshirish, dastur klaviaturasi — shu tekshiruvdan keyingi ayrim tuzatishlar faqat testlar bilan tasdiqlangan.
- Jonli tekshirilmagan: haqiqiy printer, pul qutisi, tarozilar va eKassa, tarmoqsiz ishlash, qurilmalarda Android va Linux.
