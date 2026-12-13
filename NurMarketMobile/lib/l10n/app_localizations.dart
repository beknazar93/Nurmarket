import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:intl/intl.dart' as intl;

import 'app_localizations_en.dart';
import 'app_localizations_ky.dart';
import 'app_localizations_ru.dart';
import 'app_localizations_tr.dart';
import 'app_localizations_uz.dart';

// ignore_for_file: type=lint

/// Callers can lookup localized strings with an instance of AppLocalizations
/// returned by `AppLocalizations.of(context)`.
///
/// Applications need to include `AppLocalizations.delegate()` in their app's
/// `localizationDelegates` list, and the locales they support in the app's
/// `supportedLocales` list. For example:
///
/// ```dart
/// import 'l10n/app_localizations.dart';
///
/// return MaterialApp(
///   localizationsDelegates: AppLocalizations.localizationsDelegates,
///   supportedLocales: AppLocalizations.supportedLocales,
///   home: MyApplicationHome(),
/// );
/// ```
///
/// ## Update pubspec.yaml
///
/// Please make sure to update your pubspec.yaml to include the following
/// packages:
///
/// ```yaml
/// dependencies:
///   # Internationalization support.
///   flutter_localizations:
///     sdk: flutter
///   intl: any # Use the pinned version from flutter_localizations
///
///   # Rest of dependencies
/// ```
///
/// ## iOS Applications
///
/// iOS applications define key application metadata, including supported
/// locales, in an Info.plist file that is built into the application bundle.
/// To configure the locales supported by your app, you’ll need to edit this
/// file.
///
/// First, open your project’s ios/Runner.xcworkspace Xcode workspace file.
/// Then, in the Project Navigator, open the Info.plist file under the Runner
/// project’s Runner folder.
///
/// Next, select the Information Property List item, select Add Item from the
/// Editor menu, then select Localizations from the pop-up menu.
///
/// Select and expand the newly-created Localizations item then, for each
/// locale your application supports, add a new item and select the locale
/// you wish to add from the pop-up menu in the Value field. This list should
/// be consistent with the languages listed in the AppLocalizations.supportedLocales
/// property.
abstract class AppLocalizations {
  AppLocalizations(String locale)
    : localeName = intl.Intl.canonicalizedLocale(locale.toString());

  final String localeName;

  static AppLocalizations? of(BuildContext context) {
    return Localizations.of<AppLocalizations>(context, AppLocalizations);
  }

  static const LocalizationsDelegate<AppLocalizations> delegate =
      _AppLocalizationsDelegate();

  /// A list of this localizations delegate along with the default localizations
  /// delegates.
  ///
  /// Returns a list of localizations delegates containing this delegate along with
  /// GlobalMaterialLocalizations.delegate, GlobalCupertinoLocalizations.delegate,
  /// and GlobalWidgetsLocalizations.delegate.
  ///
  /// Additional delegates can be added by appending to this list in
  /// MaterialApp. This list does not have to be used at all if a custom list
  /// of delegates is preferred or required.
  static const List<LocalizationsDelegate<dynamic>> localizationsDelegates =
      <LocalizationsDelegate<dynamic>>[
        delegate,
        GlobalMaterialLocalizations.delegate,
        GlobalCupertinoLocalizations.delegate,
        GlobalWidgetsLocalizations.delegate,
      ];

  /// A list of this localizations delegate's supported locales.
  static const List<Locale> supportedLocales = <Locale>[
    Locale('en'),
    Locale('ky'),
    Locale('ru'),
    Locale('tr'),
    Locale('uz'),
  ];

  /// No description provided for @som.
  ///
  /// In ru, this message translates to:
  /// **'сом'**
  String get som;

  /// No description provided for @cancel.
  ///
  /// In ru, this message translates to:
  /// **'Отмена'**
  String get cancel;

  /// No description provided for @done.
  ///
  /// In ru, this message translates to:
  /// **'Готово'**
  String get done;

  /// No description provided for @save.
  ///
  /// In ru, this message translates to:
  /// **'Сохранить'**
  String get save;

  /// No description provided for @retry.
  ///
  /// In ru, this message translates to:
  /// **'Повторить'**
  String get retry;

  /// No description provided for @all.
  ///
  /// In ru, this message translates to:
  /// **'Все'**
  String get all;

  /// No description provided for @loginTagline.
  ///
  /// In ru, this message translates to:
  /// **'Тот же вход, что на кассе и в вебе'**
  String get loginTagline;

  /// No description provided for @loginLabel.
  ///
  /// In ru, this message translates to:
  /// **'Логин или телефон'**
  String get loginLabel;

  /// No description provided for @loginHint.
  ///
  /// In ru, this message translates to:
  /// **'почта или телефон'**
  String get loginHint;

  /// No description provided for @passwordLabel.
  ///
  /// In ru, this message translates to:
  /// **'Пароль'**
  String get passwordLabel;

  /// No description provided for @signIn.
  ///
  /// In ru, this message translates to:
  /// **'Войти'**
  String get signIn;

  /// No description provided for @loginEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Введите логин и пароль.'**
  String get loginEmpty;

  /// No description provided for @loginWrong.
  ///
  /// In ru, this message translates to:
  /// **'Неверный логин или пароль.'**
  String get loginWrong;

  /// No description provided for @chooseCashbox.
  ///
  /// In ru, this message translates to:
  /// **'Выберите кассу'**
  String get chooseCashbox;

  /// No description provided for @cashbox.
  ///
  /// In ru, this message translates to:
  /// **'Касса'**
  String get cashbox;

  /// No description provided for @tabHome.
  ///
  /// In ru, this message translates to:
  /// **'Главная'**
  String get tabHome;

  /// No description provided for @tabSale.
  ///
  /// In ru, this message translates to:
  /// **'Продажа'**
  String get tabSale;

  /// No description provided for @tabScan.
  ///
  /// In ru, this message translates to:
  /// **'Сканер'**
  String get tabScan;

  /// No description provided for @tabChecks.
  ///
  /// In ru, this message translates to:
  /// **'Чеки'**
  String get tabChecks;

  /// No description provided for @tabStock.
  ///
  /// In ru, this message translates to:
  /// **'Склад'**
  String get tabStock;

  /// No description provided for @newCheck.
  ///
  /// In ru, this message translates to:
  /// **'Новый чек'**
  String get newCheck;

  /// No description provided for @scanTileSub.
  ///
  /// In ru, this message translates to:
  /// **'Цена и остаток по штрихкоду'**
  String get scanTileSub;

  /// No description provided for @checksTileSub.
  ///
  /// In ru, this message translates to:
  /// **'Отправить, напечатать'**
  String get checksTileSub;

  /// No description provided for @stockTileSub.
  ///
  /// In ru, this message translates to:
  /// **'Остатки и приёмка'**
  String get stockTileSub;

  /// No description provided for @shiftOpenSince.
  ///
  /// In ru, this message translates to:
  /// **'Смена открыта · {time}'**
  String shiftOpenSince(String time);

  /// No description provided for @shiftClosed.
  ///
  /// In ru, this message translates to:
  /// **'Смена закрыта'**
  String get shiftClosed;

  /// No description provided for @mySalesForShift.
  ///
  /// In ru, this message translates to:
  /// **'Мои продажи за смену'**
  String get mySalesForShift;

  /// No description provided for @checksCount.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} чек} few{{n} чека} many{{n} чеков} other{{n} чека}}'**
  String checksCount(int n);

  /// No description provided for @openShift.
  ///
  /// In ru, this message translates to:
  /// **'Открыть смену'**
  String get openShift;

  /// No description provided for @closeShift.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть смену'**
  String get closeShift;

  /// No description provided for @openingCashHint.
  ///
  /// In ru, this message translates to:
  /// **'Сколько денег в кассе на начало'**
  String get openingCashHint;

  /// No description provided for @openShiftFirst.
  ///
  /// In ru, this message translates to:
  /// **'Сначала откройте смену на главной.'**
  String get openShiftFirst;

  /// No description provided for @offlineWorking.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — продажи сохраняются на телефоне. Они уйдут, как только появится связь: сразу, если приложение открыто, в фоне примерно раз в 15 минут или при следующем открытии.'**
  String get offlineWorking;

  /// No description provided for @runningOut.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{Заканчивается {n} товар} few{Заканчиваются {n} товара} many{Заканчиваются {n} товаров} other{Заканчиваются {n} товара}}'**
  String runningOut(int n);

  /// No description provided for @runningOutShort.
  ///
  /// In ru, this message translates to:
  /// **'Заканчиваются'**
  String get runningOutShort;

  /// No description provided for @outOfStock.
  ///
  /// In ru, this message translates to:
  /// **'Нет в наличии'**
  String get outOfStock;

  /// No description provided for @tellAdmin.
  ///
  /// In ru, this message translates to:
  /// **'Сообщите администратору'**
  String get tellAdmin;

  /// No description provided for @searchProduct.
  ///
  /// In ru, this message translates to:
  /// **'Товар или штрихкод'**
  String get searchProduct;

  /// No description provided for @favorites.
  ///
  /// In ru, this message translates to:
  /// **'Избранное'**
  String get favorites;

  /// No description provided for @nothingFound.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено'**
  String get nothingFound;

  /// No description provided for @inCheck.
  ///
  /// In ru, this message translates to:
  /// **'В чеке'**
  String get inCheck;

  /// No description provided for @positions.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} позиция} few{{n} позиции} many{{n} позиций} other{{n} позиции}}'**
  String positions(int n);

  /// No description provided for @swipeToRemove.
  ///
  /// In ru, this message translates to:
  /// **'Смахните строку влево, чтобы убрать'**
  String get swipeToRemove;

  /// No description provided for @payAmount.
  ///
  /// In ru, this message translates to:
  /// **'Оплатить {sum} сом'**
  String payAmount(String sum);

  /// No description provided for @orderDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидка на чек'**
  String get orderDiscount;

  /// No description provided for @discountPercentHint.
  ///
  /// In ru, this message translates to:
  /// **'Процент, например 10'**
  String get discountPercentHint;

  /// No description provided for @extraService.
  ///
  /// In ru, this message translates to:
  /// **'Доп. услуга'**
  String get extraService;

  /// No description provided for @clearCheck.
  ///
  /// In ru, this message translates to:
  /// **'Очистить чек'**
  String get clearCheck;

  /// No description provided for @price.
  ///
  /// In ru, this message translates to:
  /// **'Цена'**
  String get price;

  /// No description provided for @weightOf.
  ///
  /// In ru, this message translates to:
  /// **'Вес: {name}'**
  String weightOf(String name);

  /// No description provided for @kg.
  ///
  /// In ru, this message translates to:
  /// **'килограммы, например 0,5'**
  String get kg;

  /// No description provided for @lineDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидка на товар'**
  String get lineDiscount;

  /// No description provided for @sumHint.
  ///
  /// In ru, this message translates to:
  /// **'Сумма в сомах'**
  String get sumHint;

  /// No description provided for @discount.
  ///
  /// In ru, this message translates to:
  /// **'Скидка'**
  String get discount;

  /// No description provided for @barcodeNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} не найден в каталоге.'**
  String barcodeNotFound(String code);

  /// No description provided for @cameraUnavailable.
  ///
  /// In ru, this message translates to:
  /// **'Камера недоступна. Разрешите доступ к камере в настройках телефона или введите штрихкод вручную.'**
  String get cameraUnavailable;

  /// No description provided for @scanHint.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на штрихкод — товар добавится сам'**
  String get scanHint;

  /// No description provided for @scanReceiveHint.
  ///
  /// In ru, this message translates to:
  /// **'Отсканировано: {n}'**
  String scanReceiveHint(int n);

  /// No description provided for @toCheck.
  ///
  /// In ru, this message translates to:
  /// **'В чек'**
  String get toCheck;

  /// No description provided for @checkPrice.
  ///
  /// In ru, this message translates to:
  /// **'Узнать цену'**
  String get checkPrice;

  /// No description provided for @receiving.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка'**
  String get receiving;

  /// No description provided for @doneCount.
  ///
  /// In ru, this message translates to:
  /// **'Готово · {n}'**
  String doneCount(int n);

  /// No description provided for @inStock.
  ///
  /// In ru, this message translates to:
  /// **'на складе {qty} {unit}'**
  String inStock(String qty, String unit);

  /// No description provided for @scanContinuous.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать подряд, без подтверждения'**
  String get scanContinuous;

  /// No description provided for @checkN.
  ///
  /// In ru, this message translates to:
  /// **'Чек · {n}'**
  String checkN(int n);

  /// No description provided for @addToCheck.
  ///
  /// In ru, this message translates to:
  /// **'Добавить в чек'**
  String get addToCheck;

  /// No description provided for @addedAutomatically.
  ///
  /// In ru, this message translates to:
  /// **'Добавлено в чек'**
  String get addedAutomatically;

  /// No description provided for @profileTitle.
  ///
  /// In ru, this message translates to:
  /// **'Профиль'**
  String get profileTitle;

  /// No description provided for @discountInPercent.
  ///
  /// In ru, this message translates to:
  /// **'Процент'**
  String get discountInPercent;

  /// No description provided for @discountInSom.
  ///
  /// In ru, this message translates to:
  /// **'Сумма, сом'**
  String get discountInSom;

  /// No description provided for @discountResult.
  ///
  /// In ru, this message translates to:
  /// **'Итого со скидкой: {sum} сом'**
  String discountResult(String sum);

  /// No description provided for @clothingMode.
  ///
  /// In ru, this message translates to:
  /// **'Размеры и цвета при продаже'**
  String get clothingMode;

  /// No description provided for @clothingModeSub.
  ///
  /// In ru, this message translates to:
  /// **'Для магазина одежды и обуви'**
  String get clothingModeSub;

  /// No description provided for @chooseSize.
  ///
  /// In ru, this message translates to:
  /// **'Размер и цвет'**
  String get chooseSize;

  /// No description provided for @colorLabel.
  ///
  /// In ru, this message translates to:
  /// **'Цвет'**
  String get colorLabel;

  /// No description provided for @sizeLabel.
  ///
  /// In ru, this message translates to:
  /// **'Размер'**
  String get sizeLabel;

  /// No description provided for @toCheckSize.
  ///
  /// In ru, this message translates to:
  /// **'В чек · {size}'**
  String toCheckSize(String size);

  /// No description provided for @sizeLowStock.
  ///
  /// In ru, this message translates to:
  /// **'Остаток этого размера — {qty} шт. Всё равно добавить?'**
  String sizeLowStock(String qty);

  /// No description provided for @rentals.
  ///
  /// In ru, this message translates to:
  /// **'Прокат'**
  String get rentals;

  /// No description provided for @rentalNew.
  ///
  /// In ru, this message translates to:
  /// **'Новый прокат'**
  String get rentalNew;

  /// No description provided for @rentalActive.
  ///
  /// In ru, this message translates to:
  /// **'На руках'**
  String get rentalActive;

  /// No description provided for @rentalOverdue.
  ///
  /// In ru, this message translates to:
  /// **'Просрочен'**
  String get rentalOverdue;

  /// No description provided for @rentalReturn.
  ///
  /// In ru, this message translates to:
  /// **'Принять возврат'**
  String get rentalReturn;

  /// No description provided for @rentalReturned.
  ///
  /// In ru, this message translates to:
  /// **'Возврат принят.'**
  String get rentalReturned;

  /// No description provided for @rentalCondOk.
  ///
  /// In ru, this message translates to:
  /// **'Целое'**
  String get rentalCondOk;

  /// No description provided for @rentalCondDamaged.
  ///
  /// In ru, this message translates to:
  /// **'Повреждено'**
  String get rentalCondDamaged;

  /// No description provided for @rentalPenalty.
  ///
  /// In ru, this message translates to:
  /// **'Штраф из залога'**
  String get rentalPenalty;

  /// No description provided for @rentalClient.
  ///
  /// In ru, this message translates to:
  /// **'Клиент'**
  String get rentalClient;

  /// No description provided for @rentalItem.
  ///
  /// In ru, this message translates to:
  /// **'Вещь'**
  String get rentalItem;

  /// No description provided for @rentalUntil.
  ///
  /// In ru, this message translates to:
  /// **'До даты'**
  String get rentalUntil;

  /// No description provided for @rentalPerDay.
  ///
  /// In ru, this message translates to:
  /// **'Цена за сутки'**
  String get rentalPerDay;

  /// No description provided for @rentalDays.
  ///
  /// In ru, this message translates to:
  /// **'{n} сут.'**
  String rentalDays(int n);

  /// No description provided for @rentalDeposit.
  ///
  /// In ru, this message translates to:
  /// **'Залог деньгами'**
  String get rentalDeposit;

  /// No description provided for @rentalDocument.
  ///
  /// In ru, this message translates to:
  /// **'Залог документом'**
  String get rentalDocument;

  /// No description provided for @rentalDocumentHint.
  ///
  /// In ru, this message translates to:
  /// **'Паспорт ID…, ФИО'**
  String get rentalDocumentHint;

  /// No description provided for @rentalCreate.
  ///
  /// In ru, this message translates to:
  /// **'Выдать и в чек'**
  String get rentalCreate;

  /// No description provided for @rentalCreated.
  ///
  /// In ru, this message translates to:
  /// **'Прокат №{n} оформлен — стоимость в чеке.'**
  String rentalCreated(int n);

  /// No description provided for @rentalLine.
  ///
  /// In ru, this message translates to:
  /// **'Прокат №{n} · {days} сут.'**
  String rentalLine(int n, String days);

  /// No description provided for @chooseClient.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать клиента'**
  String get chooseClient;

  /// No description provided for @chooseItem.
  ///
  /// In ru, this message translates to:
  /// **'Выберите вещь'**
  String get chooseItem;

  /// No description provided for @marginPercent.
  ///
  /// In ru, this message translates to:
  /// **'Наценка, %'**
  String get marginPercent;

  /// No description provided for @marginSum.
  ///
  /// In ru, this message translates to:
  /// **'Наценка, сом'**
  String get marginSum;

  /// No description provided for @kindProduct.
  ///
  /// In ru, this message translates to:
  /// **'Товар'**
  String get kindProduct;

  /// No description provided for @kindClothes.
  ///
  /// In ru, this message translates to:
  /// **'Одежда'**
  String get kindClothes;

  /// No description provided for @kindService.
  ///
  /// In ru, this message translates to:
  /// **'Услуга'**
  String get kindService;

  /// No description provided for @sizesLabel.
  ///
  /// In ru, this message translates to:
  /// **'Размеры'**
  String get sizesLabel;

  /// No description provided for @colorsLabel.
  ///
  /// In ru, this message translates to:
  /// **'Цвета'**
  String get colorsLabel;

  /// No description provided for @addColor.
  ///
  /// In ru, this message translates to:
  /// **'Добавить цвет'**
  String get addColor;

  /// No description provided for @colorName.
  ///
  /// In ru, this message translates to:
  /// **'Название цвета'**
  String get colorName;

  /// No description provided for @colorSizeGrid.
  ///
  /// In ru, this message translates to:
  /// **'Цвет × размер — сколько штук'**
  String get colorSizeGrid;

  /// No description provided for @variantsSummary.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} вариант · {qty} шт} few{{n} варианта · {qty} шт} many{{n} вариантов · {qty} шт} other{{n} варианта · {qty} шт}}'**
  String variantsSummary(int n, String qty);

  /// No description provided for @variantsSaved.
  ///
  /// In ru, this message translates to:
  /// **'Сохранено вариантов: {n}'**
  String variantsSaved(int n);

  /// No description provided for @saveService.
  ///
  /// In ru, this message translates to:
  /// **'Сохранить услугу'**
  String get saveService;

  /// No description provided for @findInternet.
  ///
  /// In ru, this message translates to:
  /// **'Найти в интернете'**
  String get findInternet;

  /// No description provided for @internetFound.
  ///
  /// In ru, this message translates to:
  /// **'Найдено в базе NurCRM'**
  String get internetFound;

  /// No description provided for @barcodeMatched.
  ///
  /// In ru, this message translates to:
  /// **'штрихкод совпал · точно'**
  String get barcodeMatched;

  /// No description provided for @takeLabel.
  ///
  /// In ru, this message translates to:
  /// **'Взять'**
  String get takeLabel;

  /// No description provided for @categoryLabel.
  ///
  /// In ru, this message translates to:
  /// **'Категория'**
  String get categoryLabel;

  /// No description provided for @brandLabel.
  ///
  /// In ru, this message translates to:
  /// **'Бренд'**
  String get brandLabel;

  /// No description provided for @fillProduct.
  ///
  /// In ru, this message translates to:
  /// **'Заполнить товар'**
  String get fillProduct;

  /// No description provided for @searchInBrowser.
  ///
  /// In ru, this message translates to:
  /// **'Искать в браузере'**
  String get searchInBrowser;

  /// No description provided for @priceNotTaken.
  ///
  /// In ru, this message translates to:
  /// **'Цена из интернета не берётся — укажите свою.'**
  String get priceNotTaken;

  /// No description provided for @dayToday.
  ///
  /// In ru, this message translates to:
  /// **'Сегодня'**
  String get dayToday;

  /// No description provided for @pricesTitle.
  ///
  /// In ru, this message translates to:
  /// **'Цены продажи'**
  String get pricesTitle;

  /// No description provided for @pricesSub.
  ///
  /// In ru, this message translates to:
  /// **'закупка изменилась: {a} · новых: {b}'**
  String pricesSub(int a, int b);

  /// No description provided for @ruleLabel.
  ///
  /// In ru, this message translates to:
  /// **'Правило'**
  String get ruleLabel;

  /// No description provided for @roundTo.
  ///
  /// In ru, this message translates to:
  /// **'Округлять до'**
  String get roundTo;

  /// No description provided for @applyToAll.
  ///
  /// In ru, this message translates to:
  /// **'Ко всем строкам, не только изменённым'**
  String get applyToAll;

  /// No description provided for @costWas.
  ///
  /// In ru, this message translates to:
  /// **'закупка {was} → {now}'**
  String costWas(String was, String now);

  /// No description provided for @newItemShort.
  ///
  /// In ru, this message translates to:
  /// **'новый'**
  String get newItemShort;

  /// No description provided for @applyPrices.
  ///
  /// In ru, this message translates to:
  /// **'Применить цены'**
  String get applyPrices;

  /// No description provided for @postSummary.
  ///
  /// In ru, this message translates to:
  /// **'Позиций: {a} · штук: {qty}\nНовых товаров: {b}\nЦен продажи изменится: {n}\nЗакупка: {sum}'**
  String postSummary(int a, String qty, int b, int n, String sum);

  /// No description provided for @quotesTitle.
  ///
  /// In ru, this message translates to:
  /// **'КП и счета'**
  String get quotesTitle;

  /// No description provided for @quoteNew.
  ///
  /// In ru, this message translates to:
  /// **'Коммерческое предложение'**
  String get quoteNew;

  /// No description provided for @invoiceNew.
  ///
  /// In ru, this message translates to:
  /// **'Счёт на оплату'**
  String get invoiceNew;

  /// No description provided for @quotesWaiting.
  ///
  /// In ru, this message translates to:
  /// **'Ждут ответа'**
  String get quotesWaiting;

  /// No description provided for @invoicesUnpaid.
  ///
  /// In ru, this message translates to:
  /// **'Не оплачены'**
  String get invoicesUnpaid;

  /// No description provided for @invoicesOverdue.
  ///
  /// In ru, this message translates to:
  /// **'Просрочено'**
  String get invoicesOverdue;

  /// No description provided for @filterAll.
  ///
  /// In ru, this message translates to:
  /// **'Все'**
  String get filterAll;

  /// No description provided for @filterQuotes.
  ///
  /// In ru, this message translates to:
  /// **'КП'**
  String get filterQuotes;

  /// No description provided for @filterInvoices.
  ///
  /// In ru, this message translates to:
  /// **'Счета'**
  String get filterInvoices;

  /// No description provided for @stDraft.
  ///
  /// In ru, this message translates to:
  /// **'Черновик'**
  String get stDraft;

  /// No description provided for @stSent.
  ///
  /// In ru, this message translates to:
  /// **'Отправлено'**
  String get stSent;

  /// No description provided for @stAccepted.
  ///
  /// In ru, this message translates to:
  /// **'Принято → счёт'**
  String get stAccepted;

  /// No description provided for @stDeclined.
  ///
  /// In ru, this message translates to:
  /// **'Отклонено'**
  String get stDeclined;

  /// No description provided for @stIssued.
  ///
  /// In ru, this message translates to:
  /// **'Ждёт оплаты'**
  String get stIssued;

  /// No description provided for @stPartial.
  ///
  /// In ru, this message translates to:
  /// **'Оплачен частично'**
  String get stPartial;

  /// No description provided for @stPaid.
  ///
  /// In ru, this message translates to:
  /// **'Оплачен'**
  String get stPaid;

  /// No description provided for @validUntil.
  ///
  /// In ru, this message translates to:
  /// **'Действует до {date}'**
  String validUntil(String date);

  /// No description provided for @payUntil.
  ///
  /// In ru, this message translates to:
  /// **'Оплатить до {date}'**
  String payUntil(String date);

  /// No description provided for @fromCart.
  ///
  /// In ru, this message translates to:
  /// **'Из текущего чека'**
  String get fromCart;

  /// No description provided for @useWholesale.
  ///
  /// In ru, this message translates to:
  /// **'Оптовые цены'**
  String get useWholesale;

  /// No description provided for @innLabel.
  ///
  /// In ru, this message translates to:
  /// **'ИНН'**
  String get innLabel;

  /// No description provided for @docSendPdf.
  ///
  /// In ru, this message translates to:
  /// **'Отправить PDF'**
  String get docSendPdf;

  /// No description provided for @invoiceFromQuote.
  ///
  /// In ru, this message translates to:
  /// **'Выставить счёт по КП'**
  String get invoiceFromQuote;

  /// No description provided for @takePayment.
  ///
  /// In ru, this message translates to:
  /// **'Принять оплату'**
  String get takePayment;

  /// No description provided for @sellFromDoc.
  ///
  /// In ru, this message translates to:
  /// **'Провести продажу'**
  String get sellFromDoc;

  /// No description provided for @markDeclined.
  ///
  /// In ru, this message translates to:
  /// **'Клиент отказался'**
  String get markDeclined;

  /// No description provided for @editDoc.
  ///
  /// In ru, this message translates to:
  /// **'Изменить'**
  String get editDoc;

  /// No description provided for @deleteDoc.
  ///
  /// In ru, this message translates to:
  /// **'Удалить документ'**
  String get deleteDoc;

  /// No description provided for @paidOf.
  ///
  /// In ru, this message translates to:
  /// **'оплачено {paid} из {total}'**
  String paidOf(String paid, String total);

  /// No description provided for @basedOnQuote.
  ///
  /// In ru, this message translates to:
  /// **'по {number}'**
  String basedOnQuote(String number);

  /// No description provided for @quotesLocalNote.
  ///
  /// In ru, this message translates to:
  /// **'КП и счета общие с программой владельца на ПК и другими телефонами компании. Продажа по счёту — обычный чек NurCRM.'**
  String get quotesLocalNote;

  /// No description provided for @addLine.
  ///
  /// In ru, this message translates to:
  /// **'Добавить товар'**
  String get addLine;

  /// No description provided for @docDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидка, сом'**
  String get docDiscount;

  /// No description provided for @esfTitle.
  ///
  /// In ru, this message translates to:
  /// **'ККМ и ЭСФ'**
  String get esfTitle;

  /// No description provided for @esfQueue.
  ///
  /// In ru, this message translates to:
  /// **'Чеков в очереди: {n} — уйдут, когда появится связь'**
  String esfQueue(int n);

  /// No description provided for @esfOnline.
  ///
  /// In ru, this message translates to:
  /// **'Касса на связи, очередь пуста'**
  String get esfOnline;

  /// No description provided for @esfIssue.
  ///
  /// In ru, this message translates to:
  /// **'Выписать ЭСФ'**
  String get esfIssue;

  /// No description provided for @esfBuyerInn.
  ///
  /// In ru, this message translates to:
  /// **'ИНН покупателя'**
  String get esfBuyerInn;

  /// No description provided for @esfBuyerName.
  ///
  /// In ru, this message translates to:
  /// **'Покупатель'**
  String get esfBuyerName;

  /// No description provided for @esfPayForm.
  ///
  /// In ru, this message translates to:
  /// **'Форма оплаты'**
  String get esfPayForm;

  /// No description provided for @esfCash.
  ///
  /// In ru, this message translates to:
  /// **'Наличная'**
  String get esfCash;

  /// No description provided for @esfNonCash.
  ///
  /// In ru, this message translates to:
  /// **'Безналичная'**
  String get esfNonCash;

  /// No description provided for @esfContract.
  ///
  /// In ru, this message translates to:
  /// **'Договор № и дата'**
  String get esfContract;

  /// No description provided for @esfSum.
  ///
  /// In ru, this message translates to:
  /// **'Сумма, сом'**
  String get esfSum;

  /// No description provided for @esfDraftSaved.
  ///
  /// In ru, this message translates to:
  /// **'Черновик ЭСФ сохранён'**
  String get esfDraftSaved;

  /// No description provided for @esfSendTax.
  ///
  /// In ru, this message translates to:
  /// **'Отправить в налоговую'**
  String get esfSendTax;

  /// No description provided for @esfDrafts.
  ///
  /// In ru, this message translates to:
  /// **'Черновики ЭСФ'**
  String get esfDrafts;

  /// No description provided for @esfIncoming.
  ///
  /// In ru, this message translates to:
  /// **'Входящие ЭСФ от поставщиков'**
  String get esfIncoming;

  /// No description provided for @esfStub.
  ///
  /// In ru, this message translates to:
  /// **'Отправка в налоговую (ЭСФ ГНС КР) и входящие ЭСФ заработают, когда сервер NurCRM подключит налоговую. Сейчас можно готовить черновики — данные покупателя и суммы сохранятся.'**
  String get esfStub;

  /// No description provided for @smartCam.
  ///
  /// In ru, this message translates to:
  /// **'Умная камера'**
  String get smartCam;

  /// No description provided for @byLook.
  ///
  /// In ru, this message translates to:
  /// **'По виду'**
  String get byLook;

  /// No description provided for @byLookHint.
  ///
  /// In ru, this message translates to:
  /// **'Снимите товар без штрихкода — ИИ узнает его и найдёт в каталоге'**
  String get byLookHint;

  /// No description provided for @recognizing.
  ///
  /// In ru, this message translates to:
  /// **'Узнаю товар…'**
  String get recognizing;

  /// No description provided for @recognizedNone.
  ///
  /// In ru, this message translates to:
  /// **'Не узнал товар — снимите ближе и при свете'**
  String get recognizedNone;

  /// No description provided for @seenOnPhoto.
  ///
  /// In ru, this message translates to:
  /// **'На снимке'**
  String get seenOnPhoto;

  /// No description provided for @notInCatalog.
  ///
  /// In ru, this message translates to:
  /// **'нет в каталоге'**
  String get notInCatalog;

  /// No description provided for @aiKeyNeeded.
  ///
  /// In ru, this message translates to:
  /// **'Для умной камеры нужен ключ ИИ (Gemini) — тот же, что у Нур Советника на кассе. Его можно вставить здесь.'**
  String get aiKeyNeeded;

  /// No description provided for @aiKeyLabel.
  ///
  /// In ru, this message translates to:
  /// **'Ключ Gemini'**
  String get aiKeyLabel;

  /// No description provided for @smartShelf.
  ///
  /// In ru, this message translates to:
  /// **'Полка'**
  String get smartShelf;

  /// No description provided for @smartInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Накладная'**
  String get smartInvoice;

  /// No description provided for @smartLabels.
  ///
  /// In ru, this message translates to:
  /// **'Этикетки'**
  String get smartLabels;

  /// No description provided for @smartHint.
  ///
  /// In ru, this message translates to:
  /// **'Держите телефон ровно — камера ищет товары и ценники'**
  String get smartHint;

  /// No description provided for @takePhoto.
  ///
  /// In ru, this message translates to:
  /// **'Сделать снимок'**
  String get takePhoto;

  /// No description provided for @morePhoto.
  ///
  /// In ru, this message translates to:
  /// **'Ещё снимок'**
  String get morePhoto;

  /// No description provided for @seenInBase.
  ///
  /// In ru, this message translates to:
  /// **'Есть в базе · {n}'**
  String seenInBase(int n);

  /// No description provided for @seenNew.
  ///
  /// In ru, this message translates to:
  /// **'Новых · {n}'**
  String seenNew(int n);

  /// No description provided for @smartNext.
  ///
  /// In ru, this message translates to:
  /// **'Далее — в приёмку · {n}'**
  String smartNext(int n);

  /// No description provided for @bulkImport.
  ///
  /// In ru, this message translates to:
  /// **'Массовая загрузка'**
  String get bulkImport;

  /// No description provided for @bulkPickFile.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать файл Excel или CSV'**
  String get bulkPickFile;

  /// No description provided for @bulkPaste.
  ///
  /// In ru, this message translates to:
  /// **'Вставить скопированное из Excel'**
  String get bulkPaste;

  /// No description provided for @bulkTemplate.
  ///
  /// In ru, this message translates to:
  /// **'Шаблон файла'**
  String get bulkTemplate;

  /// No description provided for @bulkHint.
  ///
  /// In ru, this message translates to:
  /// **'Столбцы: Название · Штрихкод · Цена продажи · Закупка · Количество · Единица · Категория. Первая строка — заголовки (можно в любом порядке). Товар с тем же штрихкодом не дублируется: прибавится количество и обновятся цены.'**
  String get bulkHint;

  /// No description provided for @bulkSummary.
  ///
  /// In ru, this message translates to:
  /// **'Строк: {n} · новых {a} · уже есть {b}'**
  String bulkSummary(int n, int a, int b);

  /// No description provided for @bulkBad.
  ///
  /// In ru, this message translates to:
  /// **'пропущено: нет названия или цены'**
  String get bulkBad;

  /// No description provided for @bulkExists.
  ///
  /// In ru, this message translates to:
  /// **'уже есть — прибавится'**
  String get bulkExists;

  /// No description provided for @bulkUpload.
  ///
  /// In ru, this message translates to:
  /// **'Загрузить {n}'**
  String bulkUpload(int n);

  /// No description provided for @bulkDone.
  ///
  /// In ru, this message translates to:
  /// **'Загружено: {n}'**
  String bulkDone(int n);

  /// No description provided for @bulkNothing.
  ///
  /// In ru, this message translates to:
  /// **'В файле не нашлось строк с товарами'**
  String get bulkNothing;

  /// No description provided for @notFoundTitle.
  ///
  /// In ru, this message translates to:
  /// **'Товара нет в каталоге'**
  String get notFoundTitle;

  /// No description provided for @notFoundAsk.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code}. Добавить новый товар с этим штрихкодом?'**
  String notFoundAsk(String code);

  /// No description provided for @addNewProduct.
  ///
  /// In ru, this message translates to:
  /// **'Добавить товар'**
  String get addNewProduct;

  /// No description provided for @supplierLabel.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик'**
  String get supplierLabel;

  /// No description provided for @supplierDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидка поставщика, %'**
  String get supplierDiscount;

  /// No description provided for @costWithDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Закупка со скидкой: {sum}'**
  String costWithDiscount(String sum);

  /// No description provided for @supplierReceiptNote.
  ///
  /// In ru, this message translates to:
  /// **'Количество придёт приходом от поставщика — в NurCRM видно, у кого и почём купили.'**
  String get supplierReceiptNote;

  /// No description provided for @retailPrice.
  ///
  /// In ru, this message translates to:
  /// **'Розничная цена'**
  String get retailPrice;

  /// No description provided for @altBarcodesLabel.
  ///
  /// In ru, this message translates to:
  /// **'Доп. штрихкоды'**
  String get altBarcodesLabel;

  /// No description provided for @altBarcodesHint.
  ///
  /// In ru, this message translates to:
  /// **'Другой штрихкод того же товара или упаковки: у коробки укажите, сколько в ней штук — скан коробки добавит их все.'**
  String get altBarcodesHint;

  /// No description provided for @altBarcodeAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить штрихкод'**
  String get altBarcodeAdd;

  /// No description provided for @packQty.
  ///
  /// In ru, this message translates to:
  /// **'Штук'**
  String get packQty;

  /// No description provided for @packName.
  ///
  /// In ru, this message translates to:
  /// **'Упаковка'**
  String get packName;

  /// No description provided for @photosLabel.
  ///
  /// In ru, this message translates to:
  /// **'Фото товара'**
  String get photosLabel;

  /// No description provided for @photoCamera.
  ///
  /// In ru, this message translates to:
  /// **'Камера'**
  String get photoCamera;

  /// No description provided for @photoGallery.
  ///
  /// In ru, this message translates to:
  /// **'Галерея'**
  String get photoGallery;

  /// No description provided for @photoInternet.
  ///
  /// In ru, this message translates to:
  /// **'Из интернета'**
  String get photoInternet;

  /// No description provided for @photosSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу фото…'**
  String get photosSearching;

  /// No description provided for @photoFirstMain.
  ///
  /// In ru, this message translates to:
  /// **'Первое фото — главное'**
  String get photoFirstMain;

  /// No description provided for @descriptionLabel.
  ///
  /// In ru, this message translates to:
  /// **'Описание — для сайта и бота'**
  String get descriptionLabel;

  /// No description provided for @descriptionFind.
  ///
  /// In ru, this message translates to:
  /// **'Найти описание в интернете'**
  String get descriptionFind;

  /// No description provided for @descriptionWriting.
  ///
  /// In ru, this message translates to:
  /// **'Пишу описание…'**
  String get descriptionWriting;

  /// No description provided for @lowStockPull.
  ///
  /// In ru, this message translates to:
  /// **'↑ Потяните вверх — что заканчивается'**
  String get lowStockPull;

  /// No description provided for @lowStockTitle.
  ///
  /// In ru, this message translates to:
  /// **'Заканчивается · {n}'**
  String lowStockTitle(int n);

  /// No description provided for @lowStockEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Всего хватает — остатки в норме'**
  String get lowStockEmpty;

  /// No description provided for @summaryTitle.
  ///
  /// In ru, this message translates to:
  /// **'Сводка'**
  String get summaryTitle;

  /// No description provided for @periodToday.
  ///
  /// In ru, this message translates to:
  /// **'Сегодня'**
  String get periodToday;

  /// No description provided for @periodWeek.
  ///
  /// In ru, this message translates to:
  /// **'Неделя'**
  String get periodWeek;

  /// No description provided for @periodMonth.
  ///
  /// In ru, this message translates to:
  /// **'Месяц'**
  String get periodMonth;

  /// No description provided for @kpiRevenue.
  ///
  /// In ru, this message translates to:
  /// **'Выручка'**
  String get kpiRevenue;

  /// No description provided for @kpiChecks.
  ///
  /// In ru, this message translates to:
  /// **'Чеков'**
  String get kpiChecks;

  /// No description provided for @kpiAvg.
  ///
  /// In ru, this message translates to:
  /// **'Средний чек'**
  String get kpiAvg;

  /// No description provided for @kpiProfit.
  ///
  /// In ru, this message translates to:
  /// **'Прибыль'**
  String get kpiProfit;

  /// No description provided for @revenueByDay.
  ///
  /// In ru, this message translates to:
  /// **'Выручка по дням'**
  String get revenueByDay;

  /// No description provided for @paymentMethods.
  ///
  /// In ru, this message translates to:
  /// **'Способы оплаты'**
  String get paymentMethods;

  /// No description provided for @chartBestDay.
  ///
  /// In ru, this message translates to:
  /// **'Лучший день'**
  String get chartBestDay;

  /// No description provided for @chartWorstDay.
  ///
  /// In ru, this message translates to:
  /// **'Самый слабый день'**
  String get chartWorstDay;

  /// No description provided for @topProducts.
  ///
  /// In ru, this message translates to:
  /// **'Лучшие товары'**
  String get topProducts;

  /// No description provided for @noSalesPeriod.
  ///
  /// In ru, this message translates to:
  /// **'За этот период продаж нет'**
  String get noSalesPeriod;

  /// No description provided for @abcTitle.
  ///
  /// In ru, this message translates to:
  /// **'ABC-анализ'**
  String get abcTitle;

  /// No description provided for @abcByRevenue.
  ///
  /// In ru, this message translates to:
  /// **'По выручке'**
  String get abcByRevenue;

  /// No description provided for @abcByProfit.
  ///
  /// In ru, this message translates to:
  /// **'По прибыли'**
  String get abcByProfit;

  /// No description provided for @abcByQty.
  ///
  /// In ru, this message translates to:
  /// **'По штукам'**
  String get abcByQty;

  /// No description provided for @abcA.
  ///
  /// In ru, this message translates to:
  /// **'Кормят магазин'**
  String get abcA;

  /// No description provided for @abcB.
  ///
  /// In ru, this message translates to:
  /// **'Середина'**
  String get abcB;

  /// No description provided for @abcC.
  ///
  /// In ru, this message translates to:
  /// **'Хвост'**
  String get abcC;

  /// No description provided for @abcGroupNote.
  ///
  /// In ru, this message translates to:
  /// **'{n} поз. · {share} %'**
  String abcGroupNote(int n, String share);

  /// No description provided for @paretoTitle.
  ///
  /// In ru, this message translates to:
  /// **'Диаграмма Парето'**
  String get paretoTitle;

  /// No description provided for @paretoHint.
  ///
  /// In ru, this message translates to:
  /// **'Столбцы — вклад товара, линия — накопленная доля. Товары левее отметки 80 % — группа A.'**
  String get paretoHint;

  /// No description provided for @advisorTitle.
  ///
  /// In ru, this message translates to:
  /// **'Нур Советник'**
  String get advisorTitle;

  /// No description provided for @advisorOnline.
  ///
  /// In ru, this message translates to:
  /// **'Отвечает по данным вашего магазина'**
  String get advisorOnline;

  /// No description provided for @advisorAsk.
  ///
  /// In ru, this message translates to:
  /// **'Спросите о своём магазине…'**
  String get advisorAsk;

  /// No description provided for @advisorThinking.
  ///
  /// In ru, this message translates to:
  /// **'Советник думает…'**
  String get advisorThinking;

  /// No description provided for @advisorQ1.
  ///
  /// In ru, this message translates to:
  /// **'Сколько продали вчера?'**
  String get advisorQ1;

  /// No description provided for @advisorQ2.
  ///
  /// In ru, this message translates to:
  /// **'Кто должен?'**
  String get advisorQ2;

  /// No description provided for @advisorQ3.
  ///
  /// In ru, this message translates to:
  /// **'Что заказать?'**
  String get advisorQ3;

  /// No description provided for @advisorQ4.
  ///
  /// In ru, this message translates to:
  /// **'Как прошла неделя?'**
  String get advisorQ4;

  /// No description provided for @advisorNew.
  ///
  /// In ru, this message translates to:
  /// **'Новый разговор'**
  String get advisorNew;

  /// No description provided for @advisorNoKey.
  ///
  /// In ru, this message translates to:
  /// **'Ключа ИИ нет. Добавьте его в «Настройка ИИ» → «Ключи Gemini» на этом телефоне (или в программе владельца: Нур Советник → ⚙ → Модели ИИ и ключи)'**
  String get advisorNoKey;

  /// No description provided for @advisorStageData.
  ///
  /// In ru, this message translates to:
  /// **'Собираю данные магазина…'**
  String get advisorStageData;

  /// No description provided for @advisorStageAsk.
  ///
  /// In ru, this message translates to:
  /// **'Спрашиваю ИИ…'**
  String get advisorStageAsk;

  /// No description provided for @advisorError.
  ///
  /// In ru, this message translates to:
  /// **'Советник не ответил: {error}'**
  String advisorError(String error);

  /// No description provided for @callTitle.
  ///
  /// In ru, this message translates to:
  /// **'Разговор'**
  String get callTitle;

  /// No description provided for @callConnecting.
  ///
  /// In ru, this message translates to:
  /// **'Подключаюсь…'**
  String get callConnecting;

  /// No description provided for @callPreparing.
  ///
  /// In ru, this message translates to:
  /// **'Готовлю данные магазина…'**
  String get callPreparing;

  /// No description provided for @callListening.
  ///
  /// In ru, this message translates to:
  /// **'Слушаю…'**
  String get callListening;

  /// No description provided for @callThinking.
  ///
  /// In ru, this message translates to:
  /// **'Думаю…'**
  String get callThinking;

  /// No description provided for @callSpeaking.
  ///
  /// In ru, this message translates to:
  /// **'Говорю… (нажмите, чтобы перебить)'**
  String get callSpeaking;

  /// No description provided for @callEnded.
  ///
  /// In ru, this message translates to:
  /// **'Звонок завершён'**
  String get callEnded;

  /// No description provided for @callEnd.
  ///
  /// In ru, this message translates to:
  /// **'Завершить'**
  String get callEnd;

  /// No description provided for @callMicOff.
  ///
  /// In ru, this message translates to:
  /// **'Микрофон выкл.'**
  String get callMicOff;

  /// No description provided for @callMicOn.
  ///
  /// In ru, this message translates to:
  /// **'Микрофон вкл.'**
  String get callMicOn;

  /// No description provided for @callSpeakerOn.
  ///
  /// In ru, this message translates to:
  /// **'Громкая связь'**
  String get callSpeakerOn;

  /// No description provided for @callSpeakerOff.
  ///
  /// In ru, this message translates to:
  /// **'Без громкой связи'**
  String get callSpeakerOff;

  /// No description provided for @callCost.
  ///
  /// In ru, this message translates to:
  /// **'Звонок длится до {n} мин и расходует лимит ключа ИИ быстрее, чем чат.'**
  String callCost(int n);

  /// No description provided for @callLimitSoon.
  ///
  /// In ru, this message translates to:
  /// **'Через минуту звонок завершится'**
  String get callLimitSoon;

  /// No description provided for @callEndedLimit.
  ///
  /// In ru, this message translates to:
  /// **'Звонок завершён: прошло {n} мин. Можно позвонить снова.'**
  String callEndedLimit(int n);

  /// No description provided for @callEndedFocus.
  ///
  /// In ru, this message translates to:
  /// **'Звонок прерван: входящий звонок или приложение свёрнуто.'**
  String get callEndedFocus;

  /// No description provided for @callFailed.
  ///
  /// In ru, this message translates to:
  /// **'Звонок не удался: {error}'**
  String callFailed(String error);

  /// No description provided for @callNoMic.
  ///
  /// In ru, this message translates to:
  /// **'Нет доступа к микрофону. Разрешите микрофон для NurCRM в настройках телефона.'**
  String get callNoMic;

  /// No description provided for @callOpenSettings.
  ///
  /// In ru, this message translates to:
  /// **'Открыть настройки'**
  String get callOpenSettings;

  /// No description provided for @callUnsupported.
  ///
  /// In ru, this message translates to:
  /// **'Голосовой звонок работает на телефоне Android.'**
  String get callUnsupported;

  /// No description provided for @callTableReady.
  ///
  /// In ru, this message translates to:
  /// **'Таблица с цифрами будет в чате после звонка'**
  String get callTableReady;

  /// No description provided for @callClose.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть'**
  String get callClose;

  /// No description provided for @callYou.
  ///
  /// In ru, this message translates to:
  /// **'Вы'**
  String get callYou;

  /// No description provided for @checkTab.
  ///
  /// In ru, this message translates to:
  /// **'Чек · {n}'**
  String checkTab(int n);

  /// No description provided for @deleteProduct.
  ///
  /// In ru, this message translates to:
  /// **'Удалить товар'**
  String get deleteProduct;

  /// No description provided for @deleteProductAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить «{name}»? Продажи и отчёты по нему останутся.'**
  String deleteProductAsk(String name);

  /// No description provided for @productDeleted.
  ///
  /// In ru, this message translates to:
  /// **'Товар удалён'**
  String get productDeleted;

  /// No description provided for @smartUpload.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{Загрузить {n} товар на склад} few{Загрузить {n} товара на склад} many{Загрузить {n} товаров на склад} other{Загрузить {n} товара на склад}}'**
  String smartUpload(int n);

  /// No description provided for @smartToReceive.
  ///
  /// In ru, this message translates to:
  /// **'В приёмку с поставщиком'**
  String get smartToReceive;

  /// No description provided for @smartShots.
  ///
  /// In ru, this message translates to:
  /// **'Снимков: {n}'**
  String smartShots(int n);

  /// No description provided for @smartPriceRule.
  ///
  /// In ru, this message translates to:
  /// **'Цена продажи новых: +30 % к закупке, до 5 сом'**
  String get smartPriceRule;

  /// No description provided for @smartUploaded.
  ///
  /// In ru, this message translates to:
  /// **'Загружено на склад: {n}'**
  String smartUploaded(int n);

  /// No description provided for @sellingPrice.
  ///
  /// In ru, this message translates to:
  /// **'Продажная цена'**
  String get sellingPrice;

  /// No description provided for @photoLabel.
  ///
  /// In ru, this message translates to:
  /// **'Фото'**
  String get photoLabel;

  /// No description provided for @shiftDetails.
  ///
  /// In ru, this message translates to:
  /// **'Отчёт смены'**
  String get shiftDetails;

  /// No description provided for @shOpened.
  ///
  /// In ru, this message translates to:
  /// **'Открыта'**
  String get shOpened;

  /// No description provided for @shClosed.
  ///
  /// In ru, this message translates to:
  /// **'Закрыта'**
  String get shClosed;

  /// No description provided for @shOpeningCash.
  ///
  /// In ru, this message translates to:
  /// **'В кассе на начало'**
  String get shOpeningCash;

  /// No description provided for @shNonCash.
  ///
  /// In ru, this message translates to:
  /// **'Безнал'**
  String get shNonCash;

  /// No description provided for @shDebt.
  ///
  /// In ru, this message translates to:
  /// **'В долг'**
  String get shDebt;

  /// No description provided for @shReturns.
  ///
  /// In ru, this message translates to:
  /// **'Возвраты'**
  String get shReturns;

  /// No description provided for @shIncome.
  ///
  /// In ru, this message translates to:
  /// **'Прочий приход'**
  String get shIncome;

  /// No description provided for @shExpected.
  ///
  /// In ru, this message translates to:
  /// **'Должно быть в кассе'**
  String get shExpected;

  /// No description provided for @shCounted.
  ///
  /// In ru, this message translates to:
  /// **'Пересчитано'**
  String get shCounted;

  /// No description provided for @shDifference.
  ///
  /// In ru, this message translates to:
  /// **'Разница'**
  String get shDifference;

  /// No description provided for @orderReadyNotify.
  ///
  /// In ru, this message translates to:
  /// **'Здравствуйте, {name}! Ваш заказ №{num} готов к выдаче. К оплате {sum} сом. Ждём вас!'**
  String orderReadyNotify(String name, String num, String sum);

  /// No description provided for @customSize.
  ///
  /// In ru, this message translates to:
  /// **'Свой размер'**
  String get customSize;

  /// No description provided for @pickSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать поставщика'**
  String get pickSupplier;

  /// No description provided for @addProductsHint.
  ///
  /// In ru, this message translates to:
  /// **'Найдите товар и нажмите, чтобы добавить'**
  String get addProductsHint;

  /// No description provided for @removeAction.
  ///
  /// In ru, this message translates to:
  /// **'Убрать'**
  String get removeAction;

  /// No description provided for @esfExportCsv.
  ///
  /// In ru, this message translates to:
  /// **'Выгрузить в Excel (CSV)'**
  String get esfExportCsv;

  /// No description provided for @esfExportAll.
  ///
  /// In ru, this message translates to:
  /// **'Все черновики в Excel (CSV)'**
  String get esfExportAll;

  /// No description provided for @esfTaxSoon.
  ///
  /// In ru, this message translates to:
  /// **'Отправка в налоговую заработает, когда сервер NurCRM подключит ЭСФ ГНС. Пока выгрузите в Excel и загрузите на сайте ГНС.'**
  String get esfTaxSoon;

  /// No description provided for @dateLabel.
  ///
  /// In ru, this message translates to:
  /// **'Дата'**
  String get dateLabel;

  /// No description provided for @supplierNoLow.
  ///
  /// In ru, this message translates to:
  /// **'У этого поставщика нет заканчивающихся товаров'**
  String get supplierNoLow;

  /// No description provided for @supplierLowAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить заканчивающиеся товары поставщика'**
  String get supplierLowAdd;

  /// No description provided for @inStockOnly.
  ///
  /// In ru, this message translates to:
  /// **'В наличии'**
  String get inStockOnly;

  /// No description provided for @allCategories.
  ///
  /// In ru, this message translates to:
  /// **'Все категории'**
  String get allCategories;

  /// No description provided for @catalogPick.
  ///
  /// In ru, this message translates to:
  /// **'Из каталога'**
  String get catalogPick;

  /// No description provided for @themeAuto.
  ///
  /// In ru, this message translates to:
  /// **'По времени'**
  String get themeAuto;

  /// No description provided for @darkFrom.
  ///
  /// In ru, this message translates to:
  /// **'Тёмная с'**
  String get darkFrom;

  /// No description provided for @darkTo.
  ///
  /// In ru, this message translates to:
  /// **'до'**
  String get darkTo;

  /// No description provided for @leaveAsk.
  ///
  /// In ru, this message translates to:
  /// **'Вы точно хотите выйти?'**
  String get leaveAsk;

  /// No description provided for @leaveAskSub.
  ///
  /// In ru, this message translates to:
  /// **'Несохранённые изменения пропадут.'**
  String get leaveAskSub;

  /// No description provided for @leaveYes.
  ///
  /// In ru, this message translates to:
  /// **'Да, конечно'**
  String get leaveYes;

  /// No description provided for @leaveNo.
  ///
  /// In ru, this message translates to:
  /// **'Нет, случайно нажал'**
  String get leaveNo;

  /// No description provided for @aiSettings.
  ///
  /// In ru, this message translates to:
  /// **'Настройка ИИ'**
  String get aiSettings;

  /// No description provided for @aiSettingsHint.
  ///
  /// In ru, this message translates to:
  /// **'Нур Советник отвечает через Gemini. Если у Gemini кончился бесплатный лимит — через Groq, затем OpenRouter. Ключи бесплатные; сохраняются в NurCRM и работают на телефоне, кассе и в программе владельца.'**
  String get aiSettingsHint;

  /// No description provided for @aiConnected.
  ///
  /// In ru, this message translates to:
  /// **'подключён'**
  String get aiConnected;

  /// No description provided for @aiNoKeyShort.
  ///
  /// In ru, this message translates to:
  /// **'нет ключа'**
  String get aiNoKeyShort;

  /// No description provided for @aiGetKey.
  ///
  /// In ru, this message translates to:
  /// **'Получить ключ'**
  String get aiGetKey;

  /// No description provided for @aiTest.
  ///
  /// In ru, this message translates to:
  /// **'Проверить'**
  String get aiTest;

  /// No description provided for @aiTestOk.
  ///
  /// In ru, this message translates to:
  /// **'Работает ✓'**
  String get aiTestOk;

  /// No description provided for @aiKeysSaved.
  ///
  /// In ru, this message translates to:
  /// **'Ключи сохранены'**
  String get aiKeysSaved;

  /// No description provided for @aiPasteKey.
  ///
  /// In ru, this message translates to:
  /// **'Вставьте новый ключ'**
  String get aiPasteKey;

  /// No description provided for @aiRemoveKey.
  ///
  /// In ru, this message translates to:
  /// **'Убрать ключ'**
  String get aiRemoveKey;

  /// No description provided for @payQrTitle.
  ///
  /// In ru, this message translates to:
  /// **'QR для оплаты'**
  String get payQrTitle;

  /// No description provided for @payQrHint.
  ///
  /// In ru, this message translates to:
  /// **'Добавьте QR своих банков (MBank, Optima и др.). Покупатель сканирует QR с суммой чека и платит в приложении банка. Укажите, каким кассирам какой QR показывать — у кассира на выбор до 5 банков. Список общий для всех телефонов магазина.'**
  String get payQrHint;

  /// No description provided for @payQrAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить QR'**
  String get payQrAdd;

  /// No description provided for @payQrBank.
  ///
  /// In ru, this message translates to:
  /// **'Банк'**
  String get payQrBank;

  /// No description provided for @payQrCode.
  ///
  /// In ru, this message translates to:
  /// **'QR банка'**
  String get payQrCode;

  /// No description provided for @payQrScan.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать'**
  String get payQrScan;

  /// No description provided for @payQrGallery.
  ///
  /// In ru, this message translates to:
  /// **'Из галереи (скриншот)'**
  String get payQrGallery;

  /// No description provided for @payQrPaste.
  ///
  /// In ru, this message translates to:
  /// **'Вставить ссылку'**
  String get payQrPaste;

  /// No description provided for @payQrDynamic.
  ///
  /// In ru, this message translates to:
  /// **'Сумма чека в QR'**
  String get payQrDynamic;

  /// No description provided for @payQrDynamicSub.
  ///
  /// In ru, this message translates to:
  /// **'Покупателю не нужно набирать сумму (стандарт ELQR, как на кассе; проверено на MBank). Если банк покупателя не примет — выключите.'**
  String get payQrDynamicSub;

  /// No description provided for @payQrStaticOnly.
  ///
  /// In ru, this message translates to:
  /// **'Этот QR без стандарта ELQR — сумма не вписывается, покажется как есть'**
  String get payQrStaticOnly;

  /// No description provided for @payQrCashiers.
  ///
  /// In ru, this message translates to:
  /// **'Кому показывать'**
  String get payQrCashiers;

  /// No description provided for @payQrAllCashiers.
  ///
  /// In ru, this message translates to:
  /// **'Всем кассирам'**
  String get payQrAllCashiers;

  /// No description provided for @payQrNotRecognized.
  ///
  /// In ru, this message translates to:
  /// **'QR не распознан'**
  String get payQrNotRecognized;

  /// No description provided for @payQrShowCustomer.
  ///
  /// In ru, this message translates to:
  /// **'Покажите покупателю (нажмите — крупно). После оплаты нажмите «Оплатить».'**
  String get payQrShowCustomer;

  /// No description provided for @payQrNone.
  ///
  /// In ru, this message translates to:
  /// **'QR для оплаты не добавлены — владелец добавляет в «Управление → QR для оплаты».'**
  String get payQrNone;

  /// No description provided for @payQrNoneOwner.
  ///
  /// In ru, this message translates to:
  /// **'Пока ни одного QR. Нажмите «Добавить QR».'**
  String get payQrNoneOwner;

  /// No description provided for @payQrSaved.
  ///
  /// In ru, this message translates to:
  /// **'QR сохранены — у кассиров появятся сразу'**
  String get payQrSaved;

  /// No description provided for @payQrDelete.
  ///
  /// In ru, this message translates to:
  /// **'Удалить QR'**
  String get payQrDelete;

  /// No description provided for @grpAi.
  ///
  /// In ru, this message translates to:
  /// **'ИИ и аналитика'**
  String get grpAi;

  /// No description provided for @grpStock.
  ///
  /// In ru, this message translates to:
  /// **'Товары и склад'**
  String get grpStock;

  /// No description provided for @grpMoney.
  ///
  /// In ru, this message translates to:
  /// **'Продажи и деньги'**
  String get grpMoney;

  /// No description provided for @grpClients.
  ///
  /// In ru, this message translates to:
  /// **'Клиенты и документы'**
  String get grpClients;

  /// No description provided for @grpTeam.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудники'**
  String get grpTeam;

  /// No description provided for @findSection.
  ///
  /// In ru, this message translates to:
  /// **'Найти раздел'**
  String get findSection;

  /// No description provided for @liveAuto.
  ///
  /// In ru, this message translates to:
  /// **'Авто'**
  String get liveAuto;

  /// No description provided for @liveHintSale.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на товар и нажмите «Сканировать»'**
  String get liveHintSale;

  /// No description provided for @liveHintShelf.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на полку с товарами'**
  String get liveHintShelf;

  /// No description provided for @liveHintInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на накладную целиком'**
  String get liveHintInvoice;

  /// No description provided for @liveHintLabels.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на ценники и этикетки'**
  String get liveHintLabels;

  /// No description provided for @auditTitle.
  ///
  /// In ru, this message translates to:
  /// **'Журнал аудита'**
  String get auditTitle;

  /// No description provided for @auditSub.
  ///
  /// In ru, this message translates to:
  /// **'Все действия на этом телефоне'**
  String get auditSub;

  /// No description provided for @auditSearch.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник, товар, номер чека'**
  String get auditSearch;

  /// No description provided for @auditKind.
  ///
  /// In ru, this message translates to:
  /// **'Действие'**
  String get auditKind;

  /// No description provided for @auditWhat.
  ///
  /// In ru, this message translates to:
  /// **'Что сделано'**
  String get auditWhat;

  /// No description provided for @auditSale.
  ///
  /// In ru, this message translates to:
  /// **'Продажа'**
  String get auditSale;

  /// No description provided for @auditCart.
  ///
  /// In ru, this message translates to:
  /// **'В чек'**
  String get auditCart;

  /// No description provided for @auditReturn.
  ///
  /// In ru, this message translates to:
  /// **'Возврат'**
  String get auditReturn;

  /// No description provided for @auditPrice.
  ///
  /// In ru, this message translates to:
  /// **'Цены и остаток'**
  String get auditPrice;

  /// No description provided for @auditProduct.
  ///
  /// In ru, this message translates to:
  /// **'Товары'**
  String get auditProduct;

  /// No description provided for @auditSettings.
  ///
  /// In ru, this message translates to:
  /// **'Настройки'**
  String get auditSettings;

  /// No description provided for @auditLogin.
  ///
  /// In ru, this message translates to:
  /// **'Вход и выход'**
  String get auditLogin;

  /// No description provided for @auditOpen.
  ///
  /// In ru, this message translates to:
  /// **'Открыл экран'**
  String get auditOpen;

  /// No description provided for @teachCamera.
  ///
  /// In ru, this message translates to:
  /// **'Научить умную камеру: 3–5 фото + штрихкод'**
  String get teachCamera;

  /// No description provided for @teachRight.
  ///
  /// In ru, this message translates to:
  /// **'1 из 3 · товар справа'**
  String get teachRight;

  /// No description provided for @teachLeft.
  ///
  /// In ru, this message translates to:
  /// **'2 из 3 · товар слева'**
  String get teachLeft;

  /// No description provided for @teachTop.
  ///
  /// In ru, this message translates to:
  /// **'3 из 3 · товар сверху'**
  String get teachTop;

  /// No description provided for @teachHint.
  ///
  /// In ru, this message translates to:
  /// **'Товар целиком в рамке, на светлом фоне'**
  String get teachHint;

  /// No description provided for @teachDone.
  ///
  /// In ru, this message translates to:
  /// **'Камера обучена — при продаже найдёт этот товар точно'**
  String get teachDone;

  /// No description provided for @teachShots.
  ///
  /// In ru, this message translates to:
  /// **'Для умной камеры: {n} фото'**
  String teachShots(int n);

  /// No description provided for @scanShoot.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать'**
  String get scanShoot;

  /// No description provided for @scanBusy.
  ///
  /// In ru, this message translates to:
  /// **'Сканирую…'**
  String get scanBusy;

  /// No description provided for @scanNext.
  ///
  /// In ru, this message translates to:
  /// **'Следующий товар — снова «Сканировать»'**
  String get scanNext;

  /// No description provided for @scanChecking.
  ///
  /// In ru, this message translates to:
  /// **'Сверяю с обученными товарами…'**
  String get scanChecking;

  /// No description provided for @scanTook.
  ///
  /// In ru, this message translates to:
  /// **'за {sec} с'**
  String scanTook(String sec);

  /// No description provided for @teachPhotoOf.
  ///
  /// In ru, this message translates to:
  /// **'Фото {a} из {b}'**
  String teachPhotoOf(int a, int b);

  /// No description provided for @teachAngleRight.
  ///
  /// In ru, this message translates to:
  /// **'товар справа'**
  String get teachAngleRight;

  /// No description provided for @teachAngleLeft.
  ///
  /// In ru, this message translates to:
  /// **'товар слева'**
  String get teachAngleLeft;

  /// No description provided for @teachAngleTop.
  ///
  /// In ru, this message translates to:
  /// **'товар сверху'**
  String get teachAngleTop;

  /// No description provided for @teachAngleFront.
  ///
  /// In ru, this message translates to:
  /// **'этикетка спереди'**
  String get teachAngleFront;

  /// No description provided for @teachAngleBack.
  ///
  /// In ru, this message translates to:
  /// **'товар сзади'**
  String get teachAngleBack;

  /// No description provided for @teachCanFinish.
  ///
  /// In ru, this message translates to:
  /// **'Можно нажать «Готово» или снять ещё ракурс'**
  String get teachCanFinish;

  /// No description provided for @teachRetake.
  ///
  /// In ru, this message translates to:
  /// **'Переснять'**
  String get teachRetake;

  /// No description provided for @weighAim.
  ///
  /// In ru, this message translates to:
  /// **'Положите товар на весы, наведите на табло и нажмите «Сканировать»'**
  String get weighAim;

  /// No description provided for @weighAimDisplay.
  ///
  /// In ru, this message translates to:
  /// **'Табло весов не видно — наведите камеру на окно веса, выключите фонарик и нажмите «Сканировать»'**
  String get weighAimDisplay;

  /// No description provided for @aiErrNoNet.
  ///
  /// In ru, this message translates to:
  /// **'Нет интернета — проверьте связь и нажмите «Сканировать» ещё раз'**
  String get aiErrNoNet;

  /// No description provided for @aiErrSlow.
  ///
  /// In ru, this message translates to:
  /// **'ИИ не ответил вовремя (медленная связь) — попробуйте ещё раз'**
  String get aiErrSlow;

  /// No description provided for @aiErrLimit.
  ///
  /// In ru, this message translates to:
  /// **'Кончился бесплатный лимит запросов ИИ — попробуйте через минуту'**
  String get aiErrLimit;

  /// No description provided for @aiErrBusy.
  ///
  /// In ru, this message translates to:
  /// **'ИИ сейчас перегружен — попробуйте через минуту'**
  String get aiErrBusy;

  /// No description provided for @aiErrOther.
  ///
  /// In ru, this message translates to:
  /// **'ИИ не смог распознать снимок'**
  String get aiErrOther;

  /// No description provided for @addAgain.
  ///
  /// In ru, this message translates to:
  /// **'«{name}» уже в чеке. Добавить ещё?'**
  String addAgain(String name);

  /// No description provided for @yesAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить'**
  String get yesAdd;

  /// No description provided for @shelfAddAsk.
  ///
  /// In ru, this message translates to:
  /// **'Снимок полки — это товар, который уже стоит на полке. Прибавить эти количества к остатку как поставку?'**
  String get shelfAddAsk;

  /// No description provided for @isItProduct.
  ///
  /// In ru, this message translates to:
  /// **'Это «{name}»?'**
  String isItProduct(String name);

  /// No description provided for @notFoundOffline.
  ///
  /// In ru, this message translates to:
  /// **'Код {code} не найден на телефоне, а сервер не отвечает. Проверьте связь — товар может быть уже заведён на ПК, не создавайте второй.'**
  String notFoundOffline(String code);

  /// No description provided for @scaleLabelsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Этикетки весов'**
  String get scaleLabelsTitle;

  /// No description provided for @scaleLabelsHint.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод этикетки весов начинается с префикса (20–29). Укажите, какие префиксы несут СУММУ, а какие — ВЕС. Для всех телефонов компании.'**
  String get scaleLabelsHint;

  /// No description provided for @scaleAmountPrefixes.
  ///
  /// In ru, this message translates to:
  /// **'Префиксы «сумма»'**
  String get scaleAmountPrefixes;

  /// No description provided for @scaleWeightPrefixes.
  ///
  /// In ru, this message translates to:
  /// **'Префиксы «вес»'**
  String get scaleWeightPrefixes;

  /// No description provided for @cameraShotFailed.
  ///
  /// In ru, this message translates to:
  /// **'Камера не сделала снимок — нажмите «Сканировать» ещё раз'**
  String get cameraShotFailed;

  /// No description provided for @saved.
  ///
  /// In ru, this message translates to:
  /// **'Сохранено'**
  String get saved;

  /// No description provided for @exactMatch.
  ///
  /// In ru, this message translates to:
  /// **'точно'**
  String get exactMatch;

  /// No description provided for @noAccess.
  ///
  /// In ru, this message translates to:
  /// **'Нет доступа'**
  String get noAccess;

  /// No description provided for @noAccessHint.
  ///
  /// In ru, this message translates to:
  /// **'Этот раздел или действие закрыты для вашей учётной записи. Доступ включает владелец: NurCRM → Сотрудники → доступы.'**
  String get noAccessHint;

  /// No description provided for @clientOptional.
  ///
  /// In ru, this message translates to:
  /// **'Клиент — для бонусов и истории покупок'**
  String get clientOptional;

  /// No description provided for @bonusRedeem.
  ///
  /// In ru, this message translates to:
  /// **'Списать бонусами'**
  String get bonusRedeem;

  /// No description provided for @bonusNone.
  ///
  /// In ru, this message translates to:
  /// **'Не списывать'**
  String get bonusNone;

  /// No description provided for @bonusAll.
  ///
  /// In ru, this message translates to:
  /// **'Максимум · {sum}'**
  String bonusAll(String sum);

  /// No description provided for @bonusEarn.
  ///
  /// In ru, this message translates to:
  /// **'Начислится бонусов: {sum}'**
  String bonusEarn(String sum);

  /// No description provided for @bonusPaid.
  ///
  /// In ru, this message translates to:
  /// **'Бонусами: −{sum} сом'**
  String bonusPaid(String sum);

  /// No description provided for @removeClient.
  ///
  /// In ru, this message translates to:
  /// **'Убрать клиента'**
  String get removeClient;

  /// No description provided for @discountRemove.
  ///
  /// In ru, this message translates to:
  /// **'Убрать скидку'**
  String get discountRemove;

  /// No description provided for @addedToCheck.
  ///
  /// In ru, this message translates to:
  /// **'Добавлено в чек'**
  String get addedToCheck;

  /// No description provided for @payment.
  ///
  /// In ru, this message translates to:
  /// **'Оплата'**
  String get payment;

  /// No description provided for @toPayPositions.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{К оплате · {n} позиция} few{К оплате · {n} позиции} many{К оплате · {n} позиций} other{К оплате · {n} позиции}}'**
  String toPayPositions(int n);

  /// No description provided for @payMethod.
  ///
  /// In ru, this message translates to:
  /// **'Способ оплаты'**
  String get payMethod;

  /// No description provided for @cash.
  ///
  /// In ru, this message translates to:
  /// **'Наличные'**
  String get cash;

  /// No description provided for @card.
  ///
  /// In ru, this message translates to:
  /// **'Карта'**
  String get card;

  /// No description provided for @debt.
  ///
  /// In ru, this message translates to:
  /// **'В долг'**
  String get debt;

  /// No description provided for @mixed.
  ///
  /// In ru, this message translates to:
  /// **'Смешанная'**
  String get mixed;

  /// No description provided for @client.
  ///
  /// In ru, this message translates to:
  /// **'Клиент'**
  String get client;

  /// No description provided for @received.
  ///
  /// In ru, this message translates to:
  /// **'Получено'**
  String get received;

  /// No description provided for @receivedNowDebt.
  ///
  /// In ru, this message translates to:
  /// **'Получено сейчас (0 — весь долг)'**
  String get receivedNowDebt;

  /// No description provided for @exact.
  ///
  /// In ru, this message translates to:
  /// **'Без сдачи'**
  String get exact;

  /// No description provided for @change.
  ///
  /// In ru, this message translates to:
  /// **'Сдача'**
  String get change;

  /// No description provided for @notEnough.
  ///
  /// In ru, this message translates to:
  /// **'Не хватает {sum} сом'**
  String notEnough(String sum);

  /// No description provided for @receiptToCustomer.
  ///
  /// In ru, this message translates to:
  /// **'Чек покупателю'**
  String get receiptToCustomer;

  /// No description provided for @notNeeded.
  ///
  /// In ru, this message translates to:
  /// **'Не нужен'**
  String get notNeeded;

  /// No description provided for @doPay.
  ///
  /// In ru, this message translates to:
  /// **'Провести оплату'**
  String get doPay;

  /// No description provided for @check.
  ///
  /// In ru, this message translates to:
  /// **'Чек'**
  String get check;

  /// No description provided for @total.
  ///
  /// In ru, this message translates to:
  /// **'Итого'**
  String get total;

  /// No description provided for @paidOk.
  ///
  /// In ru, this message translates to:
  /// **'Оплата проведена'**
  String get paidOk;

  /// No description provided for @savedOffline.
  ///
  /// In ru, this message translates to:
  /// **'Чек сохранён на телефоне'**
  String get savedOffline;

  /// No description provided for @savedOfflineHint.
  ///
  /// In ru, this message translates to:
  /// **'Чек сохранён на телефоне. Он уйдёт на сервер, когда появится связь: сразу, если приложение открыто, в фоне примерно через 15 минут или при следующем открытии. Второй раз не проведётся.'**
  String get savedOfflineHint;

  /// No description provided for @receiptQr.
  ///
  /// In ru, this message translates to:
  /// **'QR-код'**
  String get receiptQr;

  /// No description provided for @showQr.
  ///
  /// In ru, this message translates to:
  /// **'Показать QR покупателю'**
  String get showQr;

  /// No description provided for @qrPointCamera.
  ///
  /// In ru, this message translates to:
  /// **'Покупатель наводит камеру телефона'**
  String get qrPointCamera;

  /// No description provided for @qrDownloadHint.
  ///
  /// In ru, this message translates to:
  /// **'Покупатель увидит красивый чек в браузере: можно сохранить PDF или картинку'**
  String get qrDownloadHint;

  /// No description provided for @qrTextHint.
  ///
  /// In ru, this message translates to:
  /// **'Ссылка на красивый чек пока недоступна. Проверьте связь и нажмите «Повторить» — или отправьте PDF кнопкой ниже.'**
  String get qrTextHint;

  /// No description provided for @qrOfflineHint.
  ///
  /// In ru, this message translates to:
  /// **'Чек ещё не отправлен на сервер. QR-код появится после синхронизации — откройте чек в «Чеках», когда появится связь.'**
  String get qrOfflineHint;

  /// No description provided for @openReceiptLink.
  ///
  /// In ru, this message translates to:
  /// **'Открыть чек'**
  String get openReceiptLink;

  /// No description provided for @shareReceiptLink.
  ///
  /// In ru, this message translates to:
  /// **'Поделиться ссылкой'**
  String get shareReceiptLink;

  /// No description provided for @shareReceiptText.
  ///
  /// In ru, this message translates to:
  /// **'Ваш чек №{number}'**
  String shareReceiptText(String number);

  /// No description provided for @cashInOut.
  ///
  /// In ru, this message translates to:
  /// **'Внесение / изъятие'**
  String get cashInOut;

  /// No description provided for @cashIn.
  ///
  /// In ru, this message translates to:
  /// **'Внесение'**
  String get cashIn;

  /// No description provided for @cashOut.
  ///
  /// In ru, this message translates to:
  /// **'Изъятие'**
  String get cashOut;

  /// No description provided for @amount.
  ///
  /// In ru, this message translates to:
  /// **'Сумма'**
  String get amount;

  /// No description provided for @reason.
  ///
  /// In ru, this message translates to:
  /// **'Причина'**
  String get reason;

  /// No description provided for @reasonChange.
  ///
  /// In ru, this message translates to:
  /// **'Размен'**
  String get reasonChange;

  /// No description provided for @reasonCollection.
  ///
  /// In ru, this message translates to:
  /// **'Инкассация'**
  String get reasonCollection;

  /// No description provided for @reasonExpense.
  ///
  /// In ru, this message translates to:
  /// **'Расходы'**
  String get reasonExpense;

  /// No description provided for @reasonOther.
  ///
  /// In ru, this message translates to:
  /// **'Другое'**
  String get reasonOther;

  /// No description provided for @cashOpDone.
  ///
  /// In ru, this message translates to:
  /// **'Записано в смену'**
  String get cashOpDone;

  /// No description provided for @debts.
  ///
  /// In ru, this message translates to:
  /// **'Долги клиентов'**
  String get debts;

  /// No description provided for @debtorsTotal.
  ///
  /// In ru, this message translates to:
  /// **'Всего долгов'**
  String get debtorsTotal;

  /// No description provided for @payDebt.
  ///
  /// In ru, this message translates to:
  /// **'Принять оплату долга'**
  String get payDebt;

  /// No description provided for @payDebtDone.
  ///
  /// In ru, this message translates to:
  /// **'Оплата долга проведена'**
  String get payDebtDone;

  /// No description provided for @noDebts.
  ///
  /// In ru, this message translates to:
  /// **'Должников нет'**
  String get noDebts;

  /// No description provided for @heldChecks.
  ///
  /// In ru, this message translates to:
  /// **'Отложенные чеки'**
  String get heldChecks;

  /// No description provided for @holdCheck.
  ///
  /// In ru, this message translates to:
  /// **'Отложить чек'**
  String get holdCheck;

  /// No description provided for @holdNote.
  ///
  /// In ru, this message translates to:
  /// **'Для кого или заметка'**
  String get holdNote;

  /// No description provided for @heldEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Отложенных чеков нет'**
  String get heldEmpty;

  /// No description provided for @restoreCheck.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть в чек'**
  String get restoreCheck;

  /// No description provided for @delete.
  ///
  /// In ru, this message translates to:
  /// **'Удалить'**
  String get delete;

  /// No description provided for @checkBusy.
  ///
  /// In ru, this message translates to:
  /// **'В чеке уже есть товары — сначала отложите или оплатите его'**
  String get checkBusy;

  /// No description provided for @returnTitle.
  ///
  /// In ru, this message translates to:
  /// **'Возврат по чеку'**
  String get returnTitle;

  /// No description provided for @returnAll.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть весь чек'**
  String get returnAll;

  /// No description provided for @returnSelected.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть выбранное'**
  String get returnSelected;

  /// No description provided for @returnDone.
  ///
  /// In ru, this message translates to:
  /// **'Возврат проведён'**
  String get returnDone;

  /// No description provided for @returnToCustomer.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть покупателю'**
  String get returnToCustomer;

  /// No description provided for @showReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Посмотреть чек'**
  String get showReceipt;

  /// No description provided for @sendPdf.
  ///
  /// In ru, this message translates to:
  /// **'Отправить PDF'**
  String get sendPdf;

  /// No description provided for @sendReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Отправить чек'**
  String get sendReceipt;

  /// No description provided for @newClient.
  ///
  /// In ru, this message translates to:
  /// **'Новый клиент'**
  String get newClient;

  /// No description provided for @clientName.
  ///
  /// In ru, this message translates to:
  /// **'Имя'**
  String get clientName;

  /// No description provided for @phone.
  ///
  /// In ru, this message translates to:
  /// **'Телефон'**
  String get phone;

  /// No description provided for @clientSearch.
  ///
  /// In ru, this message translates to:
  /// **'Имя или телефон'**
  String get clientSearch;

  /// No description provided for @myChecks.
  ///
  /// In ru, this message translates to:
  /// **'Мои чеки'**
  String get myChecks;

  /// No description provided for @thisShift.
  ///
  /// In ru, this message translates to:
  /// **'Эта смена'**
  String get thisShift;

  /// No description provided for @unsentN.
  ///
  /// In ru, this message translates to:
  /// **'Не отправленные · {n}'**
  String unsentN(int n);

  /// No description provided for @checkSearch.
  ///
  /// In ru, this message translates to:
  /// **'Номер чека или товар'**
  String get checkSearch;

  /// No description provided for @noChecks.
  ///
  /// In ru, this message translates to:
  /// **'Чеков пока нет'**
  String get noChecks;

  /// No description provided for @checkNotSent.
  ///
  /// In ru, this message translates to:
  /// **'Чек не отправлен'**
  String get checkNotSent;

  /// No description provided for @notAccepted.
  ///
  /// In ru, this message translates to:
  /// **'не принят'**
  String get notAccepted;

  /// No description provided for @waitsForNetwork.
  ///
  /// In ru, this message translates to:
  /// **'ждёт связи'**
  String get waitsForNetwork;

  /// No description provided for @returned.
  ///
  /// In ru, this message translates to:
  /// **'возврат'**
  String get returned;

  /// No description provided for @offlineCheckHint.
  ///
  /// In ru, this message translates to:
  /// **'Чек сохранён и ждёт отправки: уйдёт при связи (приложение открыто — сразу, закрыто — в фоне или при следующем открытии)'**
  String get offlineCheckHint;

  /// No description provided for @sendToCustomer.
  ///
  /// In ru, this message translates to:
  /// **'Отправить покупателю'**
  String get sendToCustomer;

  /// No description provided for @sendAgain.
  ///
  /// In ru, this message translates to:
  /// **'Отправить ещё раз'**
  String get sendAgain;

  /// No description provided for @returnByAdmin.
  ///
  /// In ru, this message translates to:
  /// **'Возврат — с разрешения администратора'**
  String get returnByAdmin;

  /// No description provided for @receiveByScanner.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка сканером'**
  String get receiveByScanner;

  /// No description provided for @audit.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия'**
  String get audit;

  /// No description provided for @findProduct.
  ///
  /// In ru, this message translates to:
  /// **'Найти товар'**
  String get findProduct;

  /// No description provided for @pricesByAdmin.
  ///
  /// In ru, this message translates to:
  /// **'Цены и новые товары меняет администратор'**
  String get pricesByAdmin;

  /// No description provided for @receiveNoSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Без поставщика и без цен'**
  String get receiveNoSupplier;

  /// No description provided for @scanProduct.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать товар'**
  String get scanProduct;

  /// No description provided for @eachScanPlusOne.
  ///
  /// In ru, this message translates to:
  /// **'Каждый скан — +1 штука'**
  String get eachScanPlusOne;

  /// No description provided for @accepted.
  ///
  /// In ru, this message translates to:
  /// **'Принято'**
  String get accepted;

  /// No description provided for @goodsPieces.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} товар · {qty} шт} few{{n} товара · {qty} шт} many{{n} товаров · {qty} шт} other{{n} товара · {qty} шт}}'**
  String goodsPieces(int n, String qty);

  /// No description provided for @wasPieces.
  ///
  /// In ru, this message translates to:
  /// **'было {qty}'**
  String wasPieces(String qty);

  /// No description provided for @unknownBarcode.
  ///
  /// In ru, this message translates to:
  /// **'Неизвестный штрихкод'**
  String get unknownBarcode;

  /// No description provided for @unknownBarcodeHint.
  ///
  /// In ru, this message translates to:
  /// **'{code} · нет в вашем каталоге (проверено на сервере) и в справочнике NurCRM. Заведите товар — код никуда не отправляется'**
  String unknownBarcodeHint(String code);

  /// No description provided for @postpone.
  ///
  /// In ru, this message translates to:
  /// **'Отложить'**
  String get postpone;

  /// No description provided for @postPieces.
  ///
  /// In ru, this message translates to:
  /// **'Провести · {qty} шт'**
  String postPieces(String qty);

  /// No description provided for @receivedOk.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка проведена.'**
  String get receivedOk;

  /// No description provided for @receivedQueued.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка сохранена — уйдёт при связи.'**
  String get receivedQueued;

  /// No description provided for @allStock.
  ///
  /// In ru, this message translates to:
  /// **'Весь склад'**
  String get allStock;

  /// No description provided for @chooseWhatToCount.
  ///
  /// In ru, this message translates to:
  /// **'Что пересчитать'**
  String get chooseWhatToCount;

  /// No description provided for @checkedOf.
  ///
  /// In ru, this message translates to:
  /// **'Проверено {a} из {b}'**
  String checkedOf(int a, int b);

  /// No description provided for @notChecked.
  ///
  /// In ru, this message translates to:
  /// **'Не проверены'**
  String get notChecked;

  /// No description provided for @differences.
  ///
  /// In ru, this message translates to:
  /// **'Расхождения'**
  String get differences;

  /// No description provided for @byProgram.
  ///
  /// In ru, this message translates to:
  /// **'по программе {qty} {unit}'**
  String byProgram(String qty, String unit);

  /// No description provided for @matches.
  ///
  /// In ru, this message translates to:
  /// **'совпало'**
  String get matches;

  /// No description provided for @shortBy.
  ///
  /// In ru, this message translates to:
  /// **'не хватает {qty}'**
  String shortBy(String qty);

  /// No description provided for @extraBy.
  ///
  /// In ru, this message translates to:
  /// **'лишние {qty}'**
  String extraBy(String qty);

  /// No description provided for @auditAdminApplies.
  ///
  /// In ru, this message translates to:
  /// **'Остатки поменяет администратор после проверки'**
  String get auditAdminApplies;

  /// No description provided for @sendToAdmin.
  ///
  /// In ru, this message translates to:
  /// **'Отправить администратору'**
  String get sendToAdmin;

  /// No description provided for @auditSent.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия отправлена администратору.'**
  String get auditSent;

  /// No description provided for @auditQueued.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия сохранена — уйдёт при связи.'**
  String get auditQueued;

  /// No description provided for @sinceChecks.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{с {time} · {n} чек} few{с {time} · {n} чека} many{с {time} · {n} чеков} other{с {time} · {n} чека}}'**
  String sinceChecks(String time, int n);

  /// No description provided for @revenue.
  ///
  /// In ru, this message translates to:
  /// **'Выручка'**
  String get revenue;

  /// No description provided for @shouldBeInDrawer.
  ///
  /// In ru, this message translates to:
  /// **'Должно быть в кассе'**
  String get shouldBeInDrawer;

  /// No description provided for @recountCash.
  ///
  /// In ru, this message translates to:
  /// **'Пересчитайте наличные'**
  String get recountCash;

  /// No description provided for @howMuchInDrawer.
  ///
  /// In ru, this message translates to:
  /// **'Сколько денег в кассе'**
  String get howMuchInDrawer;

  /// No description provided for @cashDiff.
  ///
  /// In ru, this message translates to:
  /// **'Разница с программой: {sum} сом'**
  String cashDiff(String sum);

  /// No description provided for @cashDiffHint.
  ///
  /// In ru, this message translates to:
  /// **'Если сумма не сходится, администратор увидит разницу в отчёте'**
  String get cashDiffHint;

  /// No description provided for @closeShiftPending.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{Сначала должен уйти на сервер {n} чек — нужна связь.} few{Сначала должны уйти на сервер {n} чека — нужна связь.} many{Сначала должны уйти на сервер {n} чеков — нужна связь.} other{Сначала должны уйти на сервер {n} чека — нужна связь.}}'**
  String closeShiftPending(int n);

  /// No description provided for @shiftClosedOk.
  ///
  /// In ru, this message translates to:
  /// **'Смена закрыта'**
  String get shiftClosedOk;

  /// No description provided for @receiptPrinter.
  ///
  /// In ru, this message translates to:
  /// **'Принтер чеков'**
  String get receiptPrinter;

  /// No description provided for @prnSub.
  ///
  /// In ru, this message translates to:
  /// **'Bluetooth, Wi-Fi/LAN или USB · 58/80 мм'**
  String get prnSub;

  /// No description provided for @prnNotSet.
  ///
  /// In ru, this message translates to:
  /// **'Не настроен'**
  String get prnNotSet;

  /// No description provided for @prnConnection.
  ///
  /// In ru, this message translates to:
  /// **'Подключение'**
  String get prnConnection;

  /// No description provided for @prnOff.
  ///
  /// In ru, this message translates to:
  /// **'Нет'**
  String get prnOff;

  /// No description provided for @prnNetwork.
  ///
  /// In ru, this message translates to:
  /// **'Сеть (Wi-Fi/LAN)'**
  String get prnNetwork;

  /// No description provided for @prnUsb.
  ///
  /// In ru, this message translates to:
  /// **'USB (OTG)'**
  String get prnUsb;

  /// No description provided for @prnSearch.
  ///
  /// In ru, this message translates to:
  /// **'Найти принтеры'**
  String get prnSearch;

  /// No description provided for @prnSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу…'**
  String get prnSearching;

  /// No description provided for @prnNothingFound.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Принтер включён и рядом?'**
  String get prnNothingFound;

  /// No description provided for @prnPairHint.
  ///
  /// In ru, this message translates to:
  /// **'Принтера нет в списке? Включите его и нажмите «Найти» — или сопрягите в настройках Bluetooth телефона (PIN обычно 0000 или 1234).'**
  String get prnPairHint;

  /// No description provided for @prnUsbHint.
  ///
  /// In ru, this message translates to:
  /// **'Подключите принтер кабелем OTG и включите его. Android спросит разрешение — нажмите «Разрешить».'**
  String get prnUsbHint;

  /// No description provided for @prnBtSettings.
  ///
  /// In ru, this message translates to:
  /// **'Настройки Bluetooth'**
  String get prnBtSettings;

  /// No description provided for @prnPaired.
  ///
  /// In ru, this message translates to:
  /// **'сопряжён'**
  String get prnPaired;

  /// No description provided for @prnNotPaired.
  ///
  /// In ru, this message translates to:
  /// **'рядом, не сопряжён'**
  String get prnNotPaired;

  /// No description provided for @prnIp.
  ///
  /// In ru, this message translates to:
  /// **'IP-адрес принтера'**
  String get prnIp;

  /// No description provided for @prnPort.
  ///
  /// In ru, this message translates to:
  /// **'Порт'**
  String get prnPort;

  /// No description provided for @prnPaper.
  ///
  /// In ru, this message translates to:
  /// **'Ширина ленты'**
  String get prnPaper;

  /// No description provided for @prnPaperMm.
  ///
  /// In ru, this message translates to:
  /// **'{a} мм · {b} знаков'**
  String prnPaperMm(int a, int b);

  /// No description provided for @prnCodepage.
  ///
  /// In ru, this message translates to:
  /// **'Кодировка кириллицы'**
  String get prnCodepage;

  /// No description provided for @prnCodeTable.
  ///
  /// In ru, this message translates to:
  /// **'Таблица ESC t'**
  String get prnCodeTable;

  /// No description provided for @prnCodepageHint.
  ///
  /// In ru, this message translates to:
  /// **'Вместо русских букв иероглифы или «?» — смените кодировку или номер таблицы (CP866 — 17, у некоторых 6 или 7; CP1251 — 46, у некоторых 73) и проверьте ещё раз.'**
  String get prnCodepageHint;

  /// No description provided for @prnAuto.
  ///
  /// In ru, this message translates to:
  /// **'Печатать чек сразу после оплаты'**
  String get prnAuto;

  /// No description provided for @prnTest.
  ///
  /// In ru, this message translates to:
  /// **'Проверить печать'**
  String get prnTest;

  /// No description provided for @prnTestSent.
  ///
  /// In ru, this message translates to:
  /// **'Пробная страница отправлена на принтер'**
  String get prnTestSent;

  /// No description provided for @prnTestHint.
  ///
  /// In ru, this message translates to:
  /// **'Посмотрите пробную страницу: строка цифр должна занять всю ширину, русские буквы — читаться.'**
  String get prnTestHint;

  /// No description provided for @prnPrint.
  ///
  /// In ru, this message translates to:
  /// **'Печать чека'**
  String get prnPrint;

  /// No description provided for @prnSent.
  ///
  /// In ru, this message translates to:
  /// **'Чек отправлен на принтер'**
  String get prnSent;

  /// No description provided for @prnErrNotConfigured.
  ///
  /// In ru, this message translates to:
  /// **'Принтер не настроен: Профиль → Принтер чеков.'**
  String get prnErrNotConfigured;

  /// No description provided for @prnErrUnsupported.
  ///
  /// In ru, this message translates to:
  /// **'На этом устройстве такой способ печати недоступен.'**
  String get prnErrUnsupported;

  /// No description provided for @prnErrBtOff.
  ///
  /// In ru, this message translates to:
  /// **'Bluetooth выключен — включите его и повторите.'**
  String get prnErrBtOff;

  /// No description provided for @prnErrPermission.
  ///
  /// In ru, this message translates to:
  /// **'Нет разрешения «Устройства поблизости» (Bluetooth). Разрешите в окне Android или в настройках приложения.'**
  String get prnErrPermission;

  /// No description provided for @prnErrNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Принтер не найден — проверьте, что он включён, и выберите его заново.'**
  String get prnErrNotFound;

  /// No description provided for @prnErrBleOnly.
  ///
  /// In ru, this message translates to:
  /// **'Этот принтер работает только через BLE — нужен принтер с обычным Bluetooth (SPP).'**
  String get prnErrBleOnly;

  /// No description provided for @prnErrTimeout.
  ///
  /// In ru, this message translates to:
  /// **'Принтер не отвечает. Он включён, рядом, есть бумага? Повторите.'**
  String get prnErrTimeout;

  /// No description provided for @prnErrRefused.
  ///
  /// In ru, this message translates to:
  /// **'Принтер в сети не принимает печать — проверьте IP-адрес и порт (обычно 9100).'**
  String get prnErrRefused;

  /// No description provided for @prnErrUsbDenied.
  ///
  /// In ru, this message translates to:
  /// **'Нет доступа к USB-принтеру — нажмите «Разрешить» в окне Android.'**
  String get prnErrUsbDenied;

  /// No description provided for @prnErrUsbNotFound.
  ///
  /// In ru, this message translates to:
  /// **'USB-принтер не найден — проверьте кабель OTG и питание принтера.'**
  String get prnErrUsbNotFound;

  /// No description provided for @prnErrIo.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка печати: {text}'**
  String prnErrIo(String text);

  /// No description provided for @kgUnit.
  ///
  /// In ru, this message translates to:
  /// **'кг'**
  String get kgUnit;

  /// No description provided for @weighShort.
  ///
  /// In ru, this message translates to:
  /// **'Весы'**
  String get weighShort;

  /// No description provided for @weighTitle.
  ///
  /// In ru, this message translates to:
  /// **'Весовой товар'**
  String get weighTitle;

  /// No description provided for @weighHint.
  ///
  /// In ru, this message translates to:
  /// **'Положите товар на весы. Наведите камеру, чтобы были видны товар и табло весов.'**
  String get weighHint;

  /// No description provided for @weighReading.
  ///
  /// In ru, this message translates to:
  /// **'Узнаю товар и читаю табло весов…'**
  String get weighReading;

  /// No description provided for @weighWaiting.
  ///
  /// In ru, this message translates to:
  /// **'Жду, пока вес установится…'**
  String get weighWaiting;

  /// No description provided for @weighZero.
  ///
  /// In ru, this message translates to:
  /// **'На весах 0 — положите товар.'**
  String get weighZero;

  /// No description provided for @weighNoDisplay.
  ///
  /// In ru, this message translates to:
  /// **'Табло весов не видно — наведите камеру на цифры веса.'**
  String get weighNoDisplay;

  /// No description provided for @weighNoAi.
  ///
  /// In ru, this message translates to:
  /// **'Умная камера недоступна (нет связи или ключа ИИ) — выберите товар и введите вес вручную.'**
  String get weighNoAi;

  /// No description provided for @weighConfirm.
  ///
  /// In ru, this message translates to:
  /// **'Проверьте товар и вес'**
  String get weighConfirm;

  /// No description provided for @weighRead.
  ///
  /// In ru, this message translates to:
  /// **'Камера прочитала: {name} · {kg} кг'**
  String weighRead(String name, String kg);

  /// No description provided for @weighLine.
  ///
  /// In ru, this message translates to:
  /// **'{name} {kg} кг × {price} = {sum} сом'**
  String weighLine(String name, String kg, String price, String sum);

  /// No description provided for @weighTooHeavy.
  ///
  /// In ru, this message translates to:
  /// **'Вес {kg} кг — больше 50 кг. Точно добавить?'**
  String weighTooHeavy(String kg);

  /// No description provided for @weighNotStable.
  ///
  /// In ru, this message translates to:
  /// **'Вес не установился — проверьте показание.'**
  String get weighNotStable;

  /// No description provided for @weighEditKg.
  ///
  /// In ru, this message translates to:
  /// **'Изменить вес'**
  String get weighEditKg;

  /// No description provided for @weighOther.
  ///
  /// In ru, this message translates to:
  /// **'Другой товар — выбрать из списка'**
  String get weighOther;

  /// No description provided for @linkWithKassa.
  ///
  /// In ru, this message translates to:
  /// **'Связь с кассой'**
  String get linkWithKassa;

  /// No description provided for @linkWithKassaSub.
  ///
  /// In ru, this message translates to:
  /// **'По Wi-Fi магазина — в следующем обновлении'**
  String get linkWithKassaSub;

  /// No description provided for @language.
  ///
  /// In ru, this message translates to:
  /// **'Язык'**
  String get language;

  /// No description provided for @darkTheme.
  ///
  /// In ru, this message translates to:
  /// **'Тёмная тема'**
  String get darkTheme;

  /// No description provided for @offlineMode.
  ///
  /// In ru, this message translates to:
  /// **'Работа без интернета'**
  String get offlineMode;

  /// No description provided for @waitingToSend.
  ///
  /// In ru, this message translates to:
  /// **'Ждут отправки: {n}'**
  String waitingToSend(int n);

  /// No description provided for @logout.
  ///
  /// In ru, this message translates to:
  /// **'Выйти из аккаунта'**
  String get logout;

  /// No description provided for @logoutPending.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{На телефоне {n} неотправленная запись. После выхода она останется и уйдёт при следующем входе этого же аккаунта. Выйти?} few{На телефоне {n} неотправленные записи. После выхода они останутся и уйдут при следующем входе этого же аккаунта. Выйти?} many{На телефоне {n} неотправленных записей. После выхода они останутся и уйдут при следующем входе этого же аккаунта. Выйти?} other{На телефоне {n} неотправленные записи. После выхода они останутся и уйдут при следующем входе этого же аккаунта. Выйти?}}'**
  String logoutPending(int n);

  /// No description provided for @sync.
  ///
  /// In ru, this message translates to:
  /// **'Синхронизация'**
  String get sync;

  /// No description provided for @catalogUpdated.
  ///
  /// In ru, this message translates to:
  /// **'Каталог обновлён {time}'**
  String catalogUpdated(String time);

  /// No description provided for @nothingToSend.
  ///
  /// In ru, this message translates to:
  /// **'Всё отправлено'**
  String get nothingToSend;

  /// No description provided for @sent.
  ///
  /// In ru, this message translates to:
  /// **'отправлено'**
  String get sent;

  /// No description provided for @sendNow.
  ///
  /// In ru, this message translates to:
  /// **'Отправить сейчас'**
  String get sendNow;

  /// No description provided for @kindSale.
  ///
  /// In ru, this message translates to:
  /// **'Продажа'**
  String get kindSale;

  /// No description provided for @payInProgressScan.
  ///
  /// In ru, this message translates to:
  /// **'Идёт оплата — дождитесь ответа, потом отсканируйте товар'**
  String get payInProgressScan;

  /// No description provided for @updMobileWarn.
  ///
  /// In ru, this message translates to:
  /// **'Файл около {mb} МБ, вы не в Wi‑Fi — скачать?'**
  String updMobileWarn(String mb);

  /// No description provided for @returnedPartly.
  ///
  /// In ru, this message translates to:
  /// **'Возвращён частично'**
  String get returnedPartly;

  /// No description provided for @returnNetTotal.
  ///
  /// In ru, this message translates to:
  /// **'Итог чека после возвратов: {sum} сом'**
  String returnNetTotal(String sum);

  /// No description provided for @prevSaleMayPass.
  ///
  /// In ru, this message translates to:
  /// **'Прошлая оплата не закончилась — тот чек мог пройти. Проверьте раздел «Чеки», прежде чем платить заново.'**
  String get prevSaleMayPass;

  /// No description provided for @pdHasHistory.
  ///
  /// In ru, this message translates to:
  /// **'Товар нельзя удалить — по нему есть документы (продажи, приходы). Отправить его в архив? Из продажи он пропадёт, история останется.'**
  String get pdHasHistory;

  /// No description provided for @pdToArchive.
  ///
  /// In ru, this message translates to:
  /// **'В архив'**
  String get pdToArchive;

  /// No description provided for @pdArchived.
  ///
  /// In ru, this message translates to:
  /// **'Товар отправлен в архив'**
  String get pdArchived;

  /// No description provided for @pricesPartlyUnchecked.
  ///
  /// In ru, this message translates to:
  /// **'Цены не сверены с сервером по товарам: {n} — они могут быть устаревшими.'**
  String pricesPartlyUnchecked(int n);

  /// No description provided for @kindBonus.
  ///
  /// In ru, this message translates to:
  /// **'Бонусы клиента'**
  String get kindBonus;

  /// No description provided for @bonusQueued.
  ///
  /// In ru, this message translates to:
  /// **'Бонусы клиента не записались сразу — отправятся сами, когда появится связь'**
  String get bonusQueued;

  /// No description provided for @payReceivedHuge.
  ///
  /// In ru, this message translates to:
  /// **'Сдача {change} сом — верно? Проверьте сумму в поле «Получено».'**
  String payReceivedHuge(String change);

  /// No description provided for @apiSaleTooOld.
  ///
  /// In ru, this message translates to:
  /// **'Чек старше 7 суток: сервер не принимает его без подтверждения владельца. Не снимайте чек, сообщите владельцу.'**
  String get apiSaleTooOld;

  /// No description provided for @staleSalesBanner.
  ///
  /// In ru, this message translates to:
  /// **'В очереди чеков старше 5 суток: {n}. Через 7 суток сервер перестаёт принимать их без подтверждения владельца — подключите телефон к сети как можно скорее.'**
  String staleSalesBanner(int n);

  /// No description provided for @admin.
  ///
  /// In ru, this message translates to:
  /// **'Управление'**
  String get admin;

  /// No description provided for @adminSub.
  ///
  /// In ru, this message translates to:
  /// **'Цены, смены, заказы, клиенты'**
  String get adminSub;

  /// No description provided for @revenueToday.
  ///
  /// In ru, this message translates to:
  /// **'Выручка сегодня'**
  String get revenueToday;

  /// No description provided for @checksToday.
  ///
  /// In ru, this message translates to:
  /// **'Чеков сегодня'**
  String get checksToday;

  /// No description provided for @clientsOwe.
  ///
  /// In ru, this message translates to:
  /// **'Клиенты должны'**
  String get clientsOwe;

  /// No description provided for @productPrice.
  ///
  /// In ru, this message translates to:
  /// **'Товар — цена и остаток'**
  String get productPrice;

  /// No description provided for @shifts.
  ///
  /// In ru, this message translates to:
  /// **'Смены и отчёт'**
  String get shifts;

  /// No description provided for @siteOrders.
  ///
  /// In ru, this message translates to:
  /// **'Заказы с сайта'**
  String get siteOrders;

  /// No description provided for @clientsBonuses.
  ///
  /// In ru, this message translates to:
  /// **'Клиенты и бонусы'**
  String get clientsBonuses;

  /// No description provided for @supplierOrder.
  ///
  /// In ru, this message translates to:
  /// **'Заказ поставщику'**
  String get supplierOrder;

  /// No description provided for @deletedFromCheck.
  ///
  /// In ru, this message translates to:
  /// **'Удалено из чека'**
  String get deletedFromCheck;

  /// No description provided for @nameOrBarcode.
  ///
  /// In ru, this message translates to:
  /// **'Название или штрихкод'**
  String get nameOrBarcode;

  /// No description provided for @salePrice.
  ///
  /// In ru, this message translates to:
  /// **'Цена продажи'**
  String get salePrice;

  /// No description provided for @purchasePrice.
  ///
  /// In ru, this message translates to:
  /// **'Закупка'**
  String get purchasePrice;

  /// No description provided for @wholesalePrice.
  ///
  /// In ru, this message translates to:
  /// **'Оптовая цена'**
  String get wholesalePrice;

  /// No description provided for @onStockLabel.
  ///
  /// In ru, this message translates to:
  /// **'На складе'**
  String get onStockLabel;

  /// No description provided for @priceSaved.
  ///
  /// In ru, this message translates to:
  /// **'Цена сохранена.'**
  String get priceSaved;

  /// No description provided for @markup.
  ///
  /// In ru, this message translates to:
  /// **'Наценка {pct} %'**
  String markup(String pct);

  /// No description provided for @belowCost.
  ///
  /// In ru, this message translates to:
  /// **'Цена ниже закупки — продажа в убыток'**
  String get belowCost;

  /// No description provided for @shiftOpenNow.
  ///
  /// In ru, this message translates to:
  /// **'открыта'**
  String get shiftOpenNow;

  /// No description provided for @shiftClosedAt.
  ///
  /// In ru, this message translates to:
  /// **'закрыта {time}'**
  String shiftClosedAt(String time);

  /// No description provided for @cashierLabel.
  ///
  /// In ru, this message translates to:
  /// **'Кассир'**
  String get cashierLabel;

  /// No description provided for @orderNew.
  ///
  /// In ru, this message translates to:
  /// **'Новый'**
  String get orderNew;

  /// No description provided for @orderPicking.
  ///
  /// In ru, this message translates to:
  /// **'Собираем'**
  String get orderPicking;

  /// No description provided for @orderReady.
  ///
  /// In ru, this message translates to:
  /// **'Готов к выдаче'**
  String get orderReady;

  /// No description provided for @orderDone.
  ///
  /// In ru, this message translates to:
  /// **'Выдан'**
  String get orderDone;

  /// No description provided for @orderCanceled.
  ///
  /// In ru, this message translates to:
  /// **'Отменён'**
  String get orderCanceled;

  /// No description provided for @pickOrder.
  ///
  /// In ru, this message translates to:
  /// **'Собрать заказ'**
  String get pickOrder;

  /// No description provided for @pickScanHint.
  ///
  /// In ru, this message translates to:
  /// **'Сканируйте товар — он сам отметится'**
  String get pickScanHint;

  /// No description provided for @pickedOf.
  ///
  /// In ru, this message translates to:
  /// **'Собрано {a} из {b}'**
  String pickedOf(int a, int b);

  /// No description provided for @orderPicked.
  ///
  /// In ru, this message translates to:
  /// **'Заказ собран'**
  String get orderPicked;

  /// No description provided for @notInOrder.
  ///
  /// In ru, this message translates to:
  /// **'Этого товара нет в заказе'**
  String get notInOrder;

  /// No description provided for @notifyCustomer.
  ///
  /// In ru, this message translates to:
  /// **'Сообщить покупателю'**
  String get notifyCustomer;

  /// No description provided for @handOver.
  ///
  /// In ru, this message translates to:
  /// **'Выдать'**
  String get handOver;

  /// No description provided for @orderReadyMsg.
  ///
  /// In ru, this message translates to:
  /// **'Заказ {num} готов! К оплате {sum} сом. Код выдачи {code}.'**
  String orderReadyMsg(String num, String sum, String code);

  /// No description provided for @statusSaved.
  ///
  /// In ru, this message translates to:
  /// **'Статус сохранён.'**
  String get statusSaved;

  /// No description provided for @bonusBalance.
  ///
  /// In ru, this message translates to:
  /// **'Бонусов на счёте'**
  String get bonusBalance;

  /// No description provided for @addBonus.
  ///
  /// In ru, this message translates to:
  /// **'Начислить бонусы'**
  String get addBonus;

  /// No description provided for @bonusAdded.
  ///
  /// In ru, this message translates to:
  /// **'Бонусы начислены.'**
  String get bonusAdded;

  /// No description provided for @noPhone.
  ///
  /// In ru, this message translates to:
  /// **'нет номера'**
  String get noPhone;

  /// No description provided for @orderToSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Отправить в WhatsApp'**
  String get orderToSupplier;

  /// No description provided for @supplierName.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик'**
  String get supplierName;

  /// No description provided for @supplierPhone.
  ///
  /// In ru, this message translates to:
  /// **'Телефон поставщика'**
  String get supplierPhone;

  /// No description provided for @runningLowAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить всё, что заканчивается'**
  String get runningLowAdd;

  /// No description provided for @orderQty.
  ///
  /// In ru, this message translates to:
  /// **'Сколько заказать'**
  String get orderQty;

  /// No description provided for @deleteReason.
  ///
  /// In ru, this message translates to:
  /// **'Почему убираете?'**
  String get deleteReason;

  /// No description provided for @reasonChanged.
  ///
  /// In ru, this message translates to:
  /// **'Покупатель передумал'**
  String get reasonChanged;

  /// No description provided for @reasonScanError.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка сканирования'**
  String get reasonScanError;

  /// No description provided for @reasonNoMoney.
  ///
  /// In ru, this message translates to:
  /// **'Не хватило денег'**
  String get reasonNoMoney;

  /// No description provided for @reasonDefect.
  ///
  /// In ru, this message translates to:
  /// **'Брак или просрочка'**
  String get reasonDefect;

  /// No description provided for @remove.
  ///
  /// In ru, this message translates to:
  /// **'Убрать'**
  String get remove;

  /// No description provided for @noDeletions.
  ///
  /// In ru, this message translates to:
  /// **'Удалений не было.'**
  String get noDeletions;

  /// No description provided for @loading.
  ///
  /// In ru, this message translates to:
  /// **'Загрузка…'**
  String get loading;

  /// No description provided for @empty.
  ///
  /// In ru, this message translates to:
  /// **'Здесь пусто.'**
  String get empty;

  /// No description provided for @share.
  ///
  /// In ru, this message translates to:
  /// **'Поделиться'**
  String get share;

  /// No description provided for @documentPdf.
  ///
  /// In ru, this message translates to:
  /// **'Накладная, товарный чек, счёт'**
  String get documentPdf;

  /// No description provided for @docSalesReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Товарный чек'**
  String get docSalesReceipt;

  /// No description provided for @docWaybill.
  ///
  /// In ru, this message translates to:
  /// **'Накладная'**
  String get docWaybill;

  /// No description provided for @docInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Счёт на оплату'**
  String get docInvoice;

  /// No description provided for @staff.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудники и права'**
  String get staff;

  /// No description provided for @rightSale.
  ///
  /// In ru, this message translates to:
  /// **'Продажа и оплата'**
  String get rightSale;

  /// No description provided for @rightReturn.
  ///
  /// In ru, this message translates to:
  /// **'Возврат и обмен'**
  String get rightReturn;

  /// No description provided for @rightDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидки'**
  String get rightDiscount;

  /// No description provided for @rightEditPrice.
  ///
  /// In ru, this message translates to:
  /// **'Менять цену в чеке'**
  String get rightEditPrice;

  /// No description provided for @rightDeleteLine.
  ///
  /// In ru, this message translates to:
  /// **'Удалять из чека'**
  String get rightDeleteLine;

  /// No description provided for @rightStock.
  ///
  /// In ru, this message translates to:
  /// **'Склад, приёмка и ревизия'**
  String get rightStock;

  /// No description provided for @rightReports.
  ///
  /// In ru, this message translates to:
  /// **'Отчёты и аналитика'**
  String get rightReports;

  /// No description provided for @rightShifts.
  ///
  /// In ru, this message translates to:
  /// **'Смены'**
  String get rightShifts;

  /// No description provided for @rightClients.
  ///
  /// In ru, this message translates to:
  /// **'Клиенты'**
  String get rightClients;

  /// No description provided for @rightSettings.
  ///
  /// In ru, this message translates to:
  /// **'Настройки'**
  String get rightSettings;

  /// No description provided for @rightsSaved.
  ///
  /// In ru, this message translates to:
  /// **'Права сохранены.'**
  String get rightsSaved;

  /// No description provided for @notifications.
  ///
  /// In ru, this message translates to:
  /// **'Уведомления'**
  String get notifications;

  /// No description provided for @notifyNewOrder.
  ///
  /// In ru, this message translates to:
  /// **'Новый заказ с сайта'**
  String get notifyNewOrder;

  /// No description provided for @notifyRunningOut.
  ///
  /// In ru, this message translates to:
  /// **'Заканчиваются товары'**
  String get notifyRunningOut;

  /// No description provided for @notifyRunningOutSub.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} позиция · пора заказать} few{{n} позиции · пора заказать} many{{n} позиций · пора заказать} other{{n} позиции · пора заказать}}'**
  String notifyRunningOutSub(int n);

  /// No description provided for @notifyBigDebt.
  ///
  /// In ru, this message translates to:
  /// **'Большой долг клиента'**
  String get notifyBigDebt;

  /// No description provided for @notifyNotSent.
  ///
  /// In ru, this message translates to:
  /// **'Не отправлены на сервер'**
  String get notifyNotSent;

  /// No description provided for @noNotifications.
  ///
  /// In ru, this message translates to:
  /// **'Новых уведомлений нет.'**
  String get noNotifications;

  /// No description provided for @newProductSub.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод, название, цены'**
  String get newProductSub;

  /// No description provided for @findByBarcode.
  ///
  /// In ru, this message translates to:
  /// **'Найти по штрихкоду'**
  String get findByBarcode;

  /// No description provided for @alreadyInStock.
  ///
  /// In ru, this message translates to:
  /// **'Такой товар уже есть: {name}'**
  String alreadyInStock(String name);

  /// No description provided for @productCreated.
  ///
  /// In ru, this message translates to:
  /// **'Товар создан.'**
  String get productCreated;

  /// No description provided for @quantityLabel.
  ///
  /// In ru, this message translates to:
  /// **'Количество'**
  String get quantityLabel;

  /// No description provided for @barcodeLabel.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод'**
  String get barcodeLabel;

  /// No description provided for @retail.
  ///
  /// In ru, this message translates to:
  /// **'Розница'**
  String get retail;

  /// No description provided for @wholesale.
  ///
  /// In ru, this message translates to:
  /// **'Опт'**
  String get wholesale;

  /// No description provided for @wholesaleOn.
  ///
  /// In ru, this message translates to:
  /// **'Оптовая продажа: товары с оптовой ценой — по опту.'**
  String get wholesaleOn;

  /// No description provided for @wholesaleNone.
  ///
  /// In ru, this message translates to:
  /// **'У товаров этого чека нет оптовой цены — задайте её в «Товар — цена и остаток».'**
  String get wholesaleNone;

  /// No description provided for @wholesaleTag.
  ///
  /// In ru, this message translates to:
  /// **'опт'**
  String get wholesaleTag;

  /// No description provided for @cashJournal.
  ///
  /// In ru, this message translates to:
  /// **'Внесения и изъятия за смену'**
  String get cashJournal;

  /// No description provided for @noCashOps.
  ///
  /// In ru, this message translates to:
  /// **'Внесений и изъятий не было.'**
  String get noCashOps;

  /// No description provided for @themeLight.
  ///
  /// In ru, this message translates to:
  /// **'Светлая'**
  String get themeLight;

  /// No description provided for @themeDark.
  ///
  /// In ru, this message translates to:
  /// **'Тёмная'**
  String get themeDark;

  /// No description provided for @themeSystem.
  ///
  /// In ru, this message translates to:
  /// **'Как в системе'**
  String get themeSystem;

  /// No description provided for @appearance.
  ///
  /// In ru, this message translates to:
  /// **'Оформление'**
  String get appearance;

  /// No description provided for @searchAll.
  ///
  /// In ru, this message translates to:
  /// **'Товар, клиент или раздел'**
  String get searchAll;

  /// No description provided for @sectionsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Разделы'**
  String get sectionsTitle;

  /// No description provided for @productsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Товары'**
  String get productsTitle;

  /// No description provided for @clientsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Клиенты'**
  String get clientsTitle;

  /// No description provided for @openAction.
  ///
  /// In ru, this message translates to:
  /// **'Открыть'**
  String get openAction;

  /// No description provided for @returnAction.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть'**
  String get returnAction;

  /// No description provided for @addedToCheckName.
  ///
  /// In ru, this message translates to:
  /// **'Добавлено в чек: {name}'**
  String addedToCheckName(String name);

  /// No description provided for @receiveWithPrices.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка с ценами'**
  String get receiveWithPrices;

  /// No description provided for @receiveWithPricesSub.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик, закупка, продажа, новые товары'**
  String get receiveWithPricesSub;

  /// No description provided for @noSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Без поставщика'**
  String get noSupplier;

  /// No description provided for @newProduct.
  ///
  /// In ru, this message translates to:
  /// **'Новый товар'**
  String get newProduct;

  /// No description provided for @barcodeNotInStock.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} не найден на складе'**
  String barcodeNotInStock(String code);

  /// No description provided for @foundInBase.
  ///
  /// In ru, this message translates to:
  /// **'Найдено в общей базе по штрихкоду — проверьте'**
  String get foundInBase;

  /// No description provided for @unitLabel.
  ///
  /// In ru, this message translates to:
  /// **'Единица'**
  String get unitLabel;

  /// No description provided for @createAndAdd.
  ///
  /// In ru, this message translates to:
  /// **'Создать и добавить'**
  String get createAndAdd;

  /// No description provided for @markupRule.
  ///
  /// In ru, this message translates to:
  /// **'Цены продажи: +{pct} % к закупке, до 5 сом'**
  String markupRule(String pct);

  /// No description provided for @payNowCash.
  ///
  /// In ru, this message translates to:
  /// **'Оплачено сразу'**
  String get payNowCash;

  /// No description provided for @onCredit.
  ///
  /// In ru, this message translates to:
  /// **'В долг поставщику'**
  String get onCredit;

  /// No description provided for @purchaseSum.
  ///
  /// In ru, this message translates to:
  /// **'Закупка {sum} сом'**
  String purchaseSum(String sum);

  /// No description provided for @postReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Провести приход'**
  String get postReceipt;

  /// No description provided for @receiptPosted.
  ///
  /// In ru, this message translates to:
  /// **'Приход проведён: {n} поз.'**
  String receiptPosted(int n);

  /// No description provided for @partlyFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не прошло: {text}'**
  String partlyFailed(String text);

  /// No description provided for @shiftsOpen.
  ///
  /// In ru, this message translates to:
  /// **'Открытые'**
  String get shiftsOpen;

  /// No description provided for @shiftsClosed.
  ///
  /// In ru, this message translates to:
  /// **'Закрытые'**
  String get shiftsClosed;

  /// No description provided for @debtAccessTitle.
  ///
  /// In ru, this message translates to:
  /// **'Доступ к долгу'**
  String get debtAccessTitle;

  /// No description provided for @debtAccessHint.
  ///
  /// In ru, this message translates to:
  /// **'Кому из сотрудников можно продавать в долг: можно, нельзя или с лимитом — сколько чеков и на какую сумму в день. Правила общие для всех касс и телефонов компании. Владелец и администратор ограничений не имеют.'**
  String get debtAccessHint;

  /// No description provided for @debtAllStaff.
  ///
  /// In ru, this message translates to:
  /// **'Все сотрудники'**
  String get debtAllStaff;

  /// No description provided for @debtSameAsAll.
  ///
  /// In ru, this message translates to:
  /// **'Как у всех'**
  String get debtSameAsAll;

  /// No description provided for @debtAllow.
  ///
  /// In ru, this message translates to:
  /// **'Можно'**
  String get debtAllow;

  /// No description provided for @debtDeny.
  ///
  /// In ru, this message translates to:
  /// **'Нельзя'**
  String get debtDeny;

  /// No description provided for @debtLimit.
  ///
  /// In ru, this message translates to:
  /// **'С лимитом'**
  String get debtLimit;

  /// No description provided for @debtReceiptsPerDay.
  ///
  /// In ru, this message translates to:
  /// **'Чеков в долг в день'**
  String get debtReceiptsPerDay;

  /// No description provided for @debtSumPerDay.
  ///
  /// In ru, this message translates to:
  /// **'Сумма долга в день, сом'**
  String get debtSumPerDay;

  /// No description provided for @debtNoLimit.
  ///
  /// In ru, this message translates to:
  /// **'без огр.'**
  String get debtNoLimit;

  /// No description provided for @debtAccessSaved.
  ///
  /// In ru, this message translates to:
  /// **'Сохранено — правила уже действуют на всех кассах и телефонах.'**
  String get debtAccessSaved;

  /// No description provided for @debtStaffNotLoaded.
  ///
  /// In ru, this message translates to:
  /// **'Список сотрудников не получен (нет связи?) — можно задать правило для всех.'**
  String get debtStaffNotLoaded;

  /// No description provided for @debtDenied.
  ///
  /// In ru, this message translates to:
  /// **'Владелец запретил вам продажу в долг. Выберите другой способ оплаты или позовите владельца.'**
  String get debtDenied;

  /// No description provided for @debtLimitReceipts.
  ///
  /// In ru, this message translates to:
  /// **'Лимит продаж в долг на сегодня исчерпан: {a} из {b} чек. Обратитесь к владельцу.'**
  String debtLimitReceipts(int a, int b);

  /// No description provided for @debtLimitSum.
  ///
  /// In ru, this message translates to:
  /// **'Превышен лимит долга на сегодня: можно ещё {left} сом из {max} сом, а в долг {sum} сом. Возьмите часть оплаты сейчас или позовите владельца.'**
  String debtLimitSum(String left, String max, String sum);

  /// No description provided for @debtReceiptsOf.
  ///
  /// In ru, this message translates to:
  /// **'чеков {a} из {b}'**
  String debtReceiptsOf(int a, int b);

  /// No description provided for @debtSumOf.
  ///
  /// In ru, this message translates to:
  /// **'долг {used} из {max} сом'**
  String debtSumOf(String used, String max);

  /// No description provided for @debtYourLimit.
  ///
  /// In ru, this message translates to:
  /// **'Ваш лимит в долг на сегодня: {text}'**
  String debtYourLimit(String text);

  /// No description provided for @promoTag.
  ///
  /// In ru, this message translates to:
  /// **'акция'**
  String get promoTag;

  /// No description provided for @promoNoManualDiscount.
  ///
  /// In ru, this message translates to:
  /// **'На товар действует акция — скидку по ней считает сервер, ручную скидку на эту строку дать нельзя.'**
  String get promoNoManualDiscount;

  /// No description provided for @quoteSearch.
  ///
  /// In ru, this message translates to:
  /// **'Номер, клиент или телефон'**
  String get quoteSearch;

  /// No description provided for @quotesEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Пока нет КП и счетов'**
  String get quotesEmpty;

  /// No description provided for @quotesEmptyHint.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите «Создать»: выберите клиента и товары — PDF отправится в WhatsApp или на почту.'**
  String get quotesEmptyHint;

  /// No description provided for @quotesNoMatch.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено — измените поиск или фильтр.'**
  String get quotesNoMatch;

  /// No description provided for @createDoc.
  ///
  /// In ru, this message translates to:
  /// **'Создать'**
  String get createDoc;

  /// No description provided for @makeInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Сделать счёт'**
  String get makeInvoice;

  /// No description provided for @sendToClient.
  ///
  /// In ru, this message translates to:
  /// **'Отправить'**
  String get sendToClient;

  /// No description provided for @docWaText.
  ///
  /// In ru, this message translates to:
  /// **'{doc} № {number} на сумму {sum} сом. {until}.'**
  String docWaText(String doc, String number, String sum, String until);

  /// No description provided for @docSubtotal.
  ///
  /// In ru, this message translates to:
  /// **'Сумма без скидки'**
  String get docSubtotal;

  /// No description provided for @discountShort.
  ///
  /// In ru, this message translates to:
  /// **'Скидка'**
  String get discountShort;

  /// No description provided for @paidLabel.
  ///
  /// In ru, this message translates to:
  /// **'Оплачено'**
  String get paidLabel;

  /// No description provided for @leftToPay.
  ///
  /// In ru, this message translates to:
  /// **'Осталось оплатить'**
  String get leftToPay;

  /// No description provided for @findClient.
  ///
  /// In ru, this message translates to:
  /// **'Найти клиента'**
  String get findClient;

  /// No description provided for @companyLabel.
  ///
  /// In ru, this message translates to:
  /// **'Компания (ОсОО, ИП)'**
  String get companyLabel;

  /// No description provided for @clientExists.
  ///
  /// In ru, this message translates to:
  /// **'Клиент с этим телефоном уже есть в NurCRM — выбран он.'**
  String get clientExists;

  /// No description provided for @clientSaved.
  ///
  /// In ru, this message translates to:
  /// **'Клиент сохранён в NurCRM'**
  String get clientSaved;

  /// No description provided for @clientLocalOnly.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с NurCRM — клиент записан только в этот документ.'**
  String get clientLocalOnly;

  /// No description provided for @clientNameRequired.
  ///
  /// In ru, this message translates to:
  /// **'Введите имя или компанию'**
  String get clientNameRequired;

  /// No description provided for @innDigits.
  ///
  /// In ru, this message translates to:
  /// **'ИНН — только цифры, обычно 14'**
  String get innDigits;

  /// No description provided for @discountHint.
  ///
  /// In ru, this message translates to:
  /// **'Сумма или процент, например 10%'**
  String get discountHint;

  /// No description provided for @stExpired.
  ///
  /// In ru, this message translates to:
  /// **'Срок истёк'**
  String get stExpired;

  /// No description provided for @deleteDocAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить {number}?'**
  String deleteDocAsk(String number);

  /// No description provided for @deleteDocAskSub.
  ///
  /// In ru, this message translates to:
  /// **'Документ удалится и в программе владельца, без возврата.'**
  String get deleteDocAskSub;

  /// No description provided for @requisitesTitle.
  ///
  /// In ru, this message translates to:
  /// **'Реквизиты для счёта'**
  String get requisitesTitle;

  /// No description provided for @requisitesHint.
  ///
  /// In ru, this message translates to:
  /// **'Банк, расчётный счёт, БИК, телефон — печатаются в PDF под названием магазина.'**
  String get requisitesHint;

  /// No description provided for @scannedAdded.
  ///
  /// In ru, this message translates to:
  /// **'Добавлено: {name}'**
  String scannedAdded(String name);

  /// No description provided for @invoiceCreated.
  ///
  /// In ru, this message translates to:
  /// **'Создан счёт {number}'**
  String invoiceCreated(String number);

  /// No description provided for @historyLabel.
  ///
  /// In ru, this message translates to:
  /// **'История'**
  String get historyLabel;

  /// No description provided for @docLines.
  ///
  /// In ru, this message translates to:
  /// **'Товары и услуги'**
  String get docLines;

  /// No description provided for @docFrom.
  ///
  /// In ru, this message translates to:
  /// **'от {date}'**
  String docFrom(String date);

  /// No description provided for @clientNotChosen.
  ///
  /// In ru, this message translates to:
  /// **'Клиент не выбран'**
  String get clientNotChosen;

  /// No description provided for @linesEmptyHint.
  ///
  /// In ru, this message translates to:
  /// **'Добавьте товары: поиск, сканер или из текущего чека.'**
  String get linesEmptyHint;

  /// No description provided for @quotesSyncing.
  ///
  /// In ru, this message translates to:
  /// **'Обновление общего списка…'**
  String get quotesSyncing;

  /// No description provided for @quotesShared.
  ///
  /// In ru, this message translates to:
  /// **'Общий список с программой владельца'**
  String get quotesShared;

  /// No description provided for @quotesSharedAt.
  ///
  /// In ru, this message translates to:
  /// **'Общий список обновлён: {time}'**
  String quotesSharedAt(String time);

  /// No description provided for @quotesOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — показана копия телефона'**
  String get quotesOffline;

  /// No description provided for @quotesNotSent.
  ///
  /// In ru, this message translates to:
  /// **'Не отправлено: {n}. Уйдёт в программу владельца при связи — нажмите, чтобы повторить.'**
  String quotesNotSent(int n);

  /// No description provided for @quotesForbidden.
  ///
  /// In ru, this message translates to:
  /// **'Нет прав на общие настройки компании — изменения только на этом телефоне. Нужен вход владельца или администратора.'**
  String get quotesForbidden;

  /// No description provided for @notSentMark.
  ///
  /// In ru, this message translates to:
  /// **'не отправлено'**
  String get notSentMark;

  /// No description provided for @quoteChangedElsewhere.
  ///
  /// In ru, this message translates to:
  /// **'{number} позже изменили в другом месте — показана последняя версия'**
  String quoteChangedElsewhere(String number);

  /// No description provided for @quoteRenumbered.
  ///
  /// In ru, this message translates to:
  /// **'Номер {from} уже занят — документ теперь {to}'**
  String quoteRenumbered(String from, String to);

  /// No description provided for @payOutcomeUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не ответил — продажа могла пройти. Нажмите «Оплатить» ещё раз, ничего не меняя: повтор второй раз не проведётся. Без связи долг и списание бонусов не оформляются.'**
  String get payOutcomeUnknown;

  /// No description provided for @debtDueLabel.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть до'**
  String get debtDueLabel;

  /// No description provided for @debtDueDays.
  ///
  /// In ru, this message translates to:
  /// **'{n} дн.'**
  String debtDueDays(int n);

  /// No description provided for @debtDueNotSaved.
  ///
  /// In ru, this message translates to:
  /// **'Срок долга не записан на сервере — поправьте его на сайте (по умолчанию 30 дней).'**
  String get debtDueNotSaved;

  /// No description provided for @returnAmount.
  ///
  /// In ru, this message translates to:
  /// **'Сумма возврата: {sum} сом'**
  String returnAmount(String sum);

  /// No description provided for @returnGive.
  ///
  /// In ru, this message translates to:
  /// **'Выдать покупателю: {what}'**
  String returnGive(String what);

  /// No description provided for @returnInCash.
  ///
  /// In ru, this message translates to:
  /// **'наличными {sum} сом'**
  String returnInCash(String sum);

  /// No description provided for @returnToCard.
  ///
  /// In ru, this message translates to:
  /// **'на карту/перевод {sum} сом'**
  String returnToCard(String sum);

  /// No description provided for @returnDebtReduced.
  ///
  /// In ru, this message translates to:
  /// **'Долг клиента уменьшен на {sum} сом — эти деньги не выдаются.'**
  String returnDebtReduced(String sum);

  /// No description provided for @returnDebtUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Внимание: остаток долга клиента с сервера не получен. По расчёту долг уменьшен на {sum} сом, но если клиент уже погасил долг по этому чеку — ему нужно вернуть до {sum} сом. Проверьте долг клиента перед выдачей.'**
  String returnDebtUnknown(String sum);

  /// No description provided for @returnViaBank.
  ///
  /// In ru, this message translates to:
  /// **'Часть на карту/перевод — вернуть через банк, не из кассы.'**
  String get returnViaBank;

  /// No description provided for @returnPaidInfo.
  ///
  /// In ru, this message translates to:
  /// **'Оплачено по чеку: {paid} сом · уже возвращено: {done} сом'**
  String returnPaidInfo(String paid, String done);

  /// No description provided for @returnedQty.
  ///
  /// In ru, this message translates to:
  /// **'уже возвращено: {qty}'**
  String returnedQty(String qty);

  /// No description provided for @returnNothingLeft.
  ///
  /// In ru, this message translates to:
  /// **'По этому чеку всё уже возвращено.'**
  String get returnNothingLeft;

  /// No description provided for @cashOutTooMuch.
  ///
  /// In ru, this message translates to:
  /// **'Изъятие больше, чем в кассе ({sum} сом).'**
  String cashOutTooMuch(String sum);

  /// No description provided for @payDebtToDebt.
  ///
  /// In ru, this message translates to:
  /// **'В счёт долга: {sum} сом'**
  String payDebtToDebt(String sum);

  /// No description provided for @payDebtOverCard.
  ///
  /// In ru, this message translates to:
  /// **'Переводом — не больше долга.'**
  String get payDebtOverCard;

  /// No description provided for @payDebtMixedNonCash.
  ///
  /// In ru, this message translates to:
  /// **'Из них безналом'**
  String get payDebtMixedNonCash;

  /// No description provided for @payDebtMixedSplit.
  ///
  /// In ru, this message translates to:
  /// **'Наличными: {cash} сом · безналом: {non} сом'**
  String payDebtMixedSplit(String cash, String non);

  /// No description provided for @payDebtMixedBad.
  ///
  /// In ru, this message translates to:
  /// **'Безнал — больше 0 и меньше общей суммы; общая сумма — не больше долга.'**
  String get payDebtMixedBad;

  /// No description provided for @payDebtMixedPartial.
  ///
  /// In ru, this message translates to:
  /// **'Наличная часть ({sum} сом) принята, безналичная — НЕ принята. Наличные повторно не берите: остаток долга обновлён, безнал примите отдельной оплатой.'**
  String payDebtMixedPartial(String sum);

  /// No description provided for @payDebtMixedDone.
  ///
  /// In ru, this message translates to:
  /// **'Принято смешанной оплатой: {parts}.'**
  String payDebtMixedDone(String parts);

  /// No description provided for @receiveNotAccepted.
  ///
  /// In ru, this message translates to:
  /// **'Приход не принят сервером: {reason}. Запись — в «Синхронизации».'**
  String receiveNotAccepted(String reason);

  /// No description provided for @auditApply.
  ///
  /// In ru, this message translates to:
  /// **'Провести ревизию'**
  String get auditApply;

  /// No description provided for @auditApplyHint.
  ///
  /// In ru, this message translates to:
  /// **'Остатки станут равны пересчитанным — как ревизия на кассе ПК. Нужна связь.'**
  String get auditApplyHint;

  /// No description provided for @auditApplyAsk.
  ///
  /// In ru, this message translates to:
  /// **'Проверено товаров: {n}, расхождений: {a}. Остатки станут равны пересчитанным. Провести?'**
  String auditApplyAsk(int n, int a);

  /// No description provided for @auditApplied.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия проведена — остатки обновлены.'**
  String get auditApplied;

  /// No description provided for @auditApplyQueued.
  ///
  /// In ru, this message translates to:
  /// **'Акт ревизии создан, но не проведён (связи не было). Пересчитайте и проведите заново — акт останется черновиком.'**
  String get auditApplyQueued;

  /// No description provided for @auditOnlineOnly.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия проводится только при связи с сервером — пересчёт сохранён, повторите позже.'**
  String get auditOnlineOnly;

  /// No description provided for @auditContinue.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{Продолжить пересчёт ({n} товар)} few{Продолжить пересчёт ({n} товара)} many{Продолжить пересчёт ({n} товаров)} other{Продолжить пересчёт ({n} товара)}}'**
  String auditContinue(int n);

  /// No description provided for @countedCash.
  ///
  /// In ru, this message translates to:
  /// **'Пересчитано'**
  String get countedCash;

  /// No description provided for @openingCashLabel.
  ///
  /// In ru, this message translates to:
  /// **'На начало смены'**
  String get openingCashLabel;

  /// No description provided for @closeShiftFailed.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{Сервер не принял {n} чек — он не попадёт в отчёт смены. Отправьте его снова или снимите в «Синхронизации».} few{Сервер не принял {n} чека — они не попадут в отчёт смены. Отправьте их снова или снимите в «Синхронизации».} many{Сервер не принял {n} чеков — они не попадут в отчёт смены. Отправьте их снова или снимите в «Синхронизации».} other{Сервер не принял {n} чека — они не попадут в отчёт смены. Отправьте их снова или снимите в «Синхронизации».}}'**
  String closeShiftFailed(int n);

  /// No description provided for @closeShiftAsk.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть смену?'**
  String get closeShiftAsk;

  /// No description provided for @closeShiftAskSub.
  ///
  /// In ru, this message translates to:
  /// **'После закрытия продавать в эту смену нельзя.'**
  String get closeShiftAskSub;

  /// No description provided for @xReport.
  ///
  /// In ru, this message translates to:
  /// **'X-отчёт'**
  String get xReport;

  /// No description provided for @foreignShiftHint.
  ///
  /// In ru, this message translates to:
  /// **'На этой кассе открыта смена другого кассира — продавать в неё нельзя. Откройте свою смену.'**
  String get foreignShiftHint;

  /// No description provided for @loadMore.
  ///
  /// In ru, this message translates to:
  /// **'Ещё'**
  String get loadMore;

  /// No description provided for @dropRow.
  ///
  /// In ru, this message translates to:
  /// **'Снять'**
  String get dropRow;

  /// No description provided for @dropRowAsk.
  ///
  /// In ru, this message translates to:
  /// **'Снять чек из очереди? Он не уйдёт на сервер, товар вернётся в остаток телефона. Если деньги взяты — верните их покупателю или пробейте чек заново.'**
  String get dropRowAsk;

  /// No description provided for @dropRowAskStock.
  ///
  /// In ru, this message translates to:
  /// **'Снять запись из очереди? Она не уйдёт на сервер — проверьте остатки товара вручную.'**
  String get dropRowAskStock;

  /// No description provided for @otherAccount.
  ///
  /// In ru, this message translates to:
  /// **'другой аккаунт'**
  String get otherAccount;

  /// No description provided for @otherAccountHint.
  ///
  /// In ru, this message translates to:
  /// **'Записано под входом {email} — уйдёт после входа этим логином.'**
  String otherAccountHint(String email);

  /// No description provided for @pAStockUnclear.
  ///
  /// In ru, this message translates to:
  /// **'{name}: прошлая попытка осталась без ответа сервера, а остаток с тех пор изменился (сейчас {now}, до прибавки было {before}). Повторно НЕ прибавлено, чтобы не задвоить. Проверьте остаток ревизией: если прибавилось — удалите строку, если нет — удалите её и добавьте товар заново.'**
  String pAStockUnclear(String name, String now, String before);

  /// No description provided for @pAWeightLabel.
  ///
  /// In ru, this message translates to:
  /// **'Это этикетка весов (вес одной покупки) — в приёмку её не берём. Отсканируйте штрихкод товара или найдите его по названию.'**
  String get pAWeightLabel;

  /// No description provided for @pANoServerCheck.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — не проверить, есть ли уже товар с этим штрихкодом. Повторите, когда появится связь.'**
  String get pANoServerCheck;

  /// No description provided for @pALinesLeft.
  ///
  /// In ru, this message translates to:
  /// **'Не принято строк: {n} — они остались в списке, поправьте и проведите снова.'**
  String pALinesLeft(int n);

  /// No description provided for @pAPluLabel.
  ///
  /// In ru, this message translates to:
  /// **'PLU для весов'**
  String get pAPluLabel;

  /// No description provided for @pAPluHint.
  ///
  /// In ru, this message translates to:
  /// **'пусто — назначится сам'**
  String get pAPluHint;

  /// No description provided for @pAStockAdd.
  ///
  /// In ru, this message translates to:
  /// **'Прибавить к остатку'**
  String get pAStockAdd;

  /// No description provided for @pAStockSet.
  ///
  /// In ru, this message translates to:
  /// **'Задать остаток'**
  String get pAStockSet;

  /// No description provided for @pAStockAddHint.
  ///
  /// In ru, this message translates to:
  /// **'Количество из файла прибавится к остатку, как приход.'**
  String get pAStockAddHint;

  /// No description provided for @pAStockSetHint.
  ///
  /// In ru, this message translates to:
  /// **'Остаток станет равен количеству из файла (замена, не приход).'**
  String get pAStockSetHint;

  /// No description provided for @pADupRow.
  ///
  /// In ru, this message translates to:
  /// **'Повтор строки {n} — пропускается'**
  String pADupRow(int n);

  /// No description provided for @pAUploaded.
  ///
  /// In ru, this message translates to:
  /// **'загружено'**
  String get pAUploaded;

  /// No description provided for @rightCashier.
  ///
  /// In ru, this message translates to:
  /// **'Интерфейс кассира'**
  String get rightCashier;

  /// No description provided for @rightOrders.
  ///
  /// In ru, this message translates to:
  /// **'Заказы с сайта'**
  String get rightOrders;

  /// No description provided for @rightProcurement.
  ///
  /// In ru, this message translates to:
  /// **'Закупки'**
  String get rightProcurement;

  /// No description provided for @rightSuppliers.
  ///
  /// In ru, this message translates to:
  /// **'Поставщики'**
  String get rightSuppliers;

  /// No description provided for @rightSelfLocked.
  ///
  /// In ru, this message translates to:
  /// **'Свои права выключить нельзя — это делает владелец или другой администратор.'**
  String get rightSelfLocked;

  /// No description provided for @staffYou.
  ///
  /// In ru, this message translates to:
  /// **'это вы'**
  String get staffYou;

  /// No description provided for @screenUnavailable.
  ///
  /// In ru, this message translates to:
  /// **'Экран открылся заново, и его данные не сохранились. Вернитесь назад и откройте его ещё раз.'**
  String get screenUnavailable;

  /// No description provided for @cancelOrder.
  ///
  /// In ru, this message translates to:
  /// **'Отменить заказ'**
  String get cancelOrder;

  /// No description provided for @cancelOrderAsk.
  ///
  /// In ru, this message translates to:
  /// **'Отменить заказ №{number}? Покупатель его не получит.'**
  String cancelOrderAsk(String number);

  /// No description provided for @pickShortAsk.
  ///
  /// In ru, this message translates to:
  /// **'Собрано {got} из {need}. Отметить заказ собранным с недобором?'**
  String pickShortAsk(String got, String need);

  /// No description provided for @pickupCodeLabel.
  ///
  /// In ru, this message translates to:
  /// **'Код выдачи: {code}'**
  String pickupCodeLabel(String code);

  /// No description provided for @torchToggle.
  ///
  /// In ru, this message translates to:
  /// **'Фонарик'**
  String get torchToggle;

  /// No description provided for @payTransferQr.
  ///
  /// In ru, this message translates to:
  /// **'Перевод / QR'**
  String get payTransferQr;

  /// No description provided for @reportLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Отчёт не загрузился. Проверьте связь и нажмите «Повторить».'**
  String get reportLoadFailed;

  /// No description provided for @rentalLatePerDay.
  ///
  /// In ru, this message translates to:
  /// **'Пеня за сутки просрочки'**
  String get rentalLatePerDay;

  /// No description provided for @rentalLateHint.
  ///
  /// In ru, this message translates to:
  /// **'Просрочка {n} сут. × {rate} = {sum} сом (по условиям проката)'**
  String rentalLateHint(int n, String rate, String sum);

  /// No description provided for @rentalBackDeposit.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть клиенту залог: {sum} сом'**
  String rentalBackDeposit(String sum);

  /// No description provided for @rentalWithheld.
  ///
  /// In ru, this message translates to:
  /// **'удержано {sum} сом'**
  String rentalWithheld(String sum);

  /// No description provided for @rentalBackDocument.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть клиенту документ: {doc}'**
  String rentalBackDocument(String doc);

  /// No description provided for @rentalExcess.
  ///
  /// In ru, this message translates to:
  /// **'Штраф сверх залога: {sum} сом — добавится в чек'**
  String rentalExcess(String sum);

  /// No description provided for @rentalPenaltyLine.
  ///
  /// In ru, this message translates to:
  /// **'Штраф по прокату №{n}'**
  String rentalPenaltyLine(int n);

  /// No description provided for @rentalPenaltyInCart.
  ///
  /// In ru, this message translates to:
  /// **'Возврат принят. Штраф {sum} сом добавлен в чек — проведите оплату.'**
  String rentalPenaltyInCart(String sum);

  /// No description provided for @waybillDoc.
  ///
  /// In ru, this message translates to:
  /// **'Накладная'**
  String get waybillDoc;

  /// No description provided for @waybillsFilter.
  ///
  /// In ru, this message translates to:
  /// **'Накладные'**
  String get waybillsFilter;

  /// No description provided for @docPayMarkOnly.
  ///
  /// In ru, this message translates to:
  /// **'Это только отметка в документе: деньги в кассу смены и долг клиента в NurCRM не записываются. Чтобы провести деньги через кассу, используйте «Провести продажу».'**
  String get docPayMarkOnly;

  /// No description provided for @docPayMarkOk.
  ///
  /// In ru, this message translates to:
  /// **'Отметить оплату'**
  String get docPayMarkOk;

  /// No description provided for @docSellCartBusy.
  ///
  /// In ru, this message translates to:
  /// **'В чеке уже есть товары. Заменить их товарами документа?'**
  String get docSellCartBusy;

  /// No description provided for @docSellReplace.
  ///
  /// In ru, this message translates to:
  /// **'Заменить'**
  String get docSellReplace;

  /// No description provided for @docSentToSale.
  ///
  /// In ru, this message translates to:
  /// **'Передан в продажу'**
  String get docSentToSale;

  /// No description provided for @docSellMissing.
  ///
  /// In ru, this message translates to:
  /// **'Нет в каталоге телефона — добавьте вручную: {names}'**
  String docSellMissing(String names);

  /// No description provided for @docVatIncl.
  ///
  /// In ru, this message translates to:
  /// **'В т.ч. НДС {p}%'**
  String docVatIncl(String p);

  /// No description provided for @prnQr.
  ///
  /// In ru, this message translates to:
  /// **'QR-код на чеке'**
  String get prnQr;

  /// No description provided for @prnQrHint.
  ///
  /// In ru, this message translates to:
  /// **'Проверка фискального чека или электронный чек. Если принтер печатает вместо QR лишние знаки — выключите.'**
  String get prnQrHint;

  /// No description provided for @prnDrawer.
  ///
  /// In ru, this message translates to:
  /// **'Денежный ящик через принтер'**
  String get prnDrawer;

  /// No description provided for @prnDrawerHint.
  ///
  /// In ru, this message translates to:
  /// **'Открывается после продажи за наличные (ящик подключён к принтеру кабелем).'**
  String get prnDrawerHint;

  /// No description provided for @prnDrawerPin.
  ///
  /// In ru, this message translates to:
  /// **'Контакт {n}'**
  String prnDrawerPin(int n);

  /// No description provided for @prnDrawerTest.
  ///
  /// In ru, this message translates to:
  /// **'Открыть ящик'**
  String get prnDrawerTest;

  /// No description provided for @prnDrawerSent.
  ///
  /// In ru, this message translates to:
  /// **'Команда ящику отправлена. Не открылся — выберите другой контакт.'**
  String get prnDrawerSent;

  /// No description provided for @stepPhoto.
  ///
  /// In ru, this message translates to:
  /// **'Фото'**
  String get stepPhoto;

  /// No description provided for @stepBarcode.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод'**
  String get stepBarcode;

  /// No description provided for @bindTitle.
  ///
  /// In ru, this message translates to:
  /// **'Фото сохранены ✓ — теперь отсканируйте штрихкод товара'**
  String get bindTitle;

  /// No description provided for @bindSub.
  ///
  /// In ru, this message translates to:
  /// **'Если на товаре нет штрихкода — нажмите «Пропустить»'**
  String get bindSub;

  /// No description provided for @bindSkip.
  ///
  /// In ru, this message translates to:
  /// **'Пропустить'**
  String get bindSkip;

  /// No description provided for @bindManual.
  ///
  /// In ru, this message translates to:
  /// **'Ввести вручную'**
  String get bindManual;

  /// No description provided for @bindManualHint.
  ///
  /// In ru, this message translates to:
  /// **'Цифры под штрихкодом'**
  String get bindManualHint;

  /// No description provided for @bindChecking.
  ///
  /// In ru, this message translates to:
  /// **'Проверяю штрихкод…'**
  String get bindChecking;

  /// No description provided for @bindWillLink.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} будет привязан к «{name}»'**
  String bindWillLink(String code, String name);

  /// No description provided for @bindWillLinkNew.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} будет привязан к новому товару'**
  String bindWillLinkNew(String code);

  /// No description provided for @bindAlreadyOwn.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже привязан к «{name}» — менять ничего не нужно'**
  String bindAlreadyOwn(String code, String name);

  /// No description provided for @bindTakenTitle.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод уже у другого товара'**
  String get bindTakenTitle;

  /// No description provided for @bindTakenAsk.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже привязан к «{name}».\n«Заменить» — штрихкод перейдёт к этому товару.\n«Оставить» — останется у «{name}», этот товар будет без штрихкода.'**
  String bindTakenAsk(String code, String name);

  /// No description provided for @bindTakenAskNew.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже привязан к «{name}» — возможно, этот товар уже есть на складе.\n«Оставить» — штрихкод останется у «{name}», новый товар будет без штрихкода.'**
  String bindTakenAskNew(String code, String name);

  /// No description provided for @bindReplace.
  ///
  /// In ru, this message translates to:
  /// **'Заменить'**
  String get bindReplace;

  /// No description provided for @bindKeep.
  ///
  /// In ru, this message translates to:
  /// **'Оставить'**
  String get bindKeep;

  /// No description provided for @bindRescan.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать заново'**
  String get bindRescan;

  /// No description provided for @bindLinked.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} привязан к «{name}»'**
  String bindLinked(String code, String name);

  /// No description provided for @teachNext.
  ///
  /// In ru, this message translates to:
  /// **'Снимите товар с 3–5 сторон, затем «Готово» — следующим шагом штрихкод'**
  String get teachNext;

  /// No description provided for @teachNextNoCode.
  ///
  /// In ru, this message translates to:
  /// **'Снимите товар с 3–5 сторон, затем нажмите «Готово»'**
  String get teachNextNoCode;

  /// No description provided for @liveNextSale.
  ///
  /// In ru, this message translates to:
  /// **'Найденные товары появятся ниже — нажмите товар, и он ляжет в чек'**
  String get liveNextSale;

  /// No description provided for @liveNextList.
  ///
  /// In ru, this message translates to:
  /// **'После снимка камера покажет список найденного — его можно поправить'**
  String get liveNextList;

  /// No description provided for @scanCodesHint.
  ///
  /// In ru, this message translates to:
  /// **'Наведите рамку на штрихкод — код запишется сам. Затем нажмите «Готово»'**
  String get scanCodesHint;

  /// No description provided for @weighNext.
  ///
  /// In ru, this message translates to:
  /// **'Камера узнает товар, прочитает вес и добавит в чек'**
  String get weighNext;

  /// No description provided for @weighManualBtn.
  ///
  /// In ru, this message translates to:
  /// **'Без камеры — выбрать товар и ввести вес'**
  String get weighManualBtn;

  /// No description provided for @peEdit.
  ///
  /// In ru, this message translates to:
  /// **'Редактировать товар'**
  String get peEdit;

  /// No description provided for @peName.
  ///
  /// In ru, this message translates to:
  /// **'Название'**
  String get peName;

  /// No description provided for @peMinQty.
  ///
  /// In ru, this message translates to:
  /// **'Минимальный остаток'**
  String get peMinQty;

  /// No description provided for @peMinQtyHint.
  ///
  /// In ru, this message translates to:
  /// **'Меньше — товар попадёт в «Заканчивается»'**
  String get peMinQtyHint;

  /// No description provided for @peStock.
  ///
  /// In ru, this message translates to:
  /// **'Остаток'**
  String get peStock;

  /// No description provided for @peStockHint.
  ///
  /// In ru, this message translates to:
  /// **'Остаток меняется только документом — приходом, списанием или ревизией с причиной, как на ПК. Так не бывает расхождений.'**
  String get peStockHint;

  /// No description provided for @peIncome.
  ///
  /// In ru, this message translates to:
  /// **'Приход'**
  String get peIncome;

  /// No description provided for @peWriteOff.
  ///
  /// In ru, this message translates to:
  /// **'Списание'**
  String get peWriteOff;

  /// No description provided for @peRecount.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия'**
  String get peRecount;

  /// No description provided for @peQtyIn.
  ///
  /// In ru, this message translates to:
  /// **'Сколько пришло'**
  String get peQtyIn;

  /// No description provided for @peQtyOut.
  ///
  /// In ru, this message translates to:
  /// **'Сколько списать'**
  String get peQtyOut;

  /// No description provided for @peQtyFact.
  ///
  /// In ru, this message translates to:
  /// **'Сколько на самом деле'**
  String get peQtyFact;

  /// No description provided for @peReason.
  ///
  /// In ru, this message translates to:
  /// **'Причина'**
  String get peReason;

  /// No description provided for @peReasonNeed.
  ///
  /// In ru, this message translates to:
  /// **'Укажите причину.'**
  String get peReasonNeed;

  /// No description provided for @peReasonExpired.
  ///
  /// In ru, this message translates to:
  /// **'Просрочка'**
  String get peReasonExpired;

  /// No description provided for @peReasonDefect.
  ///
  /// In ru, this message translates to:
  /// **'Брак'**
  String get peReasonDefect;

  /// No description provided for @peReasonSpoiled.
  ///
  /// In ru, this message translates to:
  /// **'Порча'**
  String get peReasonSpoiled;

  /// No description provided for @peReasonTheft.
  ///
  /// In ru, this message translates to:
  /// **'Кража'**
  String get peReasonTheft;

  /// No description provided for @peReasonOther.
  ///
  /// In ru, this message translates to:
  /// **'Другое'**
  String get peReasonOther;

  /// No description provided for @peReasonSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Поставка'**
  String get peReasonSupplier;

  /// No description provided for @peReasonCount.
  ///
  /// In ru, this message translates to:
  /// **'Пересчёт'**
  String get peReasonCount;

  /// No description provided for @peApply.
  ///
  /// In ru, this message translates to:
  /// **'Провести'**
  String get peApply;

  /// No description provided for @peStockDone.
  ///
  /// In ru, this message translates to:
  /// **'Остаток: {from} → {to}'**
  String peStockDone(String from, String to);

  /// No description provided for @peStockSame.
  ///
  /// In ru, this message translates to:
  /// **'Остаток уже {qty} — ничего не изменено.'**
  String peStockSame(String qty);

  /// No description provided for @peStockQueued.
  ///
  /// In ru, this message translates to:
  /// **'Документ создан, но не проведён (связи не было). Пересчитайте и проведите заново.'**
  String get peStockQueued;

  /// No description provided for @peStockOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — остаток не получен, ничего не изменено.'**
  String get peStockOffline;

  /// No description provided for @peStockBelowZero.
  ///
  /// In ru, this message translates to:
  /// **'Списать больше остатка нельзя (есть {qty}).'**
  String peStockBelowZero(String qty);

  /// No description provided for @peSaved.
  ///
  /// In ru, this message translates to:
  /// **'Товар сохранён.'**
  String get peSaved;

  /// No description provided for @peNoChanges.
  ///
  /// In ru, this message translates to:
  /// **'Изменений нет.'**
  String get peNoChanges;

  /// No description provided for @pePriceRestored.
  ///
  /// In ru, this message translates to:
  /// **'Сервер пересчитал цену продажи по наценке — введённая цена {price} возвращена.'**
  String pePriceRestored(String price);

  /// No description provided for @pePriceLocked.
  ///
  /// In ru, this message translates to:
  /// **'Цены меняет сотрудник с правом «Изменение цены».'**
  String get pePriceLocked;

  /// No description provided for @peLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Карточка товара не загружена с сервера — править можно при связи.'**
  String get peLoadFailed;

  /// No description provided for @peNameNeed.
  ///
  /// In ru, this message translates to:
  /// **'Введите название.'**
  String get peNameNeed;

  /// No description provided for @peBarcodeTaken.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже у товара «{name}».'**
  String peBarcodeTaken(String code, String name);

  /// No description provided for @peBarcodeTwice.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} указан дважды.'**
  String peBarcodeTwice(String code);

  /// No description provided for @peScan.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать'**
  String get peScan;

  /// No description provided for @bcGenTooltip.
  ///
  /// In ru, this message translates to:
  /// **'Сгенерировать штрихкод'**
  String get bcGenTooltip;

  /// No description provided for @bcGenReplace.
  ///
  /// In ru, this message translates to:
  /// **'Заменить текущий штрихкод новым?'**
  String get bcGenReplace;

  /// No description provided for @bcGenDo.
  ///
  /// In ru, this message translates to:
  /// **'Сгенерировать'**
  String get bcGenDo;

  /// No description provided for @pePackQty.
  ///
  /// In ru, this message translates to:
  /// **'в упаковке {qty}'**
  String pePackQty(String qty);

  /// No description provided for @peNoAccess.
  ///
  /// In ru, this message translates to:
  /// **'Править товар может сотрудник с правом «Склад» или администратор.'**
  String get peNoAccess;

  /// No description provided for @smartNoLink.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — ничего не проведено. Список остался на экране, повторите, когда появится интернет.'**
  String get smartNoLink;

  /// No description provided for @smartPartial.
  ///
  /// In ru, this message translates to:
  /// **'Проведено {done} из {total}, не проведено {left} — нажмите «Загрузить» ещё раз: проведённое не прибавится повторно.'**
  String smartPartial(int done, int total, int left);

  /// No description provided for @smartPendingReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Прошлый приход поставщику остался без ответа — сначала повторите его через «В приёмку с поставщиком», иначе остаток может прибавиться дважды.'**
  String get smartPendingReceipt;

  /// No description provided for @smartPendingStock.
  ///
  /// In ru, this message translates to:
  /// **'Для части строк нет ответа сервера — сначала нажмите «Загрузить» ещё раз: так остаток не задвоится.'**
  String get smartPendingStock;

  /// No description provided for @smartRowLocked.
  ///
  /// In ru, this message translates to:
  /// **'Строка уже отправлена на сервер — товар и название менять нельзя, повторите отправку.'**
  String get smartRowLocked;

  /// No description provided for @smartRowRejected.
  ///
  /// In ru, this message translates to:
  /// **'Отклонено: {reason}'**
  String smartRowRejected(String reason);

  /// No description provided for @smartRowUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Нет ответа сервера — повторите: остаток не задвоится.'**
  String get smartRowUnknown;

  /// No description provided for @payDebtLeft.
  ///
  /// In ru, this message translates to:
  /// **'Останется долга: {sum}'**
  String payDebtLeft(String sum);

  /// No description provided for @debtReceiptTitle.
  ///
  /// In ru, this message translates to:
  /// **'Квитанция об оплате долга'**
  String get debtReceiptTitle;

  /// No description provided for @returnsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Возвраты'**
  String get returnsTitle;

  /// No description provided for @shDebtPayments.
  ///
  /// In ru, this message translates to:
  /// **'Оплата долгов'**
  String get shDebtPayments;

  /// No description provided for @shDebtPrepay.
  ///
  /// In ru, this message translates to:
  /// **'Предоплата по долгу'**
  String get shDebtPrepay;

  /// No description provided for @exitPressAgain.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите ещё раз, чтобы выйти'**
  String get exitPressAgain;

  /// No description provided for @createProductWithCode.
  ///
  /// In ru, this message translates to:
  /// **'Создать товар с этим кодом'**
  String get createProductWithCode;

  /// No description provided for @printLabel.
  ///
  /// In ru, this message translates to:
  /// **'Напечатать этикетку'**
  String get printLabel;

  /// No description provided for @openingCashField.
  ///
  /// In ru, this message translates to:
  /// **'Сумма в кассе на начало смены'**
  String get openingCashField;

  /// No description provided for @advisorGreeting.
  ///
  /// In ru, this message translates to:
  /// **'Здравствуйте! Я Нур Советник. Спросите о продажах, долгах или остатках — отвечу по данным вашего магазина.'**
  String get advisorGreeting;

  /// No description provided for @a11yBack.
  ///
  /// In ru, this message translates to:
  /// **'Назад'**
  String get a11yBack;

  /// No description provided for @a11yShowPassword.
  ///
  /// In ru, this message translates to:
  /// **'Показать пароль'**
  String get a11yShowPassword;

  /// No description provided for @a11yHidePassword.
  ///
  /// In ru, this message translates to:
  /// **'Скрыть пароль'**
  String get a11yHidePassword;

  /// No description provided for @a11yScanner.
  ///
  /// In ru, this message translates to:
  /// **'Сканер'**
  String get a11yScanner;

  /// No description provided for @a11yCallAi.
  ///
  /// In ru, this message translates to:
  /// **'Позвонить ИИ'**
  String get a11yCallAi;

  /// No description provided for @stockNone.
  ///
  /// In ru, this message translates to:
  /// **'нет'**
  String get stockNone;

  /// No description provided for @cartEmptyHint.
  ///
  /// In ru, this message translates to:
  /// **'Добавьте товар: найдите, отсканируйте или нажмите плитку'**
  String get cartEmptyHint;

  /// No description provided for @toProductsBtn.
  ///
  /// In ru, this message translates to:
  /// **'К товарам'**
  String get toProductsBtn;

  /// No description provided for @closeBtn.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть'**
  String get closeBtn;

  /// No description provided for @clientDebtLine.
  ///
  /// In ru, this message translates to:
  /// **'Долг: {sum} сом'**
  String clientDebtLine(String sum);

  /// No description provided for @apiNoToken.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не вернул токен.'**
  String get apiNoToken;

  /// No description provided for @apiSessionExpired.
  ///
  /// In ru, this message translates to:
  /// **'Сессия истекла — войдите снова.'**
  String get apiSessionExpired;

  /// No description provided for @apiTimeout.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не ответил вовремя.'**
  String get apiTimeout;

  /// No description provided for @apiNoConnection.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером.'**
  String get apiNoConnection;

  /// No description provided for @apiServerError.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка сервера {code}.'**
  String apiServerError(String code);

  /// No description provided for @apiNetworkError.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка сети.'**
  String get apiNetworkError;

  /// No description provided for @adminNoLink.
  ///
  /// In ru, this message translates to:
  /// **'нет связи'**
  String get adminNoLink;

  /// No description provided for @printLabelAsk.
  ///
  /// In ru, this message translates to:
  /// **'Напечатать этикетку для «{name}»? Штрихкод {code}'**
  String printLabelAsk(String name, String code);

  /// No description provided for @notNow.
  ///
  /// In ru, this message translates to:
  /// **'Не сейчас'**
  String get notNow;

  /// No description provided for @bcGenTaken.
  ///
  /// In ru, this message translates to:
  /// **'Этот код уже занят на сервере — выдан новый.'**
  String get bcGenTaken;

  /// No description provided for @tapePrint.
  ///
  /// In ru, this message translates to:
  /// **'Печать'**
  String get tapePrint;

  /// No description provided for @tapeSend.
  ///
  /// In ru, this message translates to:
  /// **'Отправить'**
  String get tapeSend;

  /// No description provided for @zReport.
  ///
  /// In ru, this message translates to:
  /// **'Z-итог смены'**
  String get zReport;

  /// No description provided for @xReportNote.
  ///
  /// In ru, this message translates to:
  /// **'X-отчёт — промежуточный: смена не закрыта.'**
  String get xReportNote;

  /// No description provided for @shSalesBlock.
  ///
  /// In ru, this message translates to:
  /// **'Продажи'**
  String get shSalesBlock;

  /// No description provided for @shCashBlock.
  ///
  /// In ru, this message translates to:
  /// **'Деньги в кассе'**
  String get shCashBlock;

  /// No description provided for @shPrepayIncluded.
  ///
  /// In ru, this message translates to:
  /// **'в наличных/безнале — предоплата по долгу'**
  String get shPrepayIncluded;

  /// No description provided for @shReturnsUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Возвраты смены не загружены — нет связи.'**
  String get shReturnsUnknown;

  /// No description provided for @shReturnsPartial.
  ///
  /// In ru, this message translates to:
  /// **'Частично: {n, plural, one{{n} возврат} few{{n} возврата} many{{n} возвратов} other{{n} возврата}} без кассира в ответе сервера — не учтено. Сверьте на сайте.'**
  String shReturnsPartial(int n);

  /// No description provided for @returnsCountN.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} возврат} few{{n} возврата} many{{n} возвратов} other{{n} возврата}}'**
  String returnsCountN(int n);

  /// No description provided for @shReturnsCash.
  ///
  /// In ru, this message translates to:
  /// **'Возвраты наличными'**
  String get shReturnsCash;

  /// No description provided for @shCalcRow.
  ///
  /// In ru, this message translates to:
  /// **'Расчёт по строкам'**
  String get shCalcRow;

  /// No description provided for @shMismatch.
  ///
  /// In ru, this message translates to:
  /// **'Расчёт по строкам расходится с сервером на {sum} сом — полагайтесь на число сервера.'**
  String shMismatch(String sum);

  /// No description provided for @shNoSplit.
  ///
  /// In ru, this message translates to:
  /// **'Разбивка по возвратам и оплате долгов недоступна — «Должно быть в кассе» взято с сервера.'**
  String get shNoSplit;

  /// No description provided for @shPartial.
  ///
  /// In ru, this message translates to:
  /// **'Часть данных не загрузилась (нет связи) — обновите экран.'**
  String get shPartial;

  /// No description provided for @debtReceiptBefore.
  ///
  /// In ru, this message translates to:
  /// **'Долг до оплаты'**
  String get debtReceiptBefore;

  /// No description provided for @debtReceiptMethod.
  ///
  /// In ru, this message translates to:
  /// **'Способ оплаты'**
  String get debtReceiptMethod;

  /// No description provided for @debtReceiptAccepted.
  ///
  /// In ru, this message translates to:
  /// **'Принято'**
  String get debtReceiptAccepted;

  /// No description provided for @debtReceiptCleared.
  ///
  /// In ru, this message translates to:
  /// **'Долг погашен полностью.'**
  String get debtReceiptCleared;

  /// No description provided for @debtReceiptAcceptedLine.
  ///
  /// In ru, this message translates to:
  /// **'Принято {sum}, остаток {left}'**
  String debtReceiptAcceptedLine(String sum, String left);

  /// No description provided for @returnReasonTitle.
  ///
  /// In ru, this message translates to:
  /// **'Причина возврата (необязательно)'**
  String get returnReasonTitle;

  /// No description provided for @returnReasonLabelShort.
  ///
  /// In ru, this message translates to:
  /// **'Причина'**
  String get returnReasonLabelShort;

  /// No description provided for @returnReasonDefect.
  ///
  /// In ru, this message translates to:
  /// **'Брак'**
  String get returnReasonDefect;

  /// No description provided for @returnReasonNotFit.
  ///
  /// In ru, this message translates to:
  /// **'Не подошёл'**
  String get returnReasonNotFit;

  /// No description provided for @returnReasonCashier.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка кассира'**
  String get returnReasonCashier;

  /// No description provided for @listCachedNote.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи — показан последний сохранённый список.'**
  String get listCachedNote;

  /// No description provided for @checksLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить чеки'**
  String get checksLoadFailed;

  /// No description provided for @debtsLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить долги'**
  String get debtsLoadFailed;

  /// No description provided for @callMinimize.
  ///
  /// In ru, this message translates to:
  /// **'Свернуть'**
  String get callMinimize;

  /// No description provided for @callAiListens.
  ///
  /// In ru, this message translates to:
  /// **'ИИ слушает'**
  String get callAiListens;

  /// No description provided for @callInterrupted.
  ///
  /// In ru, this message translates to:
  /// **'Перебили — слушаю'**
  String get callInterrupted;

  /// No description provided for @callExtend.
  ///
  /// In ru, this message translates to:
  /// **'Ещё 10 минут'**
  String get callExtend;

  /// No description provided for @callExtended.
  ///
  /// In ru, this message translates to:
  /// **'Звонок продлён на 10 минут'**
  String get callExtended;

  /// No description provided for @callNoLink.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с ИИ'**
  String get callNoLink;

  /// No description provided for @callNoLinkWork.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с ИИ, работайте на экране'**
  String get callNoLinkWork;

  /// No description provided for @callNoLinkEnds.
  ///
  /// In ru, this message translates to:
  /// **'Завершится через {n} с, если связь не вернётся'**
  String callNoLinkEnds(int n);

  /// No description provided for @callNoLinkHelp.
  ///
  /// In ru, this message translates to:
  /// **'Корзина, поиск и склад работают без ИИ.'**
  String get callNoLinkHelp;

  /// No description provided for @callSlowServer.
  ///
  /// In ru, this message translates to:
  /// **'Сервер отвечает медленно…'**
  String get callSlowServer;

  /// No description provided for @callStillLoading.
  ///
  /// In ru, this message translates to:
  /// **'Данные ещё грузятся — скажу, когда придут'**
  String get callStillLoading;

  /// No description provided for @callSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу…'**
  String get callSearching;

  /// No description provided for @callSpeakingShort.
  ///
  /// In ru, this message translates to:
  /// **'Говорю…'**
  String get callSpeakingShort;

  /// No description provided for @callHush.
  ///
  /// In ru, this message translates to:
  /// **'Замолчи'**
  String get callHush;

  /// No description provided for @callOpenFull.
  ///
  /// In ru, this message translates to:
  /// **'Звонок с Нур Советником — развернуть; удержание — «Замолчи»'**
  String get callOpenFull;

  /// No description provided for @aiSays.
  ///
  /// In ru, this message translates to:
  /// **'ИИ: {text}'**
  String aiSays(String text);

  /// No description provided for @aiUndo.
  ///
  /// In ru, this message translates to:
  /// **'Отменить'**
  String get aiUndo;

  /// No description provided for @aiCantUndo.
  ///
  /// In ru, this message translates to:
  /// **'отменить нельзя'**
  String get aiCantUndo;

  /// No description provided for @aiPickTitle.
  ///
  /// In ru, this message translates to:
  /// **'Какой вариант?'**
  String get aiPickTitle;

  /// No description provided for @aiAmbiguousHint.
  ///
  /// In ru, this message translates to:
  /// **'Скажите номер или нажмите'**
  String get aiAmbiguousHint;

  /// No description provided for @aiNotThat.
  ///
  /// In ru, this message translates to:
  /// **'Не то'**
  String get aiNotThat;

  /// No description provided for @aiYesNumber.
  ///
  /// In ru, this message translates to:
  /// **'Да, {num}'**
  String aiYesNumber(String num);

  /// No description provided for @aiNoRepeat.
  ///
  /// In ru, this message translates to:
  /// **'Нет, скажу снова'**
  String get aiNoRepeat;

  /// No description provided for @aiConfirmDo.
  ///
  /// In ru, this message translates to:
  /// **'Сделать: {what}'**
  String aiConfirmDo(String what);

  /// No description provided for @aiDo.
  ///
  /// In ru, this message translates to:
  /// **'Сделать'**
  String get aiDo;

  /// No description provided for @aiDont.
  ///
  /// In ru, this message translates to:
  /// **'Не надо'**
  String get aiDont;

  /// No description provided for @aiOrSayYes.
  ///
  /// In ru, this message translates to:
  /// **'или скажите «да»'**
  String get aiOrSayYes;

  /// No description provided for @aiModeAskMoney.
  ///
  /// In ru, this message translates to:
  /// **'Спрашивать перед деньгами'**
  String get aiModeAskMoney;

  /// No description provided for @aiWhatPay.
  ///
  /// In ru, this message translates to:
  /// **'оплата'**
  String get aiWhatPay;

  /// No description provided for @aiWhatReturn.
  ///
  /// In ru, this message translates to:
  /// **'возврат'**
  String get aiWhatReturn;

  /// No description provided for @aiWhatReceive.
  ///
  /// In ru, this message translates to:
  /// **'проведение прихода'**
  String get aiWhatReceive;

  /// No description provided for @aiWhatWriteOff.
  ///
  /// In ru, this message translates to:
  /// **'списание'**
  String get aiWhatWriteOff;

  /// No description provided for @aiWhatCount.
  ///
  /// In ru, this message translates to:
  /// **'ревизия'**
  String get aiWhatCount;

  /// No description provided for @aiWhatCloseShift.
  ///
  /// In ru, this message translates to:
  /// **'закрытие смены'**
  String get aiWhatCloseShift;

  /// No description provided for @aiWhatSalary.
  ///
  /// In ru, this message translates to:
  /// **'выплата сотруднику'**
  String get aiWhatSalary;

  /// No description provided for @aiWhatDebt.
  ///
  /// In ru, this message translates to:
  /// **'погашение долга'**
  String get aiWhatDebt;

  /// No description provided for @aiWhatDelete.
  ///
  /// In ru, this message translates to:
  /// **'удаление товара'**
  String get aiWhatDelete;

  /// No description provided for @aiWhatPrice.
  ///
  /// In ru, this message translates to:
  /// **'смена цены'**
  String get aiWhatPrice;

  /// No description provided for @aiWhatCash.
  ///
  /// In ru, this message translates to:
  /// **'внесение или изъятие из кассы'**
  String get aiWhatCash;

  /// No description provided for @aiWhatOther.
  ///
  /// In ru, this message translates to:
  /// **'действие'**
  String get aiWhatOther;

  /// No description provided for @tblBigger.
  ///
  /// In ru, this message translates to:
  /// **'Крупнее'**
  String get tblBigger;

  /// No description provided for @tblSmaller.
  ///
  /// In ru, this message translates to:
  /// **'Мельче'**
  String get tblSmaller;

  /// No description provided for @tblToChat.
  ///
  /// In ru, this message translates to:
  /// **'В чат'**
  String get tblToChat;

  /// No description provided for @tblPdf.
  ///
  /// In ru, this message translates to:
  /// **'PDF'**
  String get tblPdf;

  /// No description provided for @tblShare.
  ///
  /// In ru, this message translates to:
  /// **'Поделиться'**
  String get tblShare;

  /// No description provided for @tblPin.
  ///
  /// In ru, this message translates to:
  /// **'Закрепить'**
  String get tblPin;

  /// No description provided for @tblPinned.
  ///
  /// In ru, this message translates to:
  /// **'Закреплено'**
  String get tblPinned;

  /// No description provided for @tblMore.
  ///
  /// In ru, this message translates to:
  /// **'Показать ещё {n}'**
  String tblMore(int n);

  /// No description provided for @tblMoreLeft.
  ///
  /// In ru, this message translates to:
  /// **'осталось {n}'**
  String tblMoreLeft(int n);

  /// No description provided for @tblAllShown.
  ///
  /// In ru, this message translates to:
  /// **'Все строки показаны'**
  String get tblAllShown;

  /// No description provided for @tblSource.
  ///
  /// In ru, this message translates to:
  /// **'данные программы · {source} · {time}'**
  String tblSource(String source, String time);

  /// No description provided for @tblEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Пока пусто'**
  String get tblEmpty;

  /// No description provided for @tblEmptyFilter.
  ///
  /// In ru, this message translates to:
  /// **'По запросу «{q}» ничего не нашлось'**
  String tblEmptyFilter(String q);

  /// No description provided for @tblClearFilter.
  ///
  /// In ru, this message translates to:
  /// **'Снять фильтр'**
  String get tblClearFilter;

  /// No description provided for @tblOpenObject.
  ///
  /// In ru, this message translates to:
  /// **'Открыть'**
  String get tblOpenObject;

  /// No description provided for @tblRowsN.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} строка} few{{n} строки} many{{n} строк} other{{n} строки}}'**
  String tblRowsN(int n);

  /// No description provided for @tblPrev.
  ///
  /// In ru, this message translates to:
  /// **'Предыдущая таблица'**
  String get tblPrev;

  /// No description provided for @tblNext.
  ///
  /// In ru, this message translates to:
  /// **'Следующая таблица'**
  String get tblNext;

  /// No description provided for @tblCollapse.
  ///
  /// In ru, this message translates to:
  /// **'Свернуть панель'**
  String get tblCollapse;

  /// No description provided for @tblClose.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть таблицу'**
  String get tblClose;

  /// No description provided for @tblSentChat.
  ///
  /// In ru, this message translates to:
  /// **'Таблица добавлена в чат'**
  String get tblSentChat;

  /// No description provided for @tblPdfFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось сделать PDF'**
  String get tblPdfFailed;

  /// No description provided for @vcCamera.
  ///
  /// In ru, this message translates to:
  /// **'Камера'**
  String get vcCamera;

  /// No description provided for @vcCameraOn.
  ///
  /// In ru, this message translates to:
  /// **'Камера вкл.'**
  String get vcCameraOn;

  /// No description provided for @vcCameraOff.
  ///
  /// In ru, this message translates to:
  /// **'Камера выкл.'**
  String get vcCameraOff;

  /// No description provided for @vcSwitchCamera.
  ///
  /// In ru, this message translates to:
  /// **'Другая камера'**
  String get vcSwitchCamera;

  /// No description provided for @vcTorch.
  ///
  /// In ru, this message translates to:
  /// **'Фонарик'**
  String get vcTorch;

  /// No description provided for @vcRecording.
  ///
  /// In ru, this message translates to:
  /// **'Камера'**
  String get vcRecording;

  /// No description provided for @vcAiSees.
  ///
  /// In ru, this message translates to:
  /// **'ИИ видит'**
  String get vcAiSees;

  /// No description provided for @vcEconomy.
  ///
  /// In ru, this message translates to:
  /// **'Экономия трафика'**
  String get vcEconomy;

  /// No description provided for @vcEconomyHint.
  ///
  /// In ru, this message translates to:
  /// **'1 кадр в 3 секунды и только когда вы говорите'**
  String get vcEconomyHint;

  /// No description provided for @vcStarting.
  ///
  /// In ru, this message translates to:
  /// **'Включаю камеру…'**
  String get vcStarting;

  /// No description provided for @vcSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу в каталоге…'**
  String get vcSearching;

  /// No description provided for @vcWhatIsIt.
  ///
  /// In ru, this message translates to:
  /// **'Что это?'**
  String get vcWhatIsIt;

  /// No description provided for @vcInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Накладная'**
  String get vcInvoice;

  /// No description provided for @vcShelf.
  ///
  /// In ru, this message translates to:
  /// **'Полка'**
  String get vcShelf;

  /// No description provided for @vcPriceTag.
  ///
  /// In ru, this message translates to:
  /// **'Ценник'**
  String get vcPriceTag;

  /// No description provided for @wizAddProduct.
  ///
  /// In ru, this message translates to:
  /// **'Добавить товар'**
  String get wizAddProduct;

  /// No description provided for @wizTitle.
  ///
  /// In ru, this message translates to:
  /// **'Добавление товара'**
  String get wizTitle;

  /// No description provided for @wizSlotFront.
  ///
  /// In ru, this message translates to:
  /// **'Спереди'**
  String get wizSlotFront;

  /// No description provided for @wizSlotBack.
  ///
  /// In ru, this message translates to:
  /// **'Сзади'**
  String get wizSlotBack;

  /// No description provided for @wizSlotSide.
  ///
  /// In ru, this message translates to:
  /// **'Сбоку'**
  String get wizSlotSide;

  /// No description provided for @wizSlotCode.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод'**
  String get wizSlotCode;

  /// No description provided for @wizShootSide.
  ///
  /// In ru, this message translates to:
  /// **'Снять: {side}'**
  String wizShootSide(String side);

  /// No description provided for @wizCreate.
  ///
  /// In ru, this message translates to:
  /// **'Создать товар'**
  String get wizCreate;

  /// No description provided for @wizDraft.
  ///
  /// In ru, this message translates to:
  /// **'«{name}» · {price} сом'**
  String wizDraft(String name, String price);

  /// No description provided for @wizHint.
  ///
  /// In ru, this message translates to:
  /// **'Скажите «готово» или нажмите «Снять»'**
  String get wizHint;

  /// No description provided for @wizDuplicate.
  ///
  /// In ru, this message translates to:
  /// **'Уже есть: «{name}»'**
  String wizDuplicate(String name);

  /// No description provided for @wizPhotoAlt.
  ///
  /// In ru, this message translates to:
  /// **'Снимок: {side}'**
  String wizPhotoAlt(String side);

  /// No description provided for @wizEnterCode.
  ///
  /// In ru, this message translates to:
  /// **'Ввести штрихкод'**
  String get wizEnterCode;

  /// No description provided for @wizEnterCodeHint.
  ///
  /// In ru, this message translates to:
  /// **'Отсканируйте сканером или введите цифры'**
  String get wizEnterCodeHint;

  /// No description provided for @vcCardProduct.
  ///
  /// In ru, this message translates to:
  /// **'Товар'**
  String get vcCardProduct;

  /// No description provided for @vcNotFound.
  ///
  /// In ru, this message translates to:
  /// **'В каталоге не нашёл. Поднесите ближе или покажите штрихкод'**
  String get vcNotFound;

  /// No description provided for @vcExact.
  ///
  /// In ru, this message translates to:
  /// **'точно'**
  String get vcExact;

  /// No description provided for @vcByBarcode.
  ///
  /// In ru, this message translates to:
  /// **'штрихкод'**
  String get vcByBarcode;

  /// No description provided for @vcByPhoto.
  ///
  /// In ru, this message translates to:
  /// **'по фото'**
  String get vcByPhoto;

  /// No description provided for @vcLooksLike.
  ///
  /// In ru, this message translates to:
  /// **'Похоже на:'**
  String get vcLooksLike;

  /// No description provided for @vcPickHint.
  ///
  /// In ru, this message translates to:
  /// **'нажмите, чтобы выбрать'**
  String get vcPickHint;

  /// No description provided for @vcPrice.
  ///
  /// In ru, this message translates to:
  /// **'Цена: {sum} сом'**
  String vcPrice(String sum);

  /// No description provided for @vcStock.
  ///
  /// In ru, this message translates to:
  /// **'Остаток: {qty}'**
  String vcStock(String qty);

  /// No description provided for @vcInvoiceSummary.
  ///
  /// In ru, this message translates to:
  /// **'Строк: {n} · в каталоге: {known} · новых: {fresh}'**
  String vcInvoiceSummary(int n, int known, int fresh);

  /// No description provided for @vcOpenReceive.
  ///
  /// In ru, this message translates to:
  /// **'Открыть приход ({n})'**
  String vcOpenReceive(int n);

  /// No description provided for @vcReceiveEndsCall.
  ///
  /// In ru, this message translates to:
  /// **'Звонок завершится, разговор сохранится в чате'**
  String get vcReceiveEndsCall;

  /// No description provided for @vcNewItemsHint.
  ///
  /// In ru, this message translates to:
  /// **'Новых товаров нет в каталоге — заведите их через «Склад → Накладная»'**
  String get vcNewItemsHint;

  /// No description provided for @vcNoProcure.
  ///
  /// In ru, this message translates to:
  /// **'Приход проводит администратор'**
  String get vcNoProcure;

  /// No description provided for @vcShelfHint.
  ///
  /// In ru, this message translates to:
  /// **'ИИ считает на глаз — перепроверьте перед ревизией'**
  String get vcShelfHint;

  /// No description provided for @vcShelfCols.
  ///
  /// In ru, this message translates to:
  /// **'видно · в программе'**
  String get vcShelfCols;

  /// No description provided for @vcShelfThing.
  ///
  /// In ru, this message translates to:
  /// **'товар'**
  String get vcShelfThing;

  /// No description provided for @vcOnTag.
  ///
  /// In ru, this message translates to:
  /// **'На ценнике'**
  String get vcOnTag;

  /// No description provided for @vcInProgram.
  ///
  /// In ru, this message translates to:
  /// **'В программе'**
  String get vcInProgram;

  /// No description provided for @vcTagMismatch.
  ///
  /// In ru, this message translates to:
  /// **'На ценнике {tag} сом, в программе {sum} сом — не совпадает'**
  String vcTagMismatch(String tag, String sum);

  /// No description provided for @vcTagOk.
  ///
  /// In ru, this message translates to:
  /// **'Цена на ценнике совпадает с программой'**
  String get vcTagOk;

  /// No description provided for @vcTagFixHint.
  ///
  /// In ru, this message translates to:
  /// **'Цену здесь не правим — через карточку товара'**
  String get vcTagFixHint;

  /// No description provided for @vcMoreLines.
  ///
  /// In ru, this message translates to:
  /// **'ещё {n} строк'**
  String vcMoreLines(int n);

  /// No description provided for @vcNewTag.
  ///
  /// In ru, this message translates to:
  /// **'новый'**
  String get vcNewTag;

  /// No description provided for @vcConsentTitle.
  ///
  /// In ru, this message translates to:
  /// **'Включить камеру в разговоре?'**
  String get vcConsentTitle;

  /// No description provided for @vcConsentBody.
  ///
  /// In ru, this message translates to:
  /// **'Пока камера включена, кадры (примерно 1 в секунду) уходят в Google Gemini по ключу ИИ вашего магазина. Они не сохраняются ни на телефоне, ни в NurCRM — в чате останется только текст разговора. На бесплатном ключе Google может использовать данные для улучшения своих моделей. Не показывайте лица покупателей, банковские карты и чужие документы.'**
  String get vcConsentBody;

  /// No description provided for @vcConsentPtSends.
  ///
  /// In ru, this message translates to:
  /// **'Пока камера включена, кадры (примерно 1 в секунду) уходят в Google Gemini по ключу ИИ вашего магазина.'**
  String get vcConsentPtSends;

  /// No description provided for @vcConsentPtSaved.
  ///
  /// In ru, this message translates to:
  /// **'Они не сохраняются ни на телефоне, ни в NurCRM — в чате останется только текст разговора.'**
  String get vcConsentPtSaved;

  /// No description provided for @vcConsentPtFree.
  ///
  /// In ru, this message translates to:
  /// **'На бесплатном ключе Google может использовать данные для улучшения своих моделей.'**
  String get vcConsentPtFree;

  /// No description provided for @vcConsentPtWarn.
  ///
  /// In ru, this message translates to:
  /// **'Не показывайте лица покупателей, банковские карты и чужие документы.'**
  String get vcConsentPtWarn;

  /// No description provided for @vcConsentAgree.
  ///
  /// In ru, this message translates to:
  /// **'Включить камеру'**
  String get vcConsentAgree;

  /// No description provided for @vcConsentLater.
  ///
  /// In ru, this message translates to:
  /// **'Не сейчас'**
  String get vcConsentLater;

  /// No description provided for @vcCost.
  ///
  /// In ru, this message translates to:
  /// **'Видеозвонок длится до {n} мин и расходует лимит ключа ИИ в несколько раз быстрее голосового'**
  String vcCost(int n);

  /// No description provided for @aiAccTitle.
  ///
  /// In ru, this message translates to:
  /// **'Доступ к ИИ'**
  String get aiAccTitle;

  /// No description provided for @aiAccSection.
  ///
  /// In ru, this message translates to:
  /// **'Кому разрешён ИИ'**
  String get aiAccSection;

  /// No description provided for @aiAccLimitInfo.
  ///
  /// In ru, this message translates to:
  /// **'Бесплатный лимит ИИ (Google Gemini) общий на весь проект: запросов в минуту и в день мало. Поэтому ИИ — Нур Советник, звонок, умная камера, накладная по фото, весы по виду — могут использовать не больше {n} сотрудников магазина. Выберите, кому разрешить.'**
  String aiAccLimitInfo(int n);

  /// No description provided for @aiAccCounter.
  ///
  /// In ru, this message translates to:
  /// **'{a} из {b}'**
  String aiAccCounter(int a, int b);

  /// No description provided for @aiAccLimitReached.
  ///
  /// In ru, this message translates to:
  /// **'Можно выбрать не больше {n} сотрудников. Чтобы дать доступ другому, сначала снимите галочку с кого-то из выбранных.'**
  String aiAccLimitReached(int n);

  /// No description provided for @aiAccDenied.
  ///
  /// In ru, this message translates to:
  /// **'ИИ доступен только {n} сотрудникам магазина: {names}. Обратитесь к владельцу.'**
  String aiAccDenied(int n, String names);

  /// No description provided for @aiAccDeniedNone.
  ///
  /// In ru, this message translates to:
  /// **'ИИ в магазине сейчас выключен для всех сотрудников. Обратитесь к владельцу.'**
  String get aiAccDeniedNone;

  /// No description provided for @aiAccRecommend.
  ///
  /// In ru, this message translates to:
  /// **'Рекомендуем ограничить ИИ двумя сотрудниками (общий бесплатный лимит)'**
  String get aiAccRecommend;

  /// No description provided for @aiAccConfigure.
  ///
  /// In ru, this message translates to:
  /// **'Настроить'**
  String get aiAccConfigure;

  /// No description provided for @aiAccSaved.
  ///
  /// In ru, this message translates to:
  /// **'Доступ к ИИ сохранён'**
  String get aiAccSaved;

  /// No description provided for @aiAccOwnerTag.
  ///
  /// In ru, this message translates to:
  /// **'владелец'**
  String get aiAccOwnerTag;

  /// No description provided for @aiAccYouTag.
  ///
  /// In ru, this message translates to:
  /// **'вы'**
  String get aiAccYouTag;

  /// No description provided for @aiAccStaffNotLoaded.
  ///
  /// In ru, this message translates to:
  /// **'Список сотрудников не получен (нет связи?). Показаны только уже выбранные.'**
  String get aiAccStaffNotLoaded;

  /// No description provided for @aiAccNobody.
  ///
  /// In ru, this message translates to:
  /// **'Никто не выбран — ИИ будет выключен для всех сотрудников.'**
  String get aiAccNobody;

  /// No description provided for @aiAccManagerOnly.
  ///
  /// In ru, this message translates to:
  /// **'Список меняет владелец или администратор.'**
  String get aiAccManagerOnly;

  /// No description provided for @aiAccNoticeTitle.
  ///
  /// In ru, this message translates to:
  /// **'ИИ — общий лимит'**
  String get aiAccNoticeTitle;

  /// No description provided for @aiAccNoticeBody.
  ///
  /// In ru, this message translates to:
  /// **'ИИ магазина работает на общем бесплатном лимите Google, поэтому право на него есть не больше чем у {n} сотрудников — у вас оно есть. Не запускайте длинные звонки и лишние запросы без нужды.'**
  String aiAccNoticeBody(int n);

  /// No description provided for @aiAccGotIt.
  ///
  /// In ru, this message translates to:
  /// **'Понятно'**
  String get aiAccGotIt;

  /// No description provided for @aiAccMineYes.
  ///
  /// In ru, this message translates to:
  /// **'У вас есть доступ к ИИ'**
  String get aiAccMineYes;

  /// No description provided for @aiAccMineNo.
  ///
  /// In ru, this message translates to:
  /// **'ИИ вам недоступен — обратитесь к владельцу'**
  String get aiAccMineNo;

  /// No description provided for @aiAccMineOpen.
  ///
  /// In ru, this message translates to:
  /// **'ИИ доступен всем сотрудникам (лимит не задан)'**
  String get aiAccMineOpen;

  /// No description provided for @aiAccNotSet.
  ///
  /// In ru, this message translates to:
  /// **'Не задано — ИИ у всех сотрудников (владельцу и администратору — всегда)'**
  String get aiAccNotSet;

  /// No description provided for @assistantTitle.
  ///
  /// In ru, this message translates to:
  /// **'Помощник'**
  String get assistantTitle;

  /// No description provided for @assistantSub.
  ///
  /// In ru, this message translates to:
  /// **'режим голосового управления'**
  String get assistantSub;

  /// No description provided for @aiModeDo.
  ///
  /// In ru, this message translates to:
  /// **'Выполнять по просьбе'**
  String get aiModeDo;

  /// No description provided for @aiModeDoHint.
  ///
  /// In ru, this message translates to:
  /// **'Открывает экраны, читает, показывает таблицы и делает, что вы попросили — сразу, с итогом вслух и кнопкой «Отменить».'**
  String get aiModeDoHint;

  /// No description provided for @aiModeAskHint.
  ///
  /// In ru, this message translates to:
  /// **'Как по просьбе, но перед оплатой, возвратом, приходом, списанием, ревизией, закрытием смены, выплатой, долгом, удалением и сменой цены — карточка «Сделать».'**
  String get aiModeAskHint;

  /// No description provided for @aiModeWatch.
  ///
  /// In ru, this message translates to:
  /// **'Только смотреть'**
  String get aiModeWatch;

  /// No description provided for @aiModeWatchHint.
  ///
  /// In ru, this message translates to:
  /// **'Только экраны, чтение и таблицы. На просьбу что-то сделать ответит: «В этом режиме я не меняю данные — сделайте на экране или смените режим».'**
  String get aiModeWatchHint;

  /// No description provided for @aiModeDefault.
  ///
  /// In ru, this message translates to:
  /// **'по умолчанию'**
  String get aiModeDefault;

  /// No description provided for @aiModeSofterLocked.
  ///
  /// In ru, this message translates to:
  /// **'Мягче, чем задал владелец — недоступно'**
  String get aiModeSofterLocked;

  /// No description provided for @aiModeOwnerSet.
  ///
  /// In ru, this message translates to:
  /// **'Владелец задал для всех на этом телефоне:'**
  String get aiModeOwnerSet;

  /// No description provided for @aiModeStricterSelf.
  ///
  /// In ru, this message translates to:
  /// **'Для себя можно выбрать строже'**
  String get aiModeStricterSelf;

  /// No description provided for @aiModeNoVoice.
  ///
  /// In ru, this message translates to:
  /// **'Голосом режим не меняется — только здесь'**
  String get aiModeNoVoice;

  /// No description provided for @aiModeAskWhatTitle.
  ///
  /// In ru, this message translates to:
  /// **'Перед чем спросит'**
  String get aiModeAskWhatTitle;

  /// No description provided for @aiModeAskNote.
  ///
  /// In ru, this message translates to:
  /// **'Карточка «Сделать: … сумма …» и одна кнопка — или голосом «да». Двойных подтверждений нет.'**
  String get aiModeAskNote;

  /// No description provided for @aiModeFooter.
  ///
  /// In ru, this message translates to:
  /// **'Права помощника — по роли пользователя'**
  String get aiModeFooter;

  /// No description provided for @aiModeSaved.
  ///
  /// In ru, this message translates to:
  /// **'Режим сохранён'**
  String get aiModeSaved;

  /// No description provided for @aiLogTitle.
  ///
  /// In ru, this message translates to:
  /// **'Действия ИИ'**
  String get aiLogTitle;

  /// No description provided for @aiLogSubAll.
  ///
  /// In ru, this message translates to:
  /// **'все записи телефона'**
  String get aiLogSubAll;

  /// No description provided for @aiLogMoneyOnly.
  ///
  /// In ru, this message translates to:
  /// **'Только деньги'**
  String get aiLogMoneyOnly;

  /// No description provided for @aiLogUndone.
  ///
  /// In ru, this message translates to:
  /// **'Отменённые'**
  String get aiLogUndone;

  /// No description provided for @aiLogByDate.
  ///
  /// In ru, this message translates to:
  /// **'Фильтр по дате'**
  String get aiLogByDate;

  /// No description provided for @dayYesterday.
  ///
  /// In ru, this message translates to:
  /// **'Вчера'**
  String get dayYesterday;

  /// No description provided for @aiLogUndoneAt.
  ///
  /// In ru, this message translates to:
  /// **'отменено {time}'**
  String aiLogUndoneAt(String time);

  /// No description provided for @aiLogCantUndoWriteOff.
  ///
  /// In ru, this message translates to:
  /// **'нельзя отменить · можно списать'**
  String get aiLogCantUndoWriteOff;

  /// No description provided for @aiUndoRequest.
  ///
  /// In ru, this message translates to:
  /// **'отмена — запросом владельцу'**
  String get aiUndoRequest;

  /// No description provided for @aiLogUndoGone.
  ///
  /// In ru, this message translates to:
  /// **'отмена была только в звонке'**
  String get aiLogUndoGone;

  /// No description provided for @aiLogUndoneToast.
  ///
  /// In ru, this message translates to:
  /// **'Отменено: {what}'**
  String aiLogUndoneToast(String what);

  /// No description provided for @aiLogUndoConflict.
  ///
  /// In ru, this message translates to:
  /// **'Уже менялось после ИИ — проверьте на экране'**
  String get aiLogUndoConflict;

  /// No description provided for @aiLogUndoFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось отменить: {what}. Проверьте связь и экран.'**
  String aiLogUndoFailed(String what);

  /// No description provided for @aiLogUndoShift.
  ///
  /// In ru, this message translates to:
  /// **'Отменить нельзя: смена уже закрыта или в кассе меньше денег'**
  String get aiLogUndoShift;

  /// No description provided for @aiLogUndoPartial.
  ///
  /// In ru, this message translates to:
  /// **'Вернули {done} из {total}; остальное менялось после ИИ или не вышло'**
  String aiLogUndoPartial(int done, int total);

  /// No description provided for @aiLogEmpty.
  ///
  /// In ru, this message translates to:
  /// **'ИИ ещё ничего не делал на этом телефоне'**
  String get aiLogEmpty;

  /// No description provided for @aiLogEmptyHint.
  ///
  /// In ru, this message translates to:
  /// **'Позвоните Нур Советнику и скажите, что сделать — здесь появится каждая запись с кнопкой «Отменить»'**
  String get aiLogEmptyHint;

  /// No description provided for @aiLogCall.
  ///
  /// In ru, this message translates to:
  /// **'Позвонить советнику'**
  String get aiLogCall;

  /// No description provided for @aiLogMineOnly.
  ///
  /// In ru, this message translates to:
  /// **'Видны только ваши действия'**
  String get aiLogMineOnly;

  /// No description provided for @aiLogFooter.
  ///
  /// In ru, this message translates to:
  /// **'Хранится на телефоне, до 2000 записей. Без ключей ИИ, звука и телефонов клиентов.'**
  String get aiLogFooter;

  /// No description provided for @aiGroupNav.
  ///
  /// In ru, this message translates to:
  /// **'Экраны'**
  String get aiGroupNav;

  /// No description provided for @aiGroupCart.
  ///
  /// In ru, this message translates to:
  /// **'Чек и заказы'**
  String get aiGroupCart;

  /// No description provided for @aiGroupMoney.
  ///
  /// In ru, this message translates to:
  /// **'Деньги'**
  String get aiGroupMoney;

  /// No description provided for @aiGroupProduct.
  ///
  /// In ru, this message translates to:
  /// **'Товары'**
  String get aiGroupProduct;

  /// No description provided for @aiGroupTask.
  ///
  /// In ru, this message translates to:
  /// **'Задачи'**
  String get aiGroupTask;

  /// No description provided for @aiGroupSalary.
  ///
  /// In ru, this message translates to:
  /// **'Зарплата'**
  String get aiGroupSalary;

  /// No description provided for @auditAi.
  ///
  /// In ru, this message translates to:
  /// **'ИИ'**
  String get auditAi;

  /// No description provided for @stfTasksTitle.
  ///
  /// In ru, this message translates to:
  /// **'Задачи'**
  String get stfTasksTitle;

  /// No description provided for @stfTasksSub.
  ///
  /// In ru, this message translates to:
  /// **'Задач: {n} · просрочено: {late}'**
  String stfTasksSub(int n, String late);

  /// No description provided for @stfMyTasksTitle.
  ///
  /// In ru, this message translates to:
  /// **'Мои задачи'**
  String get stfMyTasksTitle;

  /// No description provided for @stfMySub.
  ///
  /// In ru, this message translates to:
  /// **'{name} · на сегодня: {today} · просрочено: {late}'**
  String stfMySub(String name, String today, String late);

  /// No description provided for @stfFilterOverdue.
  ///
  /// In ru, this message translates to:
  /// **'Просрочено'**
  String get stfFilterOverdue;

  /// No description provided for @stfFilterDone.
  ///
  /// In ru, this message translates to:
  /// **'Сделано'**
  String get stfFilterDone;

  /// No description provided for @stfStNew.
  ///
  /// In ru, this message translates to:
  /// **'новая'**
  String get stfStNew;

  /// No description provided for @stfStWork.
  ///
  /// In ru, this message translates to:
  /// **'в работе'**
  String get stfStWork;

  /// No description provided for @stfStDone.
  ///
  /// In ru, this message translates to:
  /// **'сделано'**
  String get stfStDone;

  /// No description provided for @stfOverdue.
  ///
  /// In ru, this message translates to:
  /// **'просрочена'**
  String get stfOverdue;

  /// No description provided for @stfNoDue.
  ///
  /// In ru, this message translates to:
  /// **'без срока'**
  String get stfNoDue;

  /// No description provided for @stfDue.
  ///
  /// In ru, this message translates to:
  /// **'Срок'**
  String get stfDue;

  /// No description provided for @stfRemind.
  ///
  /// In ru, this message translates to:
  /// **'Напомнить'**
  String get stfRemind;

  /// No description provided for @stfUrgent.
  ///
  /// In ru, this message translates to:
  /// **'Срочная задача'**
  String get stfUrgent;

  /// No description provided for @stfNewTask.
  ///
  /// In ru, this message translates to:
  /// **'Новая задача'**
  String get stfNewTask;

  /// No description provided for @stfTaskField.
  ///
  /// In ru, this message translates to:
  /// **'Что сделать'**
  String get stfTaskField;

  /// No description provided for @stfTaskHint.
  ///
  /// In ru, this message translates to:
  /// **'Например: пересчитать полку с водой'**
  String get stfTaskHint;

  /// No description provided for @stfAssignee.
  ///
  /// In ru, this message translates to:
  /// **'Исполнитель'**
  String get stfAssignee;

  /// No description provided for @stfAssigneeHint.
  ///
  /// In ru, this message translates to:
  /// **'Выберите сотрудника'**
  String get stfAssigneeHint;

  /// No description provided for @stfCreate.
  ///
  /// In ru, this message translates to:
  /// **'Поставить задачу'**
  String get stfCreate;

  /// No description provided for @stfNeedTitle.
  ///
  /// In ru, this message translates to:
  /// **'Напишите, что нужно сделать'**
  String get stfNeedTitle;

  /// No description provided for @stfNeedAssignee.
  ///
  /// In ru, this message translates to:
  /// **'Выберите исполнителя'**
  String get stfNeedAssignee;

  /// No description provided for @stfTaskCreated.
  ///
  /// In ru, this message translates to:
  /// **'Задача поставлена'**
  String get stfTaskCreated;

  /// No description provided for @stfToWork.
  ///
  /// In ru, this message translates to:
  /// **'В работу'**
  String get stfToWork;

  /// No description provided for @stfMarkDone.
  ///
  /// In ru, this message translates to:
  /// **'Сделано'**
  String get stfMarkDone;

  /// No description provided for @stfReopen.
  ///
  /// In ru, this message translates to:
  /// **'Вернуть в работу'**
  String get stfReopen;

  /// No description provided for @stfEditDue.
  ///
  /// In ru, this message translates to:
  /// **'Изменить срок'**
  String get stfEditDue;

  /// No description provided for @stfEditAssignee.
  ///
  /// In ru, this message translates to:
  /// **'Передать другому'**
  String get stfEditAssignee;

  /// No description provided for @stfDelete.
  ///
  /// In ru, this message translates to:
  /// **'Удалить'**
  String get stfDelete;

  /// No description provided for @stfDeleteAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить задачу «{title}»?'**
  String stfDeleteAsk(String title);

  /// No description provided for @stfNoTasks.
  ///
  /// In ru, this message translates to:
  /// **'Задач нет'**
  String get stfNoTasks;

  /// No description provided for @stfLoadFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить задачи'**
  String get stfLoadFail;

  /// No description provided for @stfPriorityHint.
  ///
  /// In ru, this message translates to:
  /// **'Срочность и напоминание пока видны только в приложении; на сайте у задачи может появиться служебная пометка — до обновления сервера'**
  String get stfPriorityHint;

  /// No description provided for @stfNoBackground.
  ///
  /// In ru, this message translates to:
  /// **'Фоновых уведомлений нет — напоминание покажется при открытии приложения'**
  String get stfNoBackground;

  /// No description provided for @stfOverduePlate.
  ///
  /// In ru, this message translates to:
  /// **'Просрочено: {n} — «{title}»'**
  String stfOverduePlate(int n, String title);

  /// No description provided for @stfRemindPlate.
  ///
  /// In ru, this message translates to:
  /// **'Напоминание: «{title}»'**
  String stfRemindPlate(String title);

  /// No description provided for @stfTodayPlate.
  ///
  /// In ru, this message translates to:
  /// **'Задач на сегодня: {today} · просрочено: {late}'**
  String stfTodayPlate(String today, String late);

  /// No description provided for @stfSalaryTitle.
  ///
  /// In ru, this message translates to:
  /// **'Зарплата'**
  String get stfSalaryTitle;

  /// No description provided for @stfSalarySub.
  ///
  /// In ru, this message translates to:
  /// **'сотрудников: {n}'**
  String stfSalarySub(int n);

  /// No description provided for @stfPeriodMonth.
  ///
  /// In ru, this message translates to:
  /// **'Этот месяц'**
  String get stfPeriodMonth;

  /// No description provided for @stfPeriodLast.
  ///
  /// In ru, this message translates to:
  /// **'Прошлый месяц'**
  String get stfPeriodLast;

  /// No description provided for @stfPeriodWeek.
  ///
  /// In ru, this message translates to:
  /// **'7 дней'**
  String get stfPeriodWeek;

  /// No description provided for @stfAccrued.
  ///
  /// In ru, this message translates to:
  /// **'Начислено'**
  String get stfAccrued;

  /// No description provided for @stfPaid.
  ///
  /// In ru, this message translates to:
  /// **'Выплачено'**
  String get stfPaid;

  /// No description provided for @stfLeft.
  ///
  /// In ru, this message translates to:
  /// **'Осталось'**
  String get stfLeft;

  /// No description provided for @stfColEmployee.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник'**
  String get stfColEmployee;

  /// No description provided for @stfChecking.
  ///
  /// In ru, this message translates to:
  /// **'Проверяем выплаты…'**
  String get stfChecking;

  /// No description provided for @stfPartialPlate.
  ///
  /// In ru, this message translates to:
  /// **'Проверено частично — сумма к выплате сама не подставляется.'**
  String get stfPartialPlate;

  /// No description provided for @stfTrustTimeout.
  ///
  /// In ru, this message translates to:
  /// **'Проверка прошлых выплат не успела завершиться — проверьте на сайте перед выплатой.'**
  String get stfTrustTimeout;

  /// No description provided for @stfTrustJournal.
  ///
  /// In ru, this message translates to:
  /// **'Журнал выплат на телефоне не читается — выплаты закрыты.'**
  String get stfTrustJournal;

  /// No description provided for @stfTrustNotChecked.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось проверить прошлые выплаты — проверьте на сайте перед выплатой.'**
  String get stfTrustNotChecked;

  /// No description provided for @stfTrustUnassigned.
  ///
  /// In ru, this message translates to:
  /// **'Есть расходы «Зарплата» без привязки к сотруднику: {sum} сом ({n} шт.) — проверьте на сайте.'**
  String stfTrustUnassigned(String sum, int n);

  /// No description provided for @stfTrustPartial.
  ///
  /// In ru, this message translates to:
  /// **'Выплаты без статьи «Зарплата» или не все расходы видны — проверьте на сайте перед выплатой.'**
  String get stfTrustPartial;

  /// No description provided for @stfTrustPartialNotes.
  ///
  /// In ru, this message translates to:
  /// **'Часть выплат лишь частично попала в период — она не вычтена, проверьте.'**
  String get stfTrustPartialNotes;

  /// No description provided for @stfTrustByName.
  ///
  /// In ru, this message translates to:
  /// **'Часть выплат найдена только по имени в названии расхода — проверьте на сайте перед выплатой.'**
  String get stfTrustByName;

  /// No description provided for @stfPartialNote.
  ///
  /// In ru, this message translates to:
  /// **'Выплата {sum} сом за период {period} лишь частично попадает в этот период — не вычтена'**
  String stfPartialNote(String sum, String period);

  /// No description provided for @stfSalaryEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Начислений за период нет: нет продаж или ни у кого не настроена схема оплаты.'**
  String get stfSalaryEmpty;

  /// No description provided for @stfSalaryDenied.
  ///
  /// In ru, this message translates to:
  /// **'Нет доступа к зарплате: у этого аккаунта нет права на аналитику сотрудников на сайте.'**
  String get stfSalaryDenied;

  /// No description provided for @stfSalaryFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить зарплату'**
  String get stfSalaryFail;

  /// No description provided for @stfSalaryHint.
  ///
  /// In ru, this message translates to:
  /// **'Начислено — расчёт сервера, как на компьютере и на сайте. «Выплачено» — расходы «Зарплата» за этот период.'**
  String get stfSalaryHint;

  /// No description provided for @stfLockedTag.
  ///
  /// In ru, this message translates to:
  /// **'выплата без ответа'**
  String get stfLockedTag;

  /// No description provided for @stfPayBtn.
  ///
  /// In ru, this message translates to:
  /// **'Выплатить'**
  String get stfPayBtn;

  /// No description provided for @stfPayTitle.
  ///
  /// In ru, this message translates to:
  /// **'Выплата: {name}'**
  String stfPayTitle(String name);

  /// No description provided for @stfKindSalary.
  ///
  /// In ru, this message translates to:
  /// **'Зарплата'**
  String get stfKindSalary;

  /// No description provided for @stfKindAdvance.
  ///
  /// In ru, this message translates to:
  /// **'Аванс'**
  String get stfKindAdvance;

  /// No description provided for @stfPayAmount.
  ///
  /// In ru, this message translates to:
  /// **'Сумма'**
  String get stfPayAmount;

  /// No description provided for @stfPayEnterAmount.
  ///
  /// In ru, this message translates to:
  /// **'Введите сумму сами'**
  String get stfPayEnterAmount;

  /// No description provided for @stfPayBox.
  ///
  /// In ru, this message translates to:
  /// **'Касса'**
  String get stfPayBox;

  /// No description provided for @stfPayComment.
  ///
  /// In ru, this message translates to:
  /// **'Комментарий (необязательно)'**
  String get stfPayComment;

  /// No description provided for @stfPayNeedAmount.
  ///
  /// In ru, this message translates to:
  /// **'Введите сумму выплаты'**
  String get stfPayNeedAmount;

  /// No description provided for @stfPayNoCash.
  ///
  /// In ru, this message translates to:
  /// **'Не нашла кассу компании для выплаты — выплатите на сайте или в программе владельца.'**
  String get stfPayNoCash;

  /// No description provided for @stfSalesBoxWarn.
  ///
  /// In ru, this message translates to:
  /// **'Это касса продаж филиала — расход уменьшит её остаток.'**
  String get stfSalesBoxWarn;

  /// No description provided for @stfPayConfirm.
  ///
  /// In ru, this message translates to:
  /// **'Выплатить {sum} сом сотруднику {name} из кассы «{box}»?'**
  String stfPayConfirm(String sum, String name, String box);

  /// No description provided for @stfPayDone.
  ///
  /// In ru, this message translates to:
  /// **'Выплачено {sum} сом: {name}'**
  String stfPayDone(String sum, String name);

  /// No description provided for @stfPayFailed.
  ///
  /// In ru, this message translates to:
  /// **'Выплата не прошла.'**
  String get stfPayFailed;

  /// No description provided for @stfPayUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Ответ сервера не пришёл — выплата {sum} сом (касса «{box}») могла пройти. Повторять нельзя: откройте сотрудника и нажмите «Проверить на сервере».'**
  String stfPayUnknown(String sum, String box);

  /// No description provided for @stfPayLock.
  ///
  /// In ru, this message translates to:
  /// **'Прошлая выплата {sum} сом ({when}, касса «{box}») осталась без ответа сервера. Новая выплата этому сотруднику закрыта, пока вы её не проверите.'**
  String stfPayLock(String sum, String when, String box);

  /// No description provided for @stfPayLockShort.
  ///
  /// In ru, this message translates to:
  /// **'Прошлая выплата этому сотруднику осталась без ответа сервера — новая закрыта, пока вы её не проверите.'**
  String get stfPayLockShort;

  /// No description provided for @stfPayDup.
  ///
  /// In ru, this message translates to:
  /// **'Такая же выплата только что уже прошла — повтор не проводится.'**
  String get stfPayDup;

  /// No description provided for @stfPayJournal.
  ///
  /// In ru, this message translates to:
  /// **'Журнал выплат на телефоне не читается — без него нет защиты от двойной выплаты, выплата не отправлена.'**
  String get stfPayJournal;

  /// No description provided for @stfLockCheck.
  ///
  /// In ru, this message translates to:
  /// **'Проверить на сервере'**
  String get stfLockCheck;

  /// No description provided for @stfLockCheckShort.
  ///
  /// In ru, this message translates to:
  /// **'Проверить'**
  String get stfLockCheckShort;

  /// No description provided for @stfLockYes.
  ///
  /// In ru, this message translates to:
  /// **'Выплата ЕСТЬ на сайте'**
  String get stfLockYes;

  /// No description provided for @stfLockNo.
  ///
  /// In ru, this message translates to:
  /// **'Выплаты НЕТ на сайте'**
  String get stfLockNo;

  /// No description provided for @stfLockYesAsk.
  ///
  /// In ru, this message translates to:
  /// **'Выплата есть на сайте?'**
  String get stfLockYesAsk;

  /// No description provided for @stfLockNoAsk.
  ///
  /// In ru, this message translates to:
  /// **'Выплаты нет на сайте?'**
  String get stfLockNoAsk;

  /// No description provided for @stfLockResolveHint.
  ///
  /// In ru, this message translates to:
  /// **'Сверьте расход «Зарплата» на сайте NurCRM. Если нажать неверно, выплата будет учтена неправильно или пройдёт дважды.'**
  String get stfLockResolveHint;

  /// No description provided for @stfLockFound.
  ///
  /// In ru, this message translates to:
  /// **'Выплата найдена на сервере и учтена.'**
  String get stfLockFound;

  /// No description provided for @stfLockNotFound.
  ///
  /// In ru, this message translates to:
  /// **'На сервере выплату не нашла — замок остаётся, решите сами после проверки на сайте.'**
  String get stfLockNotFound;

  /// No description provided for @stfConfirm.
  ///
  /// In ru, this message translates to:
  /// **'Подтвердить'**
  String get stfConfirm;

  /// No description provided for @stfRecentPayouts.
  ///
  /// In ru, this message translates to:
  /// **'Недавние выплаты с этого телефона'**
  String get stfRecentPayouts;

  /// No description provided for @stfCancelBtn.
  ///
  /// In ru, this message translates to:
  /// **'Запросить отмену'**
  String get stfCancelBtn;

  /// No description provided for @stfCancelAsk.
  ///
  /// In ru, this message translates to:
  /// **'Запросить отмену выплаты {sum} сом?'**
  String stfCancelAsk(String sum);

  /// No description provided for @stfCancelHint.
  ///
  /// In ru, this message translates to:
  /// **'Выплату отменяет только владелец или бухгалтер на сайте NurCRM — с телефона уходит запрос.'**
  String get stfCancelHint;

  /// No description provided for @stfCancelSend.
  ///
  /// In ru, this message translates to:
  /// **'Отправить запрос'**
  String get stfCancelSend;

  /// No description provided for @stfCancelSent.
  ///
  /// In ru, this message translates to:
  /// **'Запрос на отмену отправлен владельцу.'**
  String get stfCancelSent;

  /// No description provided for @stfSchemeBtn.
  ///
  /// In ru, this message translates to:
  /// **'Схема оплаты'**
  String get stfSchemeBtn;

  /// No description provided for @stfSchemeTitle.
  ///
  /// In ru, this message translates to:
  /// **'Схема оплаты: {name}'**
  String stfSchemeTitle(String name);

  /// No description provided for @stfSchemeSaved.
  ///
  /// In ru, this message translates to:
  /// **'Схема оплаты сохранена'**
  String get stfSchemeSaved;

  /// No description provided for @stfSchemeSalary.
  ///
  /// In ru, this message translates to:
  /// **'Оклад'**
  String get stfSchemeSalary;

  /// No description provided for @stfSchemePercent.
  ///
  /// In ru, this message translates to:
  /// **'Процент от продаж'**
  String get stfSchemePercent;

  /// No description provided for @stfSchemeSalaryPercent.
  ///
  /// In ru, this message translates to:
  /// **'Оклад + процент от продаж'**
  String get stfSchemeSalaryPercent;

  /// No description provided for @stfSchemePerItem.
  ///
  /// In ru, this message translates to:
  /// **'За каждый проданный товар'**
  String get stfSchemePerItem;

  /// No description provided for @stfSchemeSalaryItem.
  ///
  /// In ru, this message translates to:
  /// **'Оклад + за каждый товар'**
  String get stfSchemeSalaryItem;

  /// No description provided for @stfSchemePercentItem.
  ///
  /// In ru, this message translates to:
  /// **'Процент + за каждый товар'**
  String get stfSchemePercentItem;

  /// No description provided for @stfNoScheme.
  ///
  /// In ru, this message translates to:
  /// **'схема не настроена'**
  String get stfNoScheme;

  /// No description provided for @stfMonthly.
  ///
  /// In ru, this message translates to:
  /// **'Оклад в месяц'**
  String get stfMonthly;

  /// No description provided for @stfPercent.
  ///
  /// In ru, this message translates to:
  /// **'Процент от продаж'**
  String get stfPercent;

  /// No description provided for @stfPerItem.
  ///
  /// In ru, this message translates to:
  /// **'За каждый проданный товар'**
  String get stfPerItem;

  /// No description provided for @stfBonus.
  ///
  /// In ru, this message translates to:
  /// **'Начислено за продажи'**
  String get stfBonus;

  /// No description provided for @gkOpen.
  ///
  /// In ru, this message translates to:
  /// **'Ключи Gemini (несколько аккаунтов)'**
  String get gkOpen;

  /// No description provided for @gkTitle.
  ///
  /// In ru, this message translates to:
  /// **'Ключи Gemini'**
  String get gkTitle;

  /// No description provided for @gkHint.
  ///
  /// In ru, this message translates to:
  /// **'Ключи используются по порядку: первый рабочий. Когда у ключа кончился лимит, ИИ сам берёт следующий. Список тот же, что на кассе и в программе владельца.'**
  String get gkHint;

  /// No description provided for @gkWarn.
  ///
  /// In ru, this message translates to:
  /// **'Правила Google могут запрещать обходить лимиты несколькими аккаунтами или проектами — есть риск блокировки ключей. Бесплатный уровень Google может использовать запросы для улучшения своих продуктов. Решаете вы.'**
  String get gkWarn;

  /// No description provided for @gkViewOnly.
  ///
  /// In ru, this message translates to:
  /// **'Список ключей меняют владелец и администратор. Вам он показан без ключей целиком — ИИ работает по этому списку.'**
  String get gkViewOnly;

  /// No description provided for @gkWorkingCount.
  ///
  /// In ru, this message translates to:
  /// **'Рабочих ключей: {a} из {b}'**
  String gkWorkingCount(int a, int b);

  /// No description provided for @gkEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Ключей нет. Добавьте первый — его выдаёт Google AI Studio.'**
  String get gkEmpty;

  /// No description provided for @gkAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить ключ'**
  String get gkAdd;

  /// No description provided for @gkAddBtn.
  ///
  /// In ru, this message translates to:
  /// **'Добавить'**
  String get gkAddBtn;

  /// No description provided for @gkPasteKey.
  ///
  /// In ru, this message translates to:
  /// **'Вставьте ключ из Google AI Studio'**
  String get gkPasteKey;

  /// No description provided for @gkLabelHint.
  ///
  /// In ru, this message translates to:
  /// **'Метка (необязательно)'**
  String get gkLabelHint;

  /// No description provided for @gkLabelDefault.
  ///
  /// In ru, this message translates to:
  /// **'Аккаунт {n}'**
  String gkLabelDefault(int n);

  /// No description provided for @gkMax.
  ///
  /// In ru, this message translates to:
  /// **'Не больше 10 ключей.'**
  String get gkMax;

  /// No description provided for @gkDuplicate.
  ///
  /// In ru, this message translates to:
  /// **'Такой ключ уже есть в списке.'**
  String get gkDuplicate;

  /// No description provided for @gkShow.
  ///
  /// In ru, this message translates to:
  /// **'Показать'**
  String get gkShow;

  /// No description provided for @gkHide.
  ///
  /// In ru, this message translates to:
  /// **'Скрыть'**
  String get gkHide;

  /// No description provided for @gkEnabled.
  ///
  /// In ru, this message translates to:
  /// **'Включён'**
  String get gkEnabled;

  /// No description provided for @gkMoveUp.
  ///
  /// In ru, this message translates to:
  /// **'Выше'**
  String get gkMoveUp;

  /// No description provided for @gkMoveDown.
  ///
  /// In ru, this message translates to:
  /// **'Ниже'**
  String get gkMoveDown;

  /// No description provided for @gkDelete.
  ///
  /// In ru, this message translates to:
  /// **'Удалить'**
  String get gkDelete;

  /// No description provided for @gkDeleteAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить ключ «{name}» (…{tail})?'**
  String gkDeleteAsk(String name, String tail);

  /// No description provided for @gkStateWorking.
  ///
  /// In ru, this message translates to:
  /// **'рабочий'**
  String get gkStateWorking;

  /// No description provided for @gkStateExhausted.
  ///
  /// In ru, this message translates to:
  /// **'исчерпан до {time}'**
  String gkStateExhausted(String time);

  /// No description provided for @gkStateInvalid.
  ///
  /// In ru, this message translates to:
  /// **'недействителен'**
  String get gkStateInvalid;

  /// No description provided for @gkStateDisabled.
  ///
  /// In ru, this message translates to:
  /// **'выключен'**
  String get gkStateDisabled;

  /// No description provided for @gkStateUnchecked.
  ///
  /// In ru, this message translates to:
  /// **'не проверен'**
  String get gkStateUnchecked;

  /// No description provided for @gkCheckOk.
  ///
  /// In ru, this message translates to:
  /// **'Ключ рабочий ✓'**
  String get gkCheckOk;

  /// No description provided for @gkCheckFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось проверить: {err}'**
  String gkCheckFail(String err);

  /// No description provided for @aiKeysSavedPhoneOnly.
  ///
  /// In ru, this message translates to:
  /// **'Сохранено на телефоне, но в облако не ушло — касса и программа владельца пока не увидят. Повторите позже.'**
  String get aiKeysSavedPhoneOnly;

  /// No description provided for @klTitle.
  ///
  /// In ru, this message translates to:
  /// **'Связь с кассой'**
  String get klTitle;

  /// No description provided for @klProfileOff.
  ///
  /// In ru, this message translates to:
  /// **'Не подключена'**
  String get klProfileOff;

  /// No description provided for @klKassaName.
  ///
  /// In ru, this message translates to:
  /// **'Касса «{name}»'**
  String klKassaName(String name);

  /// No description provided for @klScanQr.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать QR на кассе'**
  String get klScanQr;

  /// No description provided for @klScanQrHint.
  ///
  /// In ru, this message translates to:
  /// **'На компьютере с кассой откройте окно «Подключить телефон» и наведите камеру на QR-код. Телефон и касса должны быть в одной Wi-Fi сети, касса — запущена.'**
  String get klScanQrHint;

  /// No description provided for @klScanQrTitle.
  ///
  /// In ru, this message translates to:
  /// **'Наведите камеру на QR-код на экране кассы'**
  String get klScanQrTitle;

  /// No description provided for @klNotKassaQr.
  ///
  /// In ru, this message translates to:
  /// **'Это не QR-код кассы NurCRM'**
  String get klNotKassaQr;

  /// No description provided for @klBadQr.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось прочитать QR-код. Откройте на кассе окно «Подключить телефон» и сканируйте заново.'**
  String get klBadQr;

  /// No description provided for @klQrVersion.
  ///
  /// In ru, this message translates to:
  /// **'Эта касса новее приложения. Обновите NurCRM на телефоне.'**
  String get klQrVersion;

  /// No description provided for @klManual.
  ///
  /// In ru, this message translates to:
  /// **'Ввести ссылку вручную'**
  String get klManual;

  /// No description provided for @klManualHint.
  ///
  /// In ru, this message translates to:
  /// **'Вставьте текст QR-кода (nurmarket-link:…)'**
  String get klManualHint;

  /// No description provided for @klConnect.
  ///
  /// In ru, this message translates to:
  /// **'Подключить'**
  String get klConnect;

  /// No description provided for @klConnected.
  ///
  /// In ru, this message translates to:
  /// **'Касса «{name}» подключена'**
  String klConnected(String name);

  /// No description provided for @klConnectedPlain.
  ///
  /// In ru, this message translates to:
  /// **'Касса подключена'**
  String get klConnectedPlain;

  /// No description provided for @klStUnpaired.
  ///
  /// In ru, this message translates to:
  /// **'Касса не подключена'**
  String get klStUnpaired;

  /// No description provided for @klStUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Связь не проверена'**
  String get klStUnknown;

  /// No description provided for @klStOnline.
  ///
  /// In ru, this message translates to:
  /// **'На связи'**
  String get klStOnline;

  /// No description provided for @klStNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Касса не найдена в этой сети'**
  String get klStNotFound;

  /// No description provided for @klStRevoked.
  ///
  /// In ru, this message translates to:
  /// **'Телефон отключён на кассе'**
  String get klStRevoked;

  /// No description provided for @klStBadTime.
  ///
  /// In ru, this message translates to:
  /// **'Проверьте время на телефоне'**
  String get klStBadTime;

  /// No description provided for @klStDisabled.
  ///
  /// In ru, this message translates to:
  /// **'Приём с телефонов выключен на кассе'**
  String get klStDisabled;

  /// No description provided for @klStRePair.
  ///
  /// In ru, this message translates to:
  /// **'Связь устарела — сканируйте QR на кассе заново'**
  String get klStRePair;

  /// No description provided for @klChecking.
  ///
  /// In ru, this message translates to:
  /// **'Проверка связи…'**
  String get klChecking;

  /// No description provided for @klShiftOpen.
  ///
  /// In ru, this message translates to:
  /// **'Смена на кассе: открыта'**
  String get klShiftOpen;

  /// No description provided for @klShiftClosed.
  ///
  /// In ru, this message translates to:
  /// **'Смена на кассе: закрыта'**
  String get klShiftClosed;

  /// No description provided for @klCheckNow.
  ///
  /// In ru, this message translates to:
  /// **'Проверить связь'**
  String get klCheckNow;

  /// No description provided for @klDisconnect.
  ///
  /// In ru, this message translates to:
  /// **'Отключить'**
  String get klDisconnect;

  /// No description provided for @klDisconnectAsk.
  ///
  /// In ru, this message translates to:
  /// **'Отключить телефон от кассы «{name}»? Подключить снова можно по QR-коду. На самой кассе телефон останется в списке — удалите его и там.'**
  String klDisconnectAsk(String name);

  /// No description provided for @klDisconnected.
  ///
  /// In ru, this message translates to:
  /// **'Телефон отключён от кассы'**
  String get klDisconnected;

  /// No description provided for @klScannerMode.
  ///
  /// In ru, this message translates to:
  /// **'Сканер для кассы'**
  String get klScannerMode;

  /// No description provided for @klScannerHint.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на штрихкод — товар сразу попадёт в чек на кассе'**
  String get klScannerHint;

  /// No description provided for @klSetupAsk.
  ///
  /// In ru, this message translates to:
  /// **'Связь с кассой не настроена'**
  String get klSetupAsk;

  /// No description provided for @klSetup.
  ///
  /// In ru, this message translates to:
  /// **'Настроить'**
  String get klSetup;

  /// No description provided for @klScSending.
  ///
  /// In ru, this message translates to:
  /// **'Отправка…'**
  String get klScSending;

  /// No description provided for @klScAdded.
  ///
  /// In ru, this message translates to:
  /// **'Добавлен'**
  String get klScAdded;

  /// No description provided for @klScNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Не найден'**
  String get klScNotFound;

  /// No description provided for @klScTillInactive.
  ///
  /// In ru, this message translates to:
  /// **'Окно кассы не открыто'**
  String get klScTillInactive;

  /// No description provided for @klScQueued.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи — в очереди'**
  String get klScQueued;

  /// No description provided for @klScQueueFull.
  ///
  /// In ru, this message translates to:
  /// **'Очередь заполнена — код не принят'**
  String get klScQueueFull;

  /// No description provided for @klScExpired.
  ///
  /// In ru, this message translates to:
  /// **'Не отправлен: касса не ответила'**
  String get klScExpired;

  /// No description provided for @klScFailed.
  ///
  /// In ru, this message translates to:
  /// **'Касса не приняла код'**
  String get klScFailed;

  /// No description provided for @klLastCode.
  ///
  /// In ru, this message translates to:
  /// **'Последний код'**
  String get klLastCode;

  /// No description provided for @klCounter.
  ///
  /// In ru, this message translates to:
  /// **'Добавлено в чек: {n}'**
  String klCounter(int n);

  /// No description provided for @klQueueLeft.
  ///
  /// In ru, this message translates to:
  /// **'В очереди: {n}'**
  String klQueueLeft(int n);

  /// No description provided for @globalSource.
  ///
  /// In ru, this message translates to:
  /// **'из справочника NurCRM'**
  String get globalSource;

  /// No description provided for @globalFoundAsk.
  ///
  /// In ru, this message translates to:
  /// **'В справочнике NurCRM есть: {name}'**
  String globalFoundAsk(String name);

  /// No description provided for @globalCatalogTitle.
  ///
  /// In ru, this message translates to:
  /// **'Справочник товаров'**
  String get globalCatalogTitle;

  /// No description provided for @globalCatalogStatus.
  ///
  /// In ru, this message translates to:
  /// **'Справочник: {count} товаров, обновлён {date}, добавлено: {added}'**
  String globalCatalogStatus(String count, String date, String added);

  /// No description provided for @globalCatalogOff.
  ///
  /// In ru, this message translates to:
  /// **'Справочник недоступен'**
  String get globalCatalogOff;

  /// No description provided for @globalBulkFilled.
  ///
  /// In ru, this message translates to:
  /// **'Названий подставлено из справочника NurCRM: {n}'**
  String globalBulkFilled(int n);

  /// No description provided for @advisorQuota.
  ///
  /// In ru, this message translates to:
  /// **'Лимит ИИ исчерпан до {time} (общий с кассой и ботом). Можно добавить второй ключ из другого аккаунта Google.'**
  String advisorQuota(String time);

  /// No description provided for @advisorQuotaLater.
  ///
  /// In ru, this message translates to:
  /// **'Лимит ИИ исчерпан (общий с кассой и ботом). Попробуйте позже или добавьте второй ключ из другого аккаунта Google.'**
  String get advisorQuotaLater;

  /// No description provided for @advisorKeyRejected.
  ///
  /// In ru, this message translates to:
  /// **'Google отклонил ключ, повтор после {time}. Проверьте ключ в «Настройка ИИ» → «Ключи Gemini».'**
  String advisorKeyRejected(String time);

  /// No description provided for @advisorTimeout.
  ///
  /// In ru, this message translates to:
  /// **'ИИ долго не отвечает. Проверьте интернет и нажмите «Повторить».'**
  String get advisorTimeout;

  /// No description provided for @gkLastError.
  ///
  /// In ru, this message translates to:
  /// **'Последняя ошибка: {text}'**
  String gkLastError(String text);

  /// No description provided for @aiAccOwnerNote.
  ///
  /// In ru, this message translates to:
  /// **'Вас нет в списке, но владельцу и администратору ИИ доступен всегда.'**
  String get aiAccOwnerNote;

  /// No description provided for @pePriceCheckTitle.
  ///
  /// In ru, this message translates to:
  /// **'Проверьте цену'**
  String get pePriceCheckTitle;

  /// No description provided for @pePriceUpAsk.
  ///
  /// In ru, this message translates to:
  /// **'Цена {now} вместо {was} — сохранить?\nЭто в {times} раз больше прежней.'**
  String pePriceUpAsk(String now, String was, String times);

  /// No description provided for @pePriceDownAsk.
  ///
  /// In ru, this message translates to:
  /// **'Цена {now} вместо {was} — сохранить?\nЭто в {times} раз меньше прежней.'**
  String pePriceDownAsk(String now, String was, String times);

  /// No description provided for @peBelowCostAsk.
  ///
  /// In ru, this message translates to:
  /// **'Цена {now} ниже закупки {cost} — продажа в убыток. Сохранить?'**
  String peBelowCostAsk(String now, String cost);

  /// No description provided for @peMarkupAsk.
  ///
  /// In ru, this message translates to:
  /// **'Цена {now} при закупке {cost}: наценка {pct} %. Нет ли ошибки в цифрах? Сохранить?'**
  String peMarkupAsk(String now, String cost, String pct);

  /// No description provided for @peFixPrice.
  ///
  /// In ru, this message translates to:
  /// **'Исправить'**
  String get peFixPrice;

  /// No description provided for @peSaveAsIs.
  ///
  /// In ru, this message translates to:
  /// **'Сохранить как есть'**
  String get peSaveAsIs;

  /// No description provided for @klSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу кассу в сети Wi-Fi…'**
  String get klSearching;

  /// No description provided for @klHelpNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Касса не отвечает. Проверьте: 1) касса запущена; 2) в настройках кассы включено «Принимать сканы с телефонов» (по умолчанию оно выключено); 3) телефон в той же Wi-Fi сети, что и компьютер с кассой, а не на мобильном интернете.'**
  String get klHelpNotFound;

  /// No description provided for @klHelpDisabled.
  ///
  /// In ru, this message translates to:
  /// **'На кассе выключен приём с телефонов. Включите «Принимать сканы с телефонов» в настройках кассы и нажмите «Проверить связь».'**
  String get klHelpDisabled;

  /// No description provided for @klHelpRePair.
  ///
  /// In ru, this message translates to:
  /// **'Касса не узнаёт этот телефон (его отключили или QR устарел). Нажмите «Сканировать QR заново» и наведите камеру на QR в окне «Подключить телефон» на кассе.'**
  String get klHelpRePair;

  /// No description provided for @klHelpBadTime.
  ///
  /// In ru, this message translates to:
  /// **'Время на телефоне и на кассе расходится больше чем на 10 минут. Включите автоматическую дату и время на телефоне (и проверьте время на кассе), затем нажмите «Проверить связь».'**
  String get klHelpBadTime;

  /// No description provided for @klRescanQr.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать QR заново'**
  String get klRescanQr;

  /// No description provided for @klScRefused.
  ///
  /// In ru, this message translates to:
  /// **'Код не отправлен — сначала восстановите связь с кассой'**
  String get klScRefused;

  /// No description provided for @aiAccDraftNote.
  ///
  /// In ru, this message translates to:
  /// **'Список ещё не сохранён: сейчас ИИ доступен всем сотрудникам. Отметьте до 2 человек и нажмите «Сохранить» — у остальных ИИ выключится. Владельцу и администратору ИИ доступен всегда.'**
  String get aiAccDraftNote;

  /// No description provided for @aiAccAlways.
  ///
  /// In ru, this message translates to:
  /// **'Владельцу и администратору ИИ доступен всегда, независимо от списка.'**
  String get aiAccAlways;

  /// No description provided for @invTitle.
  ///
  /// In ru, this message translates to:
  /// **'Загрузить накладную'**
  String get invTitle;

  /// No description provided for @invSub.
  ///
  /// In ru, this message translates to:
  /// **'Excel, CSV или XML от поставщика'**
  String get invSub;

  /// No description provided for @invHint.
  ///
  /// In ru, this message translates to:
  /// **'Выберите файл накладной от поставщика: Excel (.xlsx), CSV или XML (электронная накладная, счёт-фактура). Строки попадут в приход — вы проверите количество и цены и проведёте его как обычно.'**
  String get invHint;

  /// No description provided for @invPick.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать файл накладной'**
  String get invPick;

  /// No description provided for @invPhotoHint.
  ///
  /// In ru, this message translates to:
  /// **'PDF и фото накладной читает «Умная камера» (нужен ключ ИИ)'**
  String get invPhotoHint;

  /// No description provided for @invPhotoBtn.
  ///
  /// In ru, this message translates to:
  /// **'Накладная по фото'**
  String get invPhotoBtn;

  /// No description provided for @invReading.
  ///
  /// In ru, this message translates to:
  /// **'Читаем накладную…'**
  String get invReading;

  /// No description provided for @invFileName.
  ///
  /// In ru, this message translates to:
  /// **'Файл: {name}'**
  String invFileName(String name);

  /// No description provided for @invOtherFile.
  ///
  /// In ru, this message translates to:
  /// **'Другой файл'**
  String get invOtherFile;

  /// No description provided for @invDocLine.
  ///
  /// In ru, this message translates to:
  /// **'Накладная № {num} от {date}'**
  String invDocLine(String num, String date);

  /// No description provided for @invDocNum.
  ///
  /// In ru, this message translates to:
  /// **'Накладная № {num}'**
  String invDocNum(String num);

  /// No description provided for @invDocDate.
  ///
  /// In ru, this message translates to:
  /// **'Накладная от {date}'**
  String invDocDate(String date);

  /// No description provided for @invDocNone.
  ///
  /// In ru, this message translates to:
  /// **'Номер и дата в файле не найдены'**
  String get invDocNone;

  /// No description provided for @invSupplierFile.
  ///
  /// In ru, this message translates to:
  /// **'В файле: {name}'**
  String invSupplierFile(String name);

  /// No description provided for @invSupplierFileInn.
  ///
  /// In ru, this message translates to:
  /// **'В файле: {name}, ИНН {inn}'**
  String invSupplierFileInn(String name, String inn);

  /// No description provided for @invSupplierInnOnly.
  ///
  /// In ru, this message translates to:
  /// **'В файле ИНН: {inn}'**
  String invSupplierInnOnly(String inn);

  /// No description provided for @invSupplierNoneInFile.
  ///
  /// In ru, this message translates to:
  /// **'В файле поставщик не указан'**
  String get invSupplierNoneInFile;

  /// No description provided for @invSupByInn.
  ///
  /// In ru, this message translates to:
  /// **'Найден по ИНН'**
  String get invSupByInn;

  /// No description provided for @invSupByName.
  ///
  /// In ru, this message translates to:
  /// **'Найден по названию'**
  String get invSupByName;

  /// No description provided for @invSupNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Такого поставщика нет — выберите из списка или создайте'**
  String get invSupNotFound;

  /// No description provided for @invSupCreate.
  ///
  /// In ru, this message translates to:
  /// **'Создать поставщика'**
  String get invSupCreate;

  /// No description provided for @invSupCreated.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик «{name}» создан'**
  String invSupCreated(String name);

  /// No description provided for @invSupFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось создать поставщика: {text}'**
  String invSupFail(String text);

  /// No description provided for @invSupOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи: список поставщиков не загружен'**
  String get invSupOffline;

  /// No description provided for @invSupKept.
  ///
  /// In ru, this message translates to:
  /// **'Приход остался на прежнем поставщике'**
  String get invSupKept;

  /// No description provided for @invDupPosted.
  ///
  /// In ru, this message translates to:
  /// **'Эта накладная уже загружалась и проведена'**
  String get invDupPosted;

  /// No description provided for @invDupPending.
  ///
  /// In ru, this message translates to:
  /// **'Эта накладная уже добавлена в приход, который ещё не проведён'**
  String get invDupPending;

  /// No description provided for @invDupAnyway.
  ///
  /// In ru, this message translates to:
  /// **'Всё равно добавить'**
  String get invDupAnyway;

  /// No description provided for @invTotalLines.
  ///
  /// In ru, this message translates to:
  /// **'По строкам: {sum}'**
  String invTotalLines(String sum);

  /// No description provided for @invTotalFile.
  ///
  /// In ru, this message translates to:
  /// **'В файле: {sum}'**
  String invTotalFile(String sum);

  /// No description provided for @invTotalOk.
  ///
  /// In ru, this message translates to:
  /// **'Итоги сходятся'**
  String get invTotalOk;

  /// No description provided for @invTotalBad.
  ///
  /// In ru, this message translates to:
  /// **'Итоги не сходятся: разница {diff}. Проверьте количество и цены.'**
  String invTotalBad(String diff);

  /// No description provided for @invTotalNone.
  ///
  /// In ru, this message translates to:
  /// **'Итог в файле не найден'**
  String get invTotalNone;

  /// No description provided for @invTotalVatHint.
  ///
  /// In ru, this message translates to:
  /// **'С НДС итоги сходятся — включите «Закупка с НДС»'**
  String get invTotalVatHint;

  /// No description provided for @invVat.
  ///
  /// In ru, this message translates to:
  /// **'Закупка с НДС'**
  String get invVat;

  /// No description provided for @invVatSub.
  ///
  /// In ru, this message translates to:
  /// **'По умолчанию закупка берётся без НДС'**
  String get invVatSub;

  /// No description provided for @invCurrency.
  ///
  /// In ru, this message translates to:
  /// **'Валюта накладной: {cur}. Вы работаете в сомах — проверьте цены: программа их не пересчитывает.'**
  String invCurrency(String cur);

  /// No description provided for @invGenCodes.
  ///
  /// In ru, this message translates to:
  /// **'Новым товарам без штрихкода дать свой код'**
  String get invGenCodes;

  /// No description provided for @invGenCodesSub.
  ///
  /// In ru, this message translates to:
  /// **'Иначе они будут без штрихкода'**
  String get invGenCodesSub;

  /// No description provided for @invSummary.
  ///
  /// In ru, this message translates to:
  /// **'Строк: {n} · на складе: {stock} · новых: {fresh} · не распознано: {bad}'**
  String invSummary(int n, String stock, String fresh, String bad);

  /// No description provided for @invStBarcode.
  ///
  /// In ru, this message translates to:
  /// **'На складе · по штрихкоду'**
  String get invStBarcode;

  /// No description provided for @invStArticle.
  ///
  /// In ru, this message translates to:
  /// **'На складе · по артикулу'**
  String get invStArticle;

  /// No description provided for @invStName.
  ///
  /// In ru, this message translates to:
  /// **'На складе · по названию'**
  String get invStName;

  /// No description provided for @invStFuzzy.
  ///
  /// In ru, this message translates to:
  /// **'Похоже на: {name}'**
  String invStFuzzy(String name);

  /// No description provided for @invStCatalog.
  ///
  /// In ru, this message translates to:
  /// **'Новый · есть в справочнике NurCRM'**
  String get invStCatalog;

  /// No description provided for @invStManual.
  ///
  /// In ru, this message translates to:
  /// **'Новый · заполните вручную'**
  String get invStManual;

  /// No description provided for @invStBad.
  ///
  /// In ru, this message translates to:
  /// **'Не распознана'**
  String get invStBad;

  /// No description provided for @invBadNoName.
  ///
  /// In ru, this message translates to:
  /// **'Нет названия, штрихкода и артикула'**
  String get invBadNoName;

  /// No description provided for @invBadNoQty.
  ///
  /// In ru, this message translates to:
  /// **'Нет количества'**
  String get invBadNoQty;

  /// No description provided for @invUseCandidate.
  ///
  /// In ru, this message translates to:
  /// **'Это «{name}»'**
  String invUseCandidate(String name);

  /// No description provided for @invAsNew.
  ///
  /// In ru, this message translates to:
  /// **'Новый товар'**
  String get invAsNew;

  /// No description provided for @invSrcRow.
  ///
  /// In ru, this message translates to:
  /// **'Строка файла: {n}'**
  String invSrcRow(int n);

  /// No description provided for @invArticle.
  ///
  /// In ru, this message translates to:
  /// **'Артикул: {code}'**
  String invArticle(String code);

  /// No description provided for @invCostMissing.
  ///
  /// In ru, this message translates to:
  /// **'Укажите закупку'**
  String get invCostMissing;

  /// No description provided for @invPriceMissing.
  ///
  /// In ru, this message translates to:
  /// **'Укажите цену продажи'**
  String get invPriceMissing;

  /// No description provided for @invAutoMarkup.
  ///
  /// In ru, this message translates to:
  /// **'Авто-наценка к закупке'**
  String get invAutoMarkup;

  /// No description provided for @invAutoMarkupSub.
  ///
  /// In ru, this message translates to:
  /// **'Выключено: цена продажи сама не ставится. Включите — цена = закупка + 30 % (вверх до 5 сом), видна в строке до отправки'**
  String get invAutoMarkupSub;

  /// No description provided for @invNoPriceTitle.
  ///
  /// In ru, this message translates to:
  /// **'У {n} поз. нет цены продажи'**
  String invNoPriceTitle(int n);

  /// No description provided for @invNoPriceBody.
  ///
  /// In ru, this message translates to:
  /// **'Введите цену или наценку. «Оставить без цены» — цена существующих товаров не изменится, новые товары будут созданы без цены.'**
  String get invNoPriceBody;

  /// No description provided for @invNoPriceEnter.
  ///
  /// In ru, this message translates to:
  /// **'Ввести цену'**
  String get invNoPriceEnter;

  /// No description provided for @invNoPriceMarkup.
  ///
  /// In ru, this message translates to:
  /// **'Наценка +{pct} %'**
  String invNoPriceMarkup(int pct);

  /// No description provided for @invNoPriceLeave.
  ///
  /// In ru, this message translates to:
  /// **'Оставить без цены'**
  String get invNoPriceLeave;

  /// No description provided for @invAutoConfirmTitle.
  ///
  /// In ru, this message translates to:
  /// **'Цена по наценке: {n} поз.'**
  String invAutoConfirmTitle(int n);

  /// No description provided for @invAutoConfirmBody.
  ///
  /// In ru, this message translates to:
  /// **'У этих товаров цена продажи будет поставлена по наценке — она видна в строке. Подтвердить?'**
  String get invAutoConfirmBody;

  /// No description provided for @invAutoConfirmYes.
  ///
  /// In ru, this message translates to:
  /// **'Подтвердить'**
  String get invAutoConfirmYes;

  /// No description provided for @invRemoveRow.
  ///
  /// In ru, this message translates to:
  /// **'Убрать строку'**
  String get invRemoveRow;

  /// No description provided for @invAdd.
  ///
  /// In ru, this message translates to:
  /// **'Добавить в приход · {n}'**
  String invAdd(int n);

  /// No description provided for @invAddFix.
  ///
  /// In ru, this message translates to:
  /// **'Исправьте отмеченные строки'**
  String get invAddFix;

  /// No description provided for @invAdding.
  ///
  /// In ru, this message translates to:
  /// **'Готовим строки…'**
  String get invAdding;

  /// No description provided for @invMerged.
  ///
  /// In ru, this message translates to:
  /// **'Повторы товара в накладной объединены: {n}'**
  String invMerged(int n);

  /// No description provided for @invErrTooBig.
  ///
  /// In ru, this message translates to:
  /// **'Файл больше 10 МБ — такую накладную не открыть'**
  String get invErrTooBig;

  /// No description provided for @invErrEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Файл пустой'**
  String get invErrEmpty;

  /// No description provided for @invErrPdf.
  ///
  /// In ru, this message translates to:
  /// **'Это PDF или фото. Их читает «Умная камера» (кнопка ниже)'**
  String get invErrPdf;

  /// No description provided for @invErrXls.
  ///
  /// In ru, this message translates to:
  /// **'Старый формат Excel (.xls) не читается — сохраните файл как .xlsx или .csv'**
  String get invErrXls;

  /// No description provided for @invErrBroken.
  ///
  /// In ru, this message translates to:
  /// **'Файл повреждён или это не накладная'**
  String get invErrBroken;

  /// No description provided for @invErrNoTable.
  ///
  /// In ru, this message translates to:
  /// **'В файле не нашли таблицу товаров: нужны столбцы «Наименование», «Количество» и «Цена»'**
  String get invErrNoTable;

  /// No description provided for @invErrUnsafe.
  ///
  /// In ru, this message translates to:
  /// **'XML содержит DTD или внешние сущности — такой файл не открывается из соображений безопасности'**
  String get invErrUnsafe;

  /// No description provided for @invErrTooMany.
  ///
  /// In ru, this message translates to:
  /// **'Слишком много строк (больше 5000)'**
  String get invErrTooMany;

  /// No description provided for @invErrFormat.
  ///
  /// In ru, this message translates to:
  /// **'Неподдерживаемый файл: нужен .xlsx, .csv или .xml'**
  String get invErrFormat;

  /// No description provided for @tsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Режим тестировщика'**
  String get tsTitle;

  /// No description provided for @tsBuildLine.
  ///
  /// In ru, this message translates to:
  /// **'Версия {version} (сборка {build})'**
  String tsBuildLine(String version, String build);

  /// No description provided for @tsTestBuild.
  ///
  /// In ru, this message translates to:
  /// **'тестовая сборка'**
  String get tsTestBuild;

  /// No description provided for @tsDevice.
  ///
  /// In ru, this message translates to:
  /// **'Устройство'**
  String get tsDevice;

  /// No description provided for @tsDeviceId.
  ///
  /// In ru, this message translates to:
  /// **'ID устройства: {id}'**
  String tsDeviceId(String id);

  /// No description provided for @tsDeviceNameTitle.
  ///
  /// In ru, this message translates to:
  /// **'Название устройства'**
  String get tsDeviceNameTitle;

  /// No description provided for @tsDeviceNameHint.
  ///
  /// In ru, this message translates to:
  /// **'Например: телефон кассира'**
  String get tsDeviceNameHint;

  /// No description provided for @tsRename.
  ///
  /// In ru, this message translates to:
  /// **'Назвать устройство'**
  String get tsRename;

  /// No description provided for @tsScreenLine.
  ///
  /// In ru, this message translates to:
  /// **'Экран {w}×{h} dp, шрифт ×{scale}, язык {lang}'**
  String tsScreenLine(String w, String h, String scale, String lang);

  /// No description provided for @tsSummary.
  ///
  /// In ru, this message translates to:
  /// **'Проверено {done} из {total}, проблем: {issues}'**
  String tsSummary(String done, String total, String issues);

  /// No description provided for @tsVersionFilter.
  ///
  /// In ru, this message translates to:
  /// **'Версия'**
  String get tsVersionFilter;

  /// No description provided for @tsVersionCurrent.
  ///
  /// In ru, this message translates to:
  /// **'{v} (текущая)'**
  String tsVersionCurrent(String v);

  /// No description provided for @tsAreaProgress.
  ///
  /// In ru, this message translates to:
  /// **'{done} из {total}'**
  String tsAreaProgress(String done, String total);

  /// No description provided for @tsChanged.
  ///
  /// In ru, this message translates to:
  /// **'Что изменилось'**
  String get tsChanged;

  /// No description provided for @tsHowTo.
  ///
  /// In ru, this message translates to:
  /// **'Как проверить'**
  String get tsHowTo;

  /// No description provided for @tsSevMoney.
  ///
  /// In ru, this message translates to:
  /// **'Деньги'**
  String get tsSevMoney;

  /// No description provided for @tsSevImportant.
  ///
  /// In ru, this message translates to:
  /// **'Важное'**
  String get tsSevImportant;

  /// No description provided for @tsSevNormal.
  ///
  /// In ru, this message translates to:
  /// **'Обычное'**
  String get tsSevNormal;

  /// No description provided for @tsMarkOk.
  ///
  /// In ru, this message translates to:
  /// **'Проверено'**
  String get tsMarkOk;

  /// No description provided for @tsMarkIssue.
  ///
  /// In ru, this message translates to:
  /// **'Есть проблема'**
  String get tsMarkIssue;

  /// No description provided for @tsNotChecked.
  ///
  /// In ru, this message translates to:
  /// **'Не проверено'**
  String get tsNotChecked;

  /// No description provided for @tsCheckedAt.
  ///
  /// In ru, this message translates to:
  /// **'Проверено {when}'**
  String tsCheckedAt(String when);

  /// No description provided for @tsIssueAt.
  ///
  /// In ru, this message translates to:
  /// **'Проблема {when}'**
  String tsIssueAt(String when);

  /// No description provided for @tsNoComment.
  ///
  /// In ru, this message translates to:
  /// **'Без комментария'**
  String get tsNoComment;

  /// No description provided for @tsUndoHint.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите ещё раз, чтобы снять отметку'**
  String get tsUndoHint;

  /// No description provided for @tsCountNone.
  ///
  /// In ru, this message translates to:
  /// **'Пока не проверено ни на одном устройстве'**
  String get tsCountNone;

  /// No description provided for @tsCountLocalOk.
  ///
  /// In ru, this message translates to:
  /// **'Проверено: 1 устройство (это)'**
  String get tsCountLocalOk;

  /// No description provided for @tsCountLocalIssue.
  ///
  /// In ru, this message translates to:
  /// **'Проблема: 1 устройство (это)'**
  String get tsCountLocalIssue;

  /// No description provided for @tsCountShared.
  ///
  /// In ru, this message translates to:
  /// **'Проверено на устройствах: {ok} · проблема на устройствах: {issue}'**
  String tsCountShared(String ok, String issue);

  /// No description provided for @tsSyncOff.
  ///
  /// In ru, this message translates to:
  /// **'Общий счётчик недоступен (нужны права или сервер)'**
  String get tsSyncOff;

  /// No description provided for @tsRefresh.
  ///
  /// In ru, this message translates to:
  /// **'Обновить счётчики'**
  String get tsRefresh;

  /// No description provided for @tsCopyReport.
  ///
  /// In ru, this message translates to:
  /// **'Скопировать отчёт'**
  String get tsCopyReport;

  /// No description provided for @tsShareReport.
  ///
  /// In ru, this message translates to:
  /// **'Отправить отчёт'**
  String get tsShareReport;

  /// No description provided for @tsCopied.
  ///
  /// In ru, this message translates to:
  /// **'Отчёт скопирован — вставьте его в сообщение'**
  String get tsCopied;

  /// No description provided for @tsIssueTitle.
  ///
  /// In ru, this message translates to:
  /// **'Что не так?'**
  String get tsIssueTitle;

  /// No description provided for @tsIssueHint.
  ///
  /// In ru, this message translates to:
  /// **'Опишите проблему'**
  String get tsIssueHint;

  /// No description provided for @tsAttachShot.
  ///
  /// In ru, this message translates to:
  /// **'Прикрепить скриншот'**
  String get tsAttachShot;

  /// No description provided for @tsShotAttached.
  ///
  /// In ru, this message translates to:
  /// **'Скриншот прикреплён'**
  String get tsShotAttached;

  /// No description provided for @tsShotRemove.
  ///
  /// In ru, this message translates to:
  /// **'Убрать скриншот'**
  String get tsShotRemove;

  /// No description provided for @tsEditComment.
  ///
  /// In ru, this message translates to:
  /// **'Изменить комментарий'**
  String get tsEditComment;

  /// No description provided for @tsEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Для этой версии нет пунктов'**
  String get tsEmpty;

  /// No description provided for @tsCodeTitle.
  ///
  /// In ru, this message translates to:
  /// **'Код тестировщика'**
  String get tsCodeTitle;

  /// No description provided for @tsCodeHint.
  ///
  /// In ru, this message translates to:
  /// **'Введите код'**
  String get tsCodeHint;

  /// No description provided for @tsCodeOn.
  ///
  /// In ru, this message translates to:
  /// **'Режим тестировщика включён: нажмите на логотип 5 раз'**
  String get tsCodeOn;

  /// No description provided for @tsCodeBad.
  ///
  /// In ru, this message translates to:
  /// **'Код не подходит'**
  String get tsCodeBad;

  /// No description provided for @tsTapMore.
  ///
  /// In ru, this message translates to:
  /// **'Режим тестировщика: осталось нажатий — {n}'**
  String tsTapMore(int n);

  /// No description provided for @pdNoRights.
  ///
  /// In ru, this message translates to:
  /// **'Удалять товары может сотрудник с правом «Склад» или администратор.'**
  String get pdNoRights;

  /// No description provided for @pdGone.
  ///
  /// In ru, this message translates to:
  /// **'Товара уже нет на сервере — убрал его и с телефона.'**
  String get pdGone;

  /// No description provided for @pdRefused.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не разрешил удалить товар: {msg}. Если он уже в продажах или документах, спишите остаток вместо удаления.'**
  String pdRefused(String msg);

  /// No description provided for @pdOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером — товар НЕ удалён. Повторите, когда сеть появится.'**
  String get pdOffline;

  /// No description provided for @pdFailed.
  ///
  /// In ru, this message translates to:
  /// **'Товар не удалён: {msg}'**
  String pdFailed(String msg);

  /// No description provided for @pdQueueBlock.
  ///
  /// In ru, this message translates to:
  /// **'С этим товаром есть неотправленные операции: {n}. Дождитесь отправки и повторите.'**
  String pdQueueBlock(int n);

  /// No description provided for @pdAuditFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалён'**
  String get pdAuditFail;

  /// No description provided for @pdAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить «{name}»? Товар исчезнет из каталога NurCRM, с кассы и из мобилки. Отменить это нельзя.'**
  String pdAsk(String name);

  /// No description provided for @pdStockWarn.
  ///
  /// In ru, this message translates to:
  /// **'На складе {qty} {unit}. Остаток пропадёт вместе с товаром. Если товар не нужен, лучше сначала списать остаток.'**
  String pdStockWarn(String qty, String unit);

  /// No description provided for @pdTypeName.
  ///
  /// In ru, this message translates to:
  /// **'Для подтверждения введите название товара:'**
  String get pdTypeName;

  /// No description provided for @pdTypeHint.
  ///
  /// In ru, this message translates to:
  /// **'Регистр не важен'**
  String get pdTypeHint;

  /// No description provided for @ctTitle.
  ///
  /// In ru, this message translates to:
  /// **'Умная камера'**
  String get ctTitle;

  /// No description provided for @ctAngleFront.
  ///
  /// In ru, this message translates to:
  /// **'спереди'**
  String get ctAngleFront;

  /// No description provided for @ctAngleBack.
  ///
  /// In ru, this message translates to:
  /// **'сзади'**
  String get ctAngleBack;

  /// No description provided for @ctAngleSide.
  ///
  /// In ru, this message translates to:
  /// **'сбоку'**
  String get ctAngleSide;

  /// No description provided for @ctCount.
  ///
  /// In ru, this message translates to:
  /// **'Эталонов: {n} из {a}'**
  String ctCount(int n, int a);

  /// No description provided for @ctNone.
  ///
  /// In ru, this message translates to:
  /// **'Не обучена: по фото товар пока не узнаётся точно'**
  String get ctNone;

  /// No description provided for @ctTrained.
  ///
  /// In ru, this message translates to:
  /// **'Обучена: при продаже товар узнаётся по этим снимкам'**
  String get ctTrained;

  /// No description provided for @ctTrain.
  ///
  /// In ru, this message translates to:
  /// **'Обучить камеру'**
  String get ctTrain;

  /// No description provided for @ctReset.
  ///
  /// In ru, this message translates to:
  /// **'Сбросить эталоны'**
  String get ctReset;

  /// No description provided for @ctResetAsk.
  ///
  /// In ru, this message translates to:
  /// **'Убрать все эталонные снимки этого товара с телефона? Фото в NurCRM останутся.'**
  String get ctResetAsk;

  /// No description provided for @ctSaved.
  ///
  /// In ru, this message translates to:
  /// **'Эталон сохранён'**
  String get ctSaved;

  /// No description provided for @ctRemoved.
  ///
  /// In ru, this message translates to:
  /// **'Эталон убран'**
  String get ctRemoved;

  /// No description provided for @ctShotHint.
  ///
  /// In ru, this message translates to:
  /// **'Товар целиком в рамке, {angle}'**
  String ctShotHint(String angle);

  /// No description provided for @ctBarcodeNone.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкода нет — отсканируйте его'**
  String get ctBarcodeNone;

  /// No description provided for @ctBarcodeOk.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод: {code}'**
  String ctBarcodeOk(String code);

  /// No description provided for @ctNote.
  ///
  /// In ru, this message translates to:
  /// **'Снимки хранятся на этом телефоне. «Обучить камеру» — полный курс до 5 снимков и штрихкод; он ещё добавляет фото товара в NurCRM.'**
  String get ctNote;

  /// No description provided for @ctSlot.
  ///
  /// In ru, this message translates to:
  /// **'Фото {n}'**
  String ctSlot(int n);

  /// No description provided for @ctSlotAdd.
  ///
  /// In ru, this message translates to:
  /// **'Фото {n}: снять {angle}'**
  String ctSlotAdd(int n, String angle);

  /// No description provided for @ctSlotRetake.
  ///
  /// In ru, this message translates to:
  /// **'Фото {n}: переснять'**
  String ctSlotRetake(int n);

  /// No description provided for @ctRemove.
  ///
  /// In ru, this message translates to:
  /// **'Убрать'**
  String get ctRemove;

  /// No description provided for @camPickTitle.
  ///
  /// In ru, this message translates to:
  /// **'Похоже на — выберите, если это он'**
  String get camPickTitle;

  /// No description provided for @camFromGallery.
  ///
  /// In ru, this message translates to:
  /// **'Из галереи'**
  String get camFromGallery;

  /// No description provided for @camFromFile.
  ///
  /// In ru, this message translates to:
  /// **'Из файла'**
  String get camFromFile;

  /// No description provided for @camInvoiceSrcHint.
  ///
  /// In ru, this message translates to:
  /// **'Накладную можно сфотографировать, выбрать из галереи или из файла: фото, PDF, Excel, CSV, XML.'**
  String get camInvoiceSrcHint;

  /// No description provided for @camPageOf.
  ///
  /// In ru, this message translates to:
  /// **'Фото {n} из {a}'**
  String camPageOf(int n, int a);

  /// No description provided for @camFileNoProcure.
  ///
  /// In ru, this message translates to:
  /// **'Загрузка файла накладной — с правом «Закупки». Сфотографируйте накладную — строки появятся здесь.'**
  String get camFileNoProcure;

  /// No description provided for @camFileTooBig.
  ///
  /// In ru, this message translates to:
  /// **'Файл больше 8 МБ — выберите меньше или сфотографируйте накладную.'**
  String get camFileTooBig;

  /// No description provided for @camFileBadType.
  ///
  /// In ru, this message translates to:
  /// **'Такой файл не подходит. Нужны Excel (xlsx), CSV, XML, TXT, PDF или фото.'**
  String get camFileBadType;

  /// No description provided for @camFileReadFail.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось прочитать файл.'**
  String get camFileReadFail;

  /// No description provided for @recvFoundGlobal.
  ///
  /// In ru, this message translates to:
  /// **'Найдено в справочнике NurCRM: «{name}»'**
  String recvFoundGlobal(String name);

  /// No description provided for @recvAddProduct.
  ///
  /// In ru, this message translates to:
  /// **'Завести товар'**
  String get recvAddProduct;

  /// No description provided for @recvLooksLike.
  ///
  /// In ru, this message translates to:
  /// **'Похоже на ваш «{name}»'**
  String recvLooksLike(String name);

  /// No description provided for @recvBindCode.
  ///
  /// In ru, this message translates to:
  /// **'Привязать штрихкод'**
  String get recvBindCode;

  /// No description provided for @recvTypo.
  ///
  /// In ru, this message translates to:
  /// **'Опечатка в штрихкоде карточки «{name}»: записано {stored}, верный {code}'**
  String recvTypo(String name, String stored, String code);

  /// No description provided for @recvFixCode.
  ///
  /// In ru, this message translates to:
  /// **'Исправить'**
  String get recvFixCode;

  /// No description provided for @recvBound.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод привязан к «{name}»'**
  String recvBound(String name);

  /// No description provided for @recvFixed.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод исправлен'**
  String get recvFixed;

  /// No description provided for @recvOffline.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не ответил'**
  String get recvOffline;

  /// No description provided for @recvOfflineHint.
  ///
  /// In ru, this message translates to:
  /// **'{code} · не удалось проверить: нет связи с сервером. Это не значит, что товара нет — проверьте снова, когда появится сеть'**
  String recvOfflineHint(String code);

  /// No description provided for @recvRetry.
  ///
  /// In ru, this message translates to:
  /// **'Проверить снова'**
  String get recvRetry;

  /// No description provided for @recvNoRight.
  ///
  /// In ru, this message translates to:
  /// **'Завести, привязать или исправить может сотрудник с правом «Склад».'**
  String get recvNoRight;

  /// No description provided for @recvSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищу {code} на сервере и в справочнике…'**
  String recvSearching(String code);

  /// No description provided for @pkTitle.
  ///
  /// In ru, this message translates to:
  /// **'Упаковки / поштучная продажа'**
  String get pkTitle;

  /// No description provided for @pkSwitch.
  ///
  /// In ru, this message translates to:
  /// **'Продавать поштучно из упаковки'**
  String get pkSwitch;

  /// No description provided for @pkSwitchHint.
  ///
  /// In ru, this message translates to:
  /// **'Например, пачка сигарет или упаковка воды 6 шт: можно продать и упаковкой, и штукой. Остаток ведётся в упаковках.'**
  String get pkSwitchHint;

  /// No description provided for @pkName.
  ///
  /// In ru, this message translates to:
  /// **'Название упаковки'**
  String get pkName;

  /// No description provided for @pkNameHint.
  ///
  /// In ru, this message translates to:
  /// **'Пачка, блок, коробка'**
  String get pkNameHint;

  /// No description provided for @pkQty.
  ///
  /// In ru, this message translates to:
  /// **'Штук в упаковке'**
  String get pkQty;

  /// No description provided for @pkPackPrice.
  ///
  /// In ru, this message translates to:
  /// **'Цена упаковки: {price} сом (это цена продажи выше)'**
  String pkPackPrice(String price);

  /// No description provided for @pkPiecePrice.
  ///
  /// In ru, this message translates to:
  /// **'Цена штуки'**
  String get pkPiecePrice;

  /// No description provided for @pkAuto.
  ///
  /// In ru, this message translates to:
  /// **'Авто'**
  String get pkAuto;

  /// No description provided for @pkAutoTip.
  ///
  /// In ru, this message translates to:
  /// **'Посчитать цену штуки заново: цена упаковки ÷ штук'**
  String get pkAutoTip;

  /// No description provided for @pkMarkup.
  ///
  /// In ru, this message translates to:
  /// **'Наценка штуки: {n} %'**
  String pkMarkup(int n);

  /// No description provided for @pkBelowCost.
  ///
  /// In ru, this message translates to:
  /// **'Штука дешевле закупки ({cost} сом)'**
  String pkBelowCost(String cost);

  /// No description provided for @pkQtyBad.
  ///
  /// In ru, this message translates to:
  /// **'Штук в упаковке — целое число, не меньше 2'**
  String get pkQtyBad;

  /// No description provided for @pkPieceBad.
  ///
  /// In ru, this message translates to:
  /// **'Укажите цену штуки'**
  String get pkPieceBad;

  /// No description provided for @pkMismatch.
  ///
  /// In ru, this message translates to:
  /// **'{qty} шт × {piece} сом = {sum} сом, а упаковка стоит {pack} сом — расхождение больше 5 %. Сохранить так?'**
  String pkMismatch(String qty, String piece, String sum, String pack);

  /// No description provided for @pkMismatchTitle.
  ///
  /// In ru, this message translates to:
  /// **'Цены штуки и упаковки расходятся'**
  String get pkMismatchTitle;

  /// No description provided for @pkWeightBlocked.
  ///
  /// In ru, this message translates to:
  /// **'Весовой товар (кг) нельзя продавать поштучно из упаковки.'**
  String get pkWeightBlocked;

  /// No description provided for @pkMulti.
  ///
  /// In ru, this message translates to:
  /// **'У товара несколько упаковок — их правят на сайте или кассе.'**
  String get pkMulti;

  /// No description provided for @pkQuick.
  ///
  /// In ru, this message translates to:
  /// **'Быстро'**
  String get pkQuick;

  /// No description provided for @pkWordPack.
  ///
  /// In ru, this message translates to:
  /// **'Пачка'**
  String get pkWordPack;

  /// No description provided for @pkWordPackage.
  ///
  /// In ru, this message translates to:
  /// **'Упаковка'**
  String get pkWordPackage;

  /// No description provided for @pkWordCrate.
  ///
  /// In ru, this message translates to:
  /// **'Ящик'**
  String get pkWordCrate;

  /// No description provided for @pkWordBlock.
  ///
  /// In ru, this message translates to:
  /// **'Блок'**
  String get pkWordBlock;

  /// No description provided for @pkWordBox.
  ///
  /// In ru, this message translates to:
  /// **'Коробка'**
  String get pkWordBox;

  /// No description provided for @pkPcs.
  ///
  /// In ru, this message translates to:
  /// **'шт'**
  String get pkPcs;

  /// No description provided for @pkChoiceTitle.
  ///
  /// In ru, this message translates to:
  /// **'Как продать?'**
  String get pkChoiceTitle;

  /// No description provided for @pkChoicePiece.
  ///
  /// In ru, this message translates to:
  /// **'Штука'**
  String get pkChoicePiece;

  /// No description provided for @pkChoiceStock.
  ///
  /// In ru, this message translates to:
  /// **'Остаток: {stock}'**
  String pkChoiceStock(String stock);

  /// No description provided for @pkLinePiece.
  ///
  /// In ru, this message translates to:
  /// **'шт. из «{name}»'**
  String pkLinePiece(String name);

  /// No description provided for @pkQtyInPacks.
  ///
  /// In ru, this message translates to:
  /// **'Количество вводится в упаковках: 12 — это 12 пачек, штуки продаются из них долями.'**
  String get pkQtyInPacks;

  /// No description provided for @pkPackShort.
  ///
  /// In ru, this message translates to:
  /// **'уп.'**
  String get pkPackShort;

  /// No description provided for @pkNoPackId.
  ///
  /// In ru, this message translates to:
  /// **'Упаковка ещё не сохранена на сервере — сначала обновите каталог.'**
  String get pkNoPackId;

  /// No description provided for @camNotThis.
  ///
  /// In ru, this message translates to:
  /// **'Не тот товар'**
  String get camNotThis;

  /// No description provided for @camNotThisDone.
  ///
  /// In ru, this message translates to:
  /// **'Запомненное название забыто — выберите товар заново.'**
  String get camNotThisDone;

  /// No description provided for @camAliasesTitle.
  ///
  /// In ru, this message translates to:
  /// **'Запомненные названия:'**
  String get camAliasesTitle;

  /// No description provided for @camAliasForget.
  ///
  /// In ru, this message translates to:
  /// **'Забыть название'**
  String get camAliasForget;

  /// No description provided for @invDupPostedNow.
  ///
  /// In ru, this message translates to:
  /// **'Эта накладная уже проведена раньше (на этом телефоне или на кассе). Если провести приход ещё раз, остаток и долг поставщику удвоятся.'**
  String get invDupPostedNow;

  /// No description provided for @invSupOtherDoc.
  ///
  /// In ru, this message translates to:
  /// **'В этом приходе уже есть накладная другого поставщика. Сначала проведите её, потом загрузите эту.'**
  String get invSupOtherDoc;

  /// No description provided for @invSupConflictTitle.
  ///
  /// In ru, this message translates to:
  /// **'Чей это приход?'**
  String get invSupConflictTitle;

  /// No description provided for @invSupConflictBody.
  ///
  /// In ru, this message translates to:
  /// **'Накладная: {doc}. В приходе выбран: {keep}. Приход и долг запишутся на одного поставщика — выберите.'**
  String invSupConflictBody(String doc, String keep);

  /// No description provided for @invSupConflictKeep.
  ///
  /// In ru, this message translates to:
  /// **'Оставить: {name}'**
  String invSupConflictKeep(String name);

  /// No description provided for @invSupConflictDoc.
  ///
  /// In ru, this message translates to:
  /// **'Из накладной: {name}'**
  String invSupConflictDoc(String name);

  /// No description provided for @recvCostAvg.
  ///
  /// In ru, this message translates to:
  /// **'Закупка пересчитана как средняя по количеству у позиций: {n}'**
  String recvCostAvg(int n);

  /// No description provided for @invPackWarn.
  ///
  /// In ru, this message translates to:
  /// **'В накладной «{unit}» — это упаковка, а товар «{name}» считается в «{pu}». Выберите, как принять: иначе упаковки попадут в остаток как штуки по цене упаковки.'**
  String invPackWarn(String unit, String name, String pu);

  /// No description provided for @invPackSize.
  ///
  /// In ru, this message translates to:
  /// **'Штук в упаковке'**
  String get invPackSize;

  /// No description provided for @invPackToPieces.
  ///
  /// In ru, this message translates to:
  /// **'Пересчитать в штуки'**
  String get invPackToPieces;

  /// No description provided for @invPackAsIs.
  ///
  /// In ru, this message translates to:
  /// **'Принять как есть'**
  String get invPackAsIs;

  /// No description provided for @invPackBad.
  ///
  /// In ru, this message translates to:
  /// **'Укажите, сколько штук в упаковке: целое число от 2.'**
  String get invPackBad;

  /// No description provided for @invPackDonePieces.
  ///
  /// In ru, this message translates to:
  /// **'1 упак. = {n} шт → {qty} шт по {cost} сом'**
  String invPackDonePieces(int n, String qty, String cost);

  /// No description provided for @invPackDoneAsIs.
  ///
  /// In ru, this message translates to:
  /// **'Принято как есть: остаток вырастет на {qty} {unit}, закупка {cost} сом за {unit}'**
  String invPackDoneAsIs(String qty, String unit, String cost);

  /// No description provided for @invPackChange.
  ///
  /// In ru, this message translates to:
  /// **'Изменить'**
  String get invPackChange;

  /// No description provided for @pieceSaleMode.
  ///
  /// In ru, this message translates to:
  /// **'Продавать поштучно из упаковки'**
  String get pieceSaleMode;

  /// No description provided for @pieceSaleModeSub.
  ///
  /// In ru, this message translates to:
  /// **'Выключите, если сервер списывает целые пачки вместо штук. Тогда такой товар продаётся только упаковкой.'**
  String get pieceSaleModeSub;

  /// No description provided for @pieceSaleTesterWarn.
  ///
  /// In ru, this message translates to:
  /// **'Тест: поштучная продажа из упаковки ещё не подтверждена сервером. После оплаты проверьте остаток товара.'**
  String get pieceSaleTesterWarn;

  /// No description provided for @pieceStockMismatch.
  ///
  /// In ru, this message translates to:
  /// **'Остаток на сервере после продажи штуки не сошёлся: {list}. Проверьте остаток товара и сообщите администратору.'**
  String pieceStockMismatch(String list);

  /// No description provided for @klScStale.
  ///
  /// In ru, this message translates to:
  /// **'Код устарел — отсканируйте снова'**
  String get klScStale;

  /// No description provided for @klScBusy.
  ///
  /// In ru, this message translates to:
  /// **'Идёт оплата — сканируйте после неё'**
  String get klScBusy;

  /// No description provided for @invCurrencyOk.
  ///
  /// In ru, this message translates to:
  /// **'Цены в {cur}, а приход ведётся в сомах. Добавить как есть (1 {cur} = 1 сом) — я проверил суммы'**
  String invCurrencyOk(String cur);

  /// No description provided for @invGrossOnly.
  ///
  /// In ru, this message translates to:
  /// **'В файле только цены с НДС. Закупка пересчитана без НДС по ставке строки (нет ставки — взята цена с НДС). Проверьте закупку.'**
  String get invGrossOnly;

  /// No description provided for @invUnitCheck.
  ///
  /// In ru, this message translates to:
  /// **'Проверьте · единица: в накладной «{inv}», у товара «{item}»'**
  String invUnitCheck(String inv, String item);

  /// No description provided for @empAdd.
  ///
  /// In ru, this message translates to:
  /// **'Новый сотрудник'**
  String get empAdd;

  /// No description provided for @empCard.
  ///
  /// In ru, this message translates to:
  /// **'Карточка сотрудника'**
  String get empCard;

  /// No description provided for @empSectionData.
  ///
  /// In ru, this message translates to:
  /// **'Данные сотрудника'**
  String get empSectionData;

  /// No description provided for @empSectionRights.
  ///
  /// In ru, this message translates to:
  /// **'Доступы'**
  String get empSectionRights;

  /// No description provided for @empFirstName.
  ///
  /// In ru, this message translates to:
  /// **'Имя'**
  String get empFirstName;

  /// No description provided for @empLastName.
  ///
  /// In ru, this message translates to:
  /// **'Фамилия'**
  String get empLastName;

  /// No description provided for @empMiddleName.
  ///
  /// In ru, this message translates to:
  /// **'Отчество'**
  String get empMiddleName;

  /// No description provided for @empEmail.
  ///
  /// In ru, this message translates to:
  /// **'Почта (логин для входа)'**
  String get empEmail;

  /// No description provided for @empPhone.
  ///
  /// In ru, this message translates to:
  /// **'Телефон'**
  String get empPhone;

  /// No description provided for @empTrack.
  ///
  /// In ru, this message translates to:
  /// **'Номер сотрудника'**
  String get empTrack;

  /// No description provided for @empRole.
  ///
  /// In ru, this message translates to:
  /// **'Должность'**
  String get empRole;

  /// No description provided for @empBirth.
  ///
  /// In ru, this message translates to:
  /// **'Дата рождения'**
  String get empBirth;

  /// No description provided for @empHire.
  ///
  /// In ru, this message translates to:
  /// **'Дата найма'**
  String get empHire;

  /// No description provided for @empAddress.
  ///
  /// In ru, this message translates to:
  /// **'Адрес'**
  String get empAddress;

  /// No description provided for @empComment.
  ///
  /// In ru, this message translates to:
  /// **'Комментарий'**
  String get empComment;

  /// No description provided for @empClearDate.
  ///
  /// In ru, this message translates to:
  /// **'Очистить дату'**
  String get empClearDate;

  /// No description provided for @empRequired.
  ///
  /// In ru, this message translates to:
  /// **'Заполните поле'**
  String get empRequired;

  /// No description provided for @empEmailBad.
  ///
  /// In ru, this message translates to:
  /// **'Введите почту полностью, например aibek@mail.kg'**
  String get empEmailBad;

  /// No description provided for @empPhoneBad.
  ///
  /// In ru, this message translates to:
  /// **'Телефон: от 9 до 15 цифр, можно с «+»'**
  String get empPhoneBad;

  /// No description provided for @empSaved.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник сохранён.'**
  String get empSaved;

  /// No description provided for @empCreated.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник добавлен.'**
  String get empCreated;

  /// No description provided for @empNothingChanged.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не изменено.'**
  String get empNothingChanged;

  /// No description provided for @empSearch.
  ///
  /// In ru, this message translates to:
  /// **'Поиск: имя, почта, телефон'**
  String get empSearch;

  /// No description provided for @empFilterActive.
  ///
  /// In ru, this message translates to:
  /// **'Работают'**
  String get empFilterActive;

  /// No description provided for @empFilterDismissed.
  ///
  /// In ru, this message translates to:
  /// **'Уволены'**
  String get empFilterDismissed;

  /// No description provided for @empDismissedTag.
  ///
  /// In ru, this message translates to:
  /// **'уволен'**
  String get empDismissedTag;

  /// No description provided for @empCount.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудников: {n}'**
  String empCount(int n);

  /// No description provided for @empNothingFound.
  ///
  /// In ru, this message translates to:
  /// **'Никого не найдено.'**
  String get empNothingFound;

  /// No description provided for @empDismiss.
  ///
  /// In ru, this message translates to:
  /// **'Уволить'**
  String get empDismiss;

  /// No description provided for @empRestore.
  ///
  /// In ru, this message translates to:
  /// **'Восстановить'**
  String get empRestore;

  /// No description provided for @empDismissAsk.
  ///
  /// In ru, this message translates to:
  /// **'Уволить {name}? Он больше не сможет войти в программу. Продажи и смены сохранятся.'**
  String empDismissAsk(String name);

  /// No description provided for @empRestoreAsk.
  ///
  /// In ru, this message translates to:
  /// **'Восстановить {name}? Он снова сможет войти в программу.'**
  String empRestoreAsk(String name);

  /// No description provided for @empDismissedDone.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник уволен.'**
  String get empDismissedDone;

  /// No description provided for @empRestoredDone.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник восстановлен.'**
  String get empRestoredDone;

  /// No description provided for @empDismissStill.
  ///
  /// In ru, this message translates to:
  /// **'Сервер принял запрос, но сотрудник остался в списке. Удалите его на сайте app.nurcrm.kg.'**
  String get empDismissStill;

  /// No description provided for @empResetPwd.
  ///
  /// In ru, this message translates to:
  /// **'Сбросить пароль'**
  String get empResetPwd;

  /// No description provided for @empResetAsk.
  ///
  /// In ru, this message translates to:
  /// **'Сбросить пароль {name}? Старый пароль перестанет работать, новый покажем один раз.'**
  String empResetAsk(String name);

  /// No description provided for @empPasswordTitle.
  ///
  /// In ru, this message translates to:
  /// **'Пароль сотрудника'**
  String get empPasswordTitle;

  /// No description provided for @empPasswordNote.
  ///
  /// In ru, this message translates to:
  /// **'Логин: {email}. Пароль показывается один раз — передайте его сотруднику сейчас.'**
  String empPasswordNote(String email);

  /// No description provided for @empCopy.
  ///
  /// In ru, this message translates to:
  /// **'Копировать пароль'**
  String get empCopy;

  /// No description provided for @empCopied.
  ///
  /// In ru, this message translates to:
  /// **'Скопировано.'**
  String get empCopied;

  /// No description provided for @empFeatureMissing.
  ///
  /// In ru, this message translates to:
  /// **'Сервер пока не поддерживает это действие.'**
  String get empFeatureMissing;

  /// No description provided for @empListDenied.
  ///
  /// In ru, this message translates to:
  /// **'Нет права «Сотрудники» — список недоступен. Обратитесь к владельцу.'**
  String get empListDenied;

  /// No description provided for @empErrBad.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не принял данные. Проверьте поля.'**
  String get empErrBad;

  /// No description provided for @empErrEmail.
  ///
  /// In ru, this message translates to:
  /// **'Эта почта уже занята или записана неверно.'**
  String get empErrEmail;

  /// No description provided for @empErr403.
  ///
  /// In ru, this message translates to:
  /// **'Нет права на это действие. Обратитесь к владельцу.'**
  String get empErr403;

  /// No description provided for @empErr404.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудник не найден на сервере — обновите список.'**
  String get empErr404;

  /// No description provided for @empErr409.
  ///
  /// In ru, this message translates to:
  /// **'Такой сотрудник уже есть или данные успели измениться. Обновите список.'**
  String get empErr409;

  /// No description provided for @empErr429.
  ///
  /// In ru, this message translates to:
  /// **'Слишком много запросов. Подождите минуту и повторите.'**
  String get empErr429;

  /// No description provided for @empErr5xx.
  ///
  /// In ru, this message translates to:
  /// **'Ошибка сервера. Данные не изменены — повторите позже.'**
  String get empErr5xx;

  /// No description provided for @rightUsePos.
  ///
  /// In ru, this message translates to:
  /// **'Работа на кассе'**
  String get rightUsePos;

  /// No description provided for @rightSalaryView.
  ///
  /// In ru, this message translates to:
  /// **'Зарплата: смотреть'**
  String get rightSalaryView;

  /// No description provided for @rightSalaryEdit.
  ///
  /// In ru, this message translates to:
  /// **'Зарплата: выплачивать'**
  String get rightSalaryEdit;

  /// No description provided for @rightEmployeesView.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудники: смотреть'**
  String get rightEmployeesView;

  /// No description provided for @rightEmployeesEdit.
  ///
  /// In ru, this message translates to:
  /// **'Сотрудники: править'**
  String get rightEmployeesEdit;

  /// No description provided for @rightsReadOnly.
  ///
  /// In ru, this message translates to:
  /// **'Доступы можно только смотреть: правит их владелец или тот, у кого открыты «Настройки».'**
  String get rightsReadOnly;

  /// No description provided for @unitNamePcs.
  ///
  /// In ru, this message translates to:
  /// **'Штука'**
  String get unitNamePcs;

  /// No description provided for @unitNameKg.
  ///
  /// In ru, this message translates to:
  /// **'Килограмм'**
  String get unitNameKg;

  /// No description provided for @unitNameG.
  ///
  /// In ru, this message translates to:
  /// **'Грамм'**
  String get unitNameG;

  /// No description provided for @unitNameL.
  ///
  /// In ru, this message translates to:
  /// **'Литр'**
  String get unitNameL;

  /// No description provided for @unitNameMl.
  ///
  /// In ru, this message translates to:
  /// **'Миллилитр'**
  String get unitNameMl;

  /// No description provided for @unitNameM.
  ///
  /// In ru, this message translates to:
  /// **'Метр'**
  String get unitNameM;

  /// No description provided for @unitNamePack.
  ///
  /// In ru, this message translates to:
  /// **'Упаковка'**
  String get unitNamePack;

  /// No description provided for @unitNamePair.
  ///
  /// In ru, this message translates to:
  /// **'Пара'**
  String get unitNamePair;

  /// No description provided for @unitNameSet.
  ///
  /// In ru, this message translates to:
  /// **'Комплект'**
  String get unitNameSet;

  /// No description provided for @unitCustom.
  ///
  /// In ru, this message translates to:
  /// **'Своя'**
  String get unitCustom;

  /// No description provided for @unitCustomTitle.
  ///
  /// In ru, this message translates to:
  /// **'Своя единица'**
  String get unitCustomTitle;

  /// No description provided for @unitCustomHint.
  ///
  /// In ru, this message translates to:
  /// **'Например: рулон, бутылка'**
  String get unitCustomHint;

  /// No description provided for @unitHintFrac.
  ///
  /// In ru, this message translates to:
  /// **'{name}: можно дробное количество, например 0,5'**
  String unitHintFrac(String name);

  /// No description provided for @unitHintWhole.
  ///
  /// In ru, this message translates to:
  /// **'{name}: только целое количество'**
  String unitHintWhole(String name);

  /// No description provided for @unitHintCustom.
  ///
  /// In ru, this message translates to:
  /// **'Своя единица: количество можно дробное'**
  String get unitHintCustom;

  /// No description provided for @nuQtyWhole.
  ///
  /// In ru, this message translates to:
  /// **'Для «{unit}» количество должно быть целым (сейчас {qty}). Выберите кг, л, м… или впишите целое число.'**
  String nuQtyWhole(String unit, String qty);

  /// No description provided for @nuQtyNegative.
  ///
  /// In ru, this message translates to:
  /// **'Количество не может быть меньше нуля.'**
  String get nuQtyNegative;

  /// No description provided for @nuPriceNeed.
  ///
  /// In ru, this message translates to:
  /// **'Укажите цену продажи'**
  String get nuPriceNeed;

  /// No description provided for @bkHintUnits.
  ///
  /// In ru, this message translates to:
  /// **'Единица: шт, кг, г, л, мл, м, упак, пара, компл (понимаются и «штука», «литр», pcs, kg, l, дана, dona…). Цена и количество — можно дробные: 12,75; 0,5.'**
  String get bkHintUnits;

  /// No description provided for @bkErrName.
  ///
  /// In ru, this message translates to:
  /// **'нет названия'**
  String get bkErrName;

  /// No description provided for @bkErrPrice.
  ///
  /// In ru, this message translates to:
  /// **'укажите цену продажи'**
  String get bkErrPrice;

  /// No description provided for @bkErrUnit.
  ///
  /// In ru, this message translates to:
  /// **'единица «{unit}» не распознана — выберите шт, кг, л…'**
  String bkErrUnit(String unit);

  /// No description provided for @bkErrQtyWhole.
  ///
  /// In ru, this message translates to:
  /// **'количество {qty} должно быть целым для «{unit}»'**
  String bkErrQtyWhole(String qty, String unit);

  /// No description provided for @bkErrQtyNeg.
  ///
  /// In ru, this message translates to:
  /// **'количество меньше нуля'**
  String get bkErrQtyNeg;

  /// No description provided for @bkWarnQty.
  ///
  /// In ru, this message translates to:
  /// **'количество не указано — остаток 0'**
  String get bkWarnQty;

  /// No description provided for @bkSetUnit.
  ///
  /// In ru, this message translates to:
  /// **'Установить единицу'**
  String get bkSetUnit;

  /// No description provided for @bkSetPrice.
  ///
  /// In ru, this message translates to:
  /// **'Установить цену'**
  String get bkSetPrice;

  /// No description provided for @bkSetQty.
  ///
  /// In ru, this message translates to:
  /// **'Установить количество'**
  String get bkSetQty;

  /// No description provided for @bkSelectAll.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать все'**
  String get bkSelectAll;

  /// No description provided for @bkSelectBad.
  ///
  /// In ru, this message translates to:
  /// **'С ошибками'**
  String get bkSelectBad;

  /// No description provided for @bkSelectNone.
  ///
  /// In ru, this message translates to:
  /// **'Снять выбор'**
  String get bkSelectNone;

  /// No description provided for @bkSelectedN.
  ///
  /// In ru, this message translates to:
  /// **'Выбрано строк: {n}'**
  String bkSelectedN(int n);

  /// No description provided for @bkSelectFirst.
  ///
  /// In ru, this message translates to:
  /// **'Отметьте строки галочками, чтобы применить ко многим сразу.'**
  String get bkSelectFirst;

  /// No description provided for @bkApplyTo.
  ///
  /// In ru, this message translates to:
  /// **'Применить к {n}'**
  String bkApplyTo(int n);

  /// No description provided for @bkEditRow.
  ///
  /// In ru, this message translates to:
  /// **'Строка товара'**
  String get bkEditRow;

  /// No description provided for @bkResult.
  ///
  /// In ru, this message translates to:
  /// **'Готово {a}, с ошибками {b}'**
  String bkResult(int a, int b);

  /// No description provided for @barcodeDigitsHint.
  ///
  /// In ru, this message translates to:
  /// **'Только цифры, от 4 до 14'**
  String get barcodeDigitsHint;

  /// No description provided for @barcodeBadLen.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод — от 4 до 14 цифр, без букв'**
  String get barcodeBadLen;

  /// No description provided for @infK.
  ///
  /// In ru, this message translates to:
  /// **'тыс'**
  String get infK;

  /// No description provided for @infM.
  ///
  /// In ru, this message translates to:
  /// **'млн'**
  String get infM;

  /// No description provided for @infB.
  ///
  /// In ru, this message translates to:
  /// **'млрд'**
  String get infB;

  /// No description provided for @infNoData.
  ///
  /// In ru, this message translates to:
  /// **'Нет данных за период'**
  String get infNoData;

  /// No description provided for @infNoDataHint.
  ///
  /// In ru, this message translates to:
  /// **'Выберите другой период или проведите продажи'**
  String get infNoDataHint;

  /// No description provided for @infUpdatedAt.
  ///
  /// In ru, this message translates to:
  /// **'Обновлено {time}'**
  String infUpdatedAt(String time);

  /// No description provided for @infCompare.
  ///
  /// In ru, this message translates to:
  /// **'Сравнить с прошлым периодом'**
  String get infCompare;

  /// No description provided for @infPeriodCustom.
  ///
  /// In ru, this message translates to:
  /// **'Свой период'**
  String get infPeriodCustom;

  /// No description provided for @infVsYesterday.
  ///
  /// In ru, this message translates to:
  /// **'к вчера'**
  String get infVsYesterday;

  /// No description provided for @infVsPrevWeek.
  ///
  /// In ru, this message translates to:
  /// **'к прошлой неделе'**
  String get infVsPrevWeek;

  /// No description provided for @infVsPrevMonth.
  ///
  /// In ru, this message translates to:
  /// **'к прошлому месяцу'**
  String get infVsPrevMonth;

  /// No description provided for @infVsPrevPeriod.
  ///
  /// In ru, this message translates to:
  /// **'к прошлому периоду'**
  String get infVsPrevPeriod;

  /// No description provided for @infDeltaUpSem.
  ///
  /// In ru, this message translates to:
  /// **'Выше на {pct} % {vs}'**
  String infDeltaUpSem(String pct, String vs);

  /// No description provided for @infDeltaDownSem.
  ///
  /// In ru, this message translates to:
  /// **'Ниже на {pct} % {vs}'**
  String infDeltaDownSem(String pct, String vs);

  /// No description provided for @infDeltaSameSem.
  ///
  /// In ru, this message translates to:
  /// **'Без изменений {vs}'**
  String infDeltaSameSem(String vs);

  /// No description provided for @infDeltaNew.
  ///
  /// In ru, this message translates to:
  /// **'новое'**
  String get infDeltaNew;

  /// No description provided for @infOther.
  ///
  /// In ru, this message translates to:
  /// **'Прочее'**
  String get infOther;

  /// No description provided for @infShare.
  ///
  /// In ru, this message translates to:
  /// **'Доля'**
  String get infShare;

  /// No description provided for @infDescEmpty.
  ///
  /// In ru, this message translates to:
  /// **'{name}: нет данных'**
  String infDescEmpty(String name);

  /// No description provided for @infDescOne.
  ///
  /// In ru, this message translates to:
  /// **'{name}: {label} — {value} {unit}'**
  String infDescOne(String name, String label, String value, String unit);

  /// No description provided for @infDescBars.
  ///
  /// In ru, this message translates to:
  /// **'{name}: максимум {max} {unit} ({maxLabel}), минимум {min} {unit} ({minLabel}), всего {total} {unit}'**
  String infDescBars(
    String name,
    String max,
    String unit,
    String maxLabel,
    String min,
    String minLabel,
    String total,
  );

  /// No description provided for @infHowCalc.
  ///
  /// In ru, this message translates to:
  /// **'Как посчитано'**
  String get infHowCalc;

  /// No description provided for @infHowRevenue.
  ///
  /// In ru, this message translates to:
  /// **'Выручка — сумма чеков со статусом «оплачен» и «частичный возврат» за период, как в программе на компьютере и на сайте. Чеки в долг и отменённые сюда не входят.'**
  String get infHowRevenue;

  /// No description provided for @infHowChecks.
  ///
  /// In ru, this message translates to:
  /// **'Чеки — число оплаченных чеков за период (с частичным возвратом тоже).'**
  String get infHowChecks;

  /// No description provided for @infHowAvg.
  ///
  /// In ru, this message translates to:
  /// **'Средний чек = выручка ÷ число чеков за период.'**
  String get infHowAvg;

  /// No description provided for @infHowProfit.
  ///
  /// In ru, this message translates to:
  /// **'Прибыль = выручка − закупочная стоимость проданных товаров (валовая прибыль сервера). Расходы магазина сюда не входят.'**
  String get infHowProfit;

  /// No description provided for @infHowShiftCash.
  ///
  /// In ru, this message translates to:
  /// **'Должно быть в кассе = наличные на начало + наличные продажи + оплата долгов наличными + внесения − возвраты наличными − изъятия. Число даёт сервер.'**
  String get infHowShiftCash;

  /// No description provided for @infHowDebts.
  ///
  /// In ru, this message translates to:
  /// **'Долги — сумма, которую клиенты должны магазину сейчас (список должников сервера).'**
  String get infHowDebts;

  /// No description provided for @infHowLow.
  ///
  /// In ru, this message translates to:
  /// **'Заканчивается — товары (не услуги), у которых остаток меньше 10 или не больше минимального остатка, заданного для товара.'**
  String get infHowLow;

  /// No description provided for @infHowPayments.
  ///
  /// In ru, this message translates to:
  /// **'Способы оплаты — сколько выручки пришло наличными, картой, переводом и в долг; проценты считаются от суммы всех способов.'**
  String get infHowPayments;

  /// No description provided for @infHowTop.
  ///
  /// In ru, this message translates to:
  /// **'Топ товаров — товары с наибольшей выручкой за период; полоса — доля от лучшего товара.'**
  String get infHowTop;

  /// No description provided for @scanModeLabel.
  ///
  /// In ru, this message translates to:
  /// **'Режим'**
  String get scanModeLabel;

  /// No description provided for @scanModeTitle.
  ///
  /// In ru, this message translates to:
  /// **'Режим сканера'**
  String get scanModeTitle;

  /// No description provided for @scanModeA11y.
  ///
  /// In ru, this message translates to:
  /// **'Режим сканера: {mode}. Нажмите, чтобы выбрать'**
  String scanModeA11y(String mode);

  /// No description provided for @scanModeSaleSub.
  ///
  /// In ru, this message translates to:
  /// **'Сканируйте — товар сразу в чек'**
  String get scanModeSaleSub;

  /// No description provided for @scanModeLookSub.
  ///
  /// In ru, this message translates to:
  /// **'Узнать товар по фото, без штрихкода'**
  String get scanModeLookSub;

  /// No description provided for @scanModeWeighSub.
  ///
  /// In ru, this message translates to:
  /// **'Весовой товар: вес с табло весов'**
  String get scanModeWeighSub;

  /// No description provided for @scanModeReceiveSub.
  ///
  /// In ru, this message translates to:
  /// **'Принять товар на склад'**
  String get scanModeReceiveSub;

  /// No description provided for @scanModeKassaSub.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкоды уходят на кассу по Wi-Fi'**
  String get scanModeKassaSub;

  /// No description provided for @infNoDelta.
  ///
  /// In ru, this message translates to:
  /// **'— н/д'**
  String get infNoDelta;

  /// No description provided for @infNoCompare.
  ///
  /// In ru, this message translates to:
  /// **'— сравнения нет'**
  String get infNoCompare;

  /// No description provided for @infCompareShort.
  ///
  /// In ru, this message translates to:
  /// **'Сравнить'**
  String get infCompareShort;

  /// No description provided for @infLoadFailedTitle.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить'**
  String get infLoadFailedTitle;

  /// No description provided for @infLoadFailedAt.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером. Показаны данные на {time}.'**
  String infLoadFailedAt(String time);

  /// No description provided for @infLoadFailedNoData.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером.'**
  String get infLoadFailedNoData;

  /// No description provided for @infTapHint.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите на столбец — подробности'**
  String get infTapHint;

  /// No description provided for @infTapRingHint.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите на сектор — подробности'**
  String get infTapRingHint;

  /// No description provided for @infPrevBar.
  ///
  /// In ru, this message translates to:
  /// **'Прошлый период'**
  String get infPrevBar;

  /// No description provided for @infOfPeriod.
  ///
  /// In ru, this message translates to:
  /// **'{pct} % периода'**
  String infOfPeriod(String pct);

  /// No description provided for @infHoursNote.
  ///
  /// In ru, this message translates to:
  /// **'Выручка по часам: сервер пока не отдаёт разбивку по часам — раздел появится позже.'**
  String get infHoursNote;

  /// No description provided for @infExpensesNote.
  ///
  /// In ru, this message translates to:
  /// **'Расходы магазина в отчёт сервера не входят — показаны выручка, себестоимость и прибыль.'**
  String get infExpensesNote;

  /// No description provided for @infCost.
  ///
  /// In ru, this message translates to:
  /// **'Себестоимость'**
  String get infCost;

  /// No description provided for @infMargin.
  ///
  /// In ru, this message translates to:
  /// **'Рентабельность {pct} %'**
  String infMargin(String pct);

  /// No description provided for @infRevenueCostProfit.
  ///
  /// In ru, this message translates to:
  /// **'Выручка, себестоимость и прибыль'**
  String get infRevenueCostProfit;

  /// No description provided for @infDebtConcTitle.
  ///
  /// In ru, this message translates to:
  /// **'Кто должен больше всех'**
  String get infDebtConcTitle;

  /// No description provided for @infDebtConcLine.
  ///
  /// In ru, this message translates to:
  /// **'Три крупнейших должника — {pct} % долга'**
  String infDebtConcLine(String pct);

  /// No description provided for @infDebtAgeNote.
  ///
  /// In ru, this message translates to:
  /// **'Давность долга: сервер не присылает даты долгов — показана концентрация по должникам.'**
  String get infDebtAgeNote;

  /// No description provided for @infStockTitle.
  ///
  /// In ru, this message translates to:
  /// **'Остатки на складе'**
  String get infStockTitle;

  /// No description provided for @infStockOut.
  ///
  /// In ru, this message translates to:
  /// **'Нет в наличии'**
  String get infStockOut;

  /// No description provided for @infStockLow.
  ///
  /// In ru, this message translates to:
  /// **'Заканчивается'**
  String get infStockLow;

  /// No description provided for @infStockOk.
  ///
  /// In ru, this message translates to:
  /// **'Хватает'**
  String get infStockOk;

  /// No description provided for @infPaidWith.
  ///
  /// In ru, this message translates to:
  /// **'Чем платили'**
  String get infPaidWith;

  /// No description provided for @infTotalWord.
  ///
  /// In ru, this message translates to:
  /// **'Всего'**
  String get infTotalWord;

  /// No description provided for @infShiftNoSales.
  ///
  /// In ru, this message translates to:
  /// **'В смене пока нет продаж'**
  String get infShiftNoSales;

  /// No description provided for @infHowTitle.
  ///
  /// In ru, this message translates to:
  /// **'Как это посчитано'**
  String get infHowTitle;

  /// No description provided for @infRangePick.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать даты'**
  String get infRangePick;

  /// No description provided for @apiSaleAlreadyPosted.
  ///
  /// In ru, this message translates to:
  /// **'Сервер уже провёл этот чек (ключ совпал) — сверьте его в разделе «Чеки».'**
  String get apiSaleAlreadyPosted;

  /// No description provided for @apiAuditStale.
  ///
  /// In ru, this message translates to:
  /// **'Ревизия не проведена вовремя — остатки могли измениться. Пересчитайте заново (акт остался черновиком).'**
  String get apiAuditStale;

  /// No description provided for @priceChangedTitle.
  ///
  /// In ru, this message translates to:
  /// **'Цена изменилась'**
  String get priceChangedTitle;

  /// No description provided for @priceChangedLine.
  ///
  /// In ru, this message translates to:
  /// **'{name}: {oldPrice} → {newPrice} сом'**
  String priceChangedLine(String name, String oldPrice, String newPrice);

  /// No description provided for @priceChangedNote.
  ///
  /// In ru, this message translates to:
  /// **'Продажа не проведена. Цены в чеке обновлены — проверьте новую сумму и нажмите «Оплатить» ещё раз.'**
  String get priceChangedNote;

  /// No description provided for @priceMaybeStale.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи — цена в чеке может быть устаревшей.'**
  String get priceMaybeStale;

  /// No description provided for @apiWifiPortal.
  ///
  /// In ru, this message translates to:
  /// **'Откройте страницу входа Wi-Fi (сеть магазина просит войти) и повторите.'**
  String get apiWifiPortal;

  /// No description provided for @apiBadResponse.
  ///
  /// In ru, this message translates to:
  /// **'Сервер ответил непонятно. Повторите позже.'**
  String get apiBadResponse;

  /// No description provided for @linkOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером'**
  String get linkOffline;

  /// No description provided for @linkOfflineSince.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи · данные от {time}'**
  String linkOfflineSince(String time);

  /// No description provided for @dataAsOf.
  ///
  /// In ru, this message translates to:
  /// **'Данные от {time}'**
  String dataAsOf(String time);

  /// No description provided for @noDataOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет данных — нет связи с сервером'**
  String get noDataOffline;

  /// No description provided for @unsentOnPhone.
  ///
  /// In ru, this message translates to:
  /// **'На телефоне не отправлено: {n}'**
  String unsentOnPhone(int n);

  /// No description provided for @listCachedAt.
  ///
  /// In ru, this message translates to:
  /// **'Показан сохранённый список от {time}.'**
  String listCachedAt(String time);

  /// No description provided for @auditError.
  ///
  /// In ru, this message translates to:
  /// **'Сбой'**
  String get auditError;

  /// No description provided for @stockAsOf.
  ///
  /// In ru, this message translates to:
  /// **'Остатки на {time}'**
  String stockAsOf(String time);

  /// No description provided for @accountLoading.
  ///
  /// In ru, this message translates to:
  /// **'Загружаем данные аккаунта… {done}/{total}'**
  String accountLoading(int done, int total);

  /// No description provided for @accountLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Данные аккаунта загрузились не полностью (нет связи или сервер не ответил).'**
  String get accountLoadFailed;

  /// No description provided for @accountDataNotLoaded.
  ///
  /// In ru, this message translates to:
  /// **'Данные этого аккаунта ещё не загружены'**
  String get accountDataNotLoaded;

  /// No description provided for @logoutSendNow.
  ///
  /// In ru, this message translates to:
  /// **'Отправить сейчас'**
  String get logoutSendNow;

  /// No description provided for @guardUnsent.
  ///
  /// In ru, this message translates to:
  /// **'Есть неотправленные продажи и операции: {n} на {sum} сом. Пока они не отправлены, выйти нельзя.'**
  String guardUnsent(int n, String sum);

  /// No description provided for @guardSending.
  ///
  /// In ru, this message translates to:
  /// **'Отправляем…'**
  String get guardSending;

  /// No description provided for @guardWaitConnection.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером. Дождитесь связи и нажмите «Отправить сейчас» ещё раз — или выгрузите продажи в файл.'**
  String get guardWaitConnection;

  /// No description provided for @guardSendLeft.
  ///
  /// In ru, this message translates to:
  /// **'Не всё отправилось: осталось {n}. {error}'**
  String guardSendLeft(int n, String error);

  /// No description provided for @guardExport.
  ///
  /// In ru, this message translates to:
  /// **'Выгрузить в файл и выйти'**
  String get guardExport;

  /// No description provided for @guardExportWarn.
  ///
  /// In ru, this message translates to:
  /// **'Файл будет содержать данные чеков (товары, суммы). Храните его в надёжном месте. После выхода на телефоне не останется ничего, кроме этого файла.'**
  String get guardExportWarn;

  /// No description provided for @guardExported.
  ///
  /// In ru, this message translates to:
  /// **'Файл сохранён: {path}. Пришлите его владельцу или администратору для восстановления продаж.'**
  String guardExported(String path);

  /// No description provided for @guardExportFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось сохранить файл: {error}. Выход отменён, продажи на месте.'**
  String guardExportFailed(String error);

  /// No description provided for @guardDiscard.
  ///
  /// In ru, this message translates to:
  /// **'Выйти БЕЗ отправки'**
  String get guardDiscard;

  /// No description provided for @guardDiscardWord.
  ///
  /// In ru, this message translates to:
  /// **'УДАЛИТЬ'**
  String get guardDiscardWord;

  /// No description provided for @guardDiscardWarn.
  ///
  /// In ru, this message translates to:
  /// **'Неотправленные продажи будут ПОТЕРЯНЫ без возможности восстановления. Чтобы подтвердить, введите слово «{word}».'**
  String guardDiscardWarn(String word);

  /// No description provided for @guardDiscardField.
  ///
  /// In ru, this message translates to:
  /// **'Слово подтверждения'**
  String get guardDiscardField;

  /// No description provided for @guardForeign.
  ///
  /// In ru, this message translates to:
  /// **'На телефоне остались неотправленные продажи другого аккаунта ({account}): {n} на {sum} сом. Чтобы войти другим аккаунтом, их нужно выгрузить в файл или удалить. Или войдите прежним аккаунтом и отправьте.'**
  String guardForeign(String account, int n, String sum);

  /// No description provided for @close.
  ///
  /// In ru, this message translates to:
  /// **'Закрыть'**
  String get close;

  /// No description provided for @revCostLine.
  ///
  /// In ru, this message translates to:
  /// **'Закупка: {cost}'**
  String revCostLine(String cost);

  /// No description provided for @revNoCost.
  ///
  /// In ru, this message translates to:
  /// **'Закупки нет'**
  String get revNoCost;

  /// No description provided for @revDiffAmount.
  ///
  /// In ru, this message translates to:
  /// **'Сумма разницы: {amount}'**
  String revDiffAmount(String amount);

  /// No description provided for @revStarNote.
  ///
  /// In ru, this message translates to:
  /// **'* — закупки у товара нет, сумма посчитана по цене продажи.'**
  String get revStarNote;

  /// No description provided for @revShortageLine.
  ///
  /// In ru, this message translates to:
  /// **'Недостача: {qty} шт · −{cost} сом (по закупке) · −{sale} сом (по продаже)'**
  String revShortageLine(String qty, String cost, String sale);

  /// No description provided for @revSurplusLine.
  ///
  /// In ru, this message translates to:
  /// **'Излишек: {qty} шт · +{cost} сом (по закупке) · +{sale} сом (по продаже)'**
  String revSurplusLine(String qty, String cost, String sale);

  /// No description provided for @revNetLine.
  ///
  /// In ru, this message translates to:
  /// **'Чистый результат: {amount} сом (по закупке)'**
  String revNetLine(String amount);

  /// No description provided for @revNoCostWarn.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{⚠ Не хватает закупки у {n} товара} few{⚠ Не хватает закупки у {n} товаров} many{⚠ Не хватает закупки у {n} товаров} other{⚠ Не хватает закупки у {n} товаров}}'**
  String revNoCostWarn(int n);

  /// No description provided for @revNoCostTip.
  ///
  /// In ru, this message translates to:
  /// **'У этих товаров нет закупки: в суммы «по закупке» они не вошли. Их разница по цене продажи: недостача −{short} сом, излишек +{surplus} сом. В списке их сумма помечена «*».'**
  String revNoCostTip(String short, String surplus);

  /// No description provided for @revTopShortages.
  ///
  /// In ru, this message translates to:
  /// **'Топ-{n} недостач'**
  String revTopShortages(int n);

  /// No description provided for @revAllDiffs.
  ///
  /// In ru, this message translates to:
  /// **'Все расхождения: {n}'**
  String revAllDiffs(int n);

  /// No description provided for @pbTitle.
  ///
  /// In ru, this message translates to:
  /// **'Поступления и партии'**
  String get pbTitle;

  /// No description provided for @pbTotalReceived.
  ///
  /// In ru, this message translates to:
  /// **'Всего получено'**
  String get pbTotalReceived;

  /// No description provided for @pbAvgCost.
  ///
  /// In ru, this message translates to:
  /// **'Средняя закупка'**
  String get pbAvgCost;

  /// No description provided for @pbLastCost.
  ///
  /// In ru, this message translates to:
  /// **'Последняя закупка'**
  String get pbLastCost;

  /// No description provided for @pbLastSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Последний поставщик'**
  String get pbLastSupplier;

  /// No description provided for @pbCount.
  ///
  /// In ru, this message translates to:
  /// **'Поступлений: {n}'**
  String pbCount(int n);

  /// No description provided for @pbPartial.
  ///
  /// In ru, this message translates to:
  /// **'Итоги — по загруженным поступлениям. Прокрутите вниз, чтобы подгрузить остальные.'**
  String get pbPartial;

  /// No description provided for @pbSearchHint.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик или № прихода'**
  String get pbSearchHint;

  /// No description provided for @pbSearchHintNo.
  ///
  /// In ru, this message translates to:
  /// **'№ прихода'**
  String get pbSearchHintNo;

  /// No description provided for @pbWeek.
  ///
  /// In ru, this message translates to:
  /// **'Неделя'**
  String get pbWeek;

  /// No description provided for @pbMonth.
  ///
  /// In ru, this message translates to:
  /// **'Месяц'**
  String get pbMonth;

  /// No description provided for @pbYear.
  ///
  /// In ru, this message translates to:
  /// **'Год'**
  String get pbYear;

  /// No description provided for @pbAllTime.
  ///
  /// In ru, this message translates to:
  /// **'Всё время'**
  String get pbAllTime;

  /// No description provided for @pbInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Накладная'**
  String get pbInvoice;

  /// No description provided for @pbNumber.
  ///
  /// In ru, this message translates to:
  /// **'№ {no}'**
  String pbNumber(String no);

  /// No description provided for @pbCostLine.
  ///
  /// In ru, this message translates to:
  /// **'Закупка: {cost} сом'**
  String pbCostLine(String cost);

  /// No description provided for @pbSumLine.
  ///
  /// In ru, this message translates to:
  /// **'Сумма: {sum} сом'**
  String pbSumLine(String sum);

  /// No description provided for @pbReceivedBy.
  ///
  /// In ru, this message translates to:
  /// **'Принял: {name}'**
  String pbReceivedBy(String name);

  /// No description provided for @pbPayLine.
  ///
  /// In ru, this message translates to:
  /// **'Оплата: {method}'**
  String pbPayLine(String method);

  /// No description provided for @pbPayCash.
  ///
  /// In ru, this message translates to:
  /// **'Наличные'**
  String get pbPayCash;

  /// No description provided for @pbPayDebt.
  ///
  /// In ru, this message translates to:
  /// **'В долг'**
  String get pbPayDebt;

  /// No description provided for @pbPayPrepay.
  ///
  /// In ru, this message translates to:
  /// **'Предоплата'**
  String get pbPayPrepay;

  /// No description provided for @pbRemainLine.
  ///
  /// In ru, this message translates to:
  /// **'Остаток партии ≈ {qty} {unit} (оценка)'**
  String pbRemainLine(String qty, String unit);

  /// No description provided for @pbRemainTip.
  ///
  /// In ru, this message translates to:
  /// **'Это оценка по правилу FIFO («первым пришёл — первым ушёл»): текущий остаток товара ({stock} {unit}) распределён по самым свежим поступлениям, начиная с последнего. Сервер не хранит остаток каждой партии, поэтому цифра приблизительная.'**
  String pbRemainTip(String stock, String unit);

  /// No description provided for @pbReturned.
  ///
  /// In ru, this message translates to:
  /// **'Возвращено поставщику: {qty} {unit}'**
  String pbReturned(String qty, String unit);

  /// No description provided for @pbEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Поступлений этого товара не найдено'**
  String get pbEmpty;

  /// No description provided for @pbEmptySearch.
  ///
  /// In ru, this message translates to:
  /// **'По запросу ничего не найдено'**
  String get pbEmptySearch;

  /// No description provided for @pbDataFrom.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи. Данные от {time}'**
  String pbDataFrom(String time);

  /// No description provided for @pbLoadingMore.
  ///
  /// In ru, this message translates to:
  /// **'Загружаем ещё…'**
  String get pbLoadingMore;

  /// No description provided for @pbEnd.
  ///
  /// In ru, this message translates to:
  /// **'Больше поступлений нет'**
  String get pbEnd;

  /// No description provided for @pbToTop.
  ///
  /// In ru, this message translates to:
  /// **'К началу'**
  String get pbToTop;

  /// No description provided for @pbLoadError.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось загрузить: {error}'**
  String pbLoadError(String error);

  /// No description provided for @pbDocTitle.
  ///
  /// In ru, this message translates to:
  /// **'Накладная прихода'**
  String get pbDocTitle;

  /// No description provided for @pbDocLines.
  ///
  /// In ru, this message translates to:
  /// **'Состав прихода'**
  String get pbDocLines;

  /// No description provided for @pbDocTotal.
  ///
  /// In ru, this message translates to:
  /// **'Итого: {sum} сом'**
  String pbDocTotal(String sum);

  /// No description provided for @pbThisProduct.
  ///
  /// In ru, this message translates to:
  /// **'этот товар'**
  String get pbThisProduct;

  /// No description provided for @pbOpenFile.
  ///
  /// In ru, this message translates to:
  /// **'Открыть файл'**
  String get pbOpenFile;

  /// No description provided for @pbNoFile.
  ///
  /// In ru, this message translates to:
  /// **'Исходный файл не сохранён'**
  String get pbNoFile;

  /// No description provided for @pbFileError.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось открыть файл'**
  String get pbFileError;

  /// No description provided for @pbSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Поставщик'**
  String get pbSupplier;

  /// No description provided for @pbCall.
  ///
  /// In ru, this message translates to:
  /// **'Позвонить'**
  String get pbCall;

  /// No description provided for @pbWhatsApp.
  ///
  /// In ru, this message translates to:
  /// **'WhatsApp'**
  String get pbWhatsApp;

  /// No description provided for @pbNoPhone.
  ///
  /// In ru, this message translates to:
  /// **'Телефон не указан'**
  String get pbNoPhone;

  /// No description provided for @shopModeTitle.
  ///
  /// In ru, this message translates to:
  /// **'Режим магазина'**
  String get shopModeTitle;

  /// No description provided for @shopModeSub.
  ///
  /// In ru, this message translates to:
  /// **'Как в кассе: «Сфера магазина». От режима зависит вид продажи и каталога'**
  String get shopModeSub;

  /// No description provided for @shopModeGrocery.
  ///
  /// In ru, this message translates to:
  /// **'Продукты'**
  String get shopModeGrocery;

  /// No description provided for @shopModeGrocerySub.
  ///
  /// In ru, this message translates to:
  /// **'Весы и весовые товары, быстрые продажи'**
  String get shopModeGrocerySub;

  /// No description provided for @shopModeClothing.
  ///
  /// In ru, this message translates to:
  /// **'Одежда и обувь'**
  String get shopModeClothing;

  /// No description provided for @shopModeClothingSub.
  ///
  /// In ru, this message translates to:
  /// **'Размеры и цвета при продаже, штрихкод размера, остаток по размеру'**
  String get shopModeClothingSub;

  /// No description provided for @shopModeServices.
  ///
  /// In ru, this message translates to:
  /// **'Услуги'**
  String get shopModeServices;

  /// No description provided for @shopModeServicesSub.
  ///
  /// In ru, this message translates to:
  /// **'Салон, ремонт, прокат: услуги без остатка'**
  String get shopModeServicesSub;

  /// No description provided for @shopModeHardware.
  ///
  /// In ru, this message translates to:
  /// **'Хозтовары и стройматериалы'**
  String get shopModeHardware;

  /// No description provided for @shopModeHardwareSub.
  ///
  /// In ru, this message translates to:
  /// **'Метры, килограммы, мешки и коробки'**
  String get shopModeHardwareSub;

  /// No description provided for @shopModeOn.
  ///
  /// In ru, this message translates to:
  /// **'Режим «{name}» включён'**
  String shopModeOn(String name);

  /// No description provided for @shopModeSavedAll.
  ///
  /// In ru, this message translates to:
  /// **'Сохранено для всей компании: кассы и телефоны перестроятся при следующем входе.'**
  String get shopModeSavedAll;

  /// No description provided for @shopModePhoneOnly.
  ///
  /// In ru, this message translates to:
  /// **'Только на этом телефоне: для всей компании режим меняет владелец.'**
  String get shopModePhoneOnly;

  /// No description provided for @clothingHintTitle.
  ///
  /// In ru, this message translates to:
  /// **'В каталоге есть товары с размерами и цветами'**
  String get clothingHintTitle;

  /// No description provided for @clothingHintAsk.
  ///
  /// In ru, this message translates to:
  /// **'Включить режим «Одежда»? Размеры будут на плитках и при сканировании.'**
  String get clothingHintAsk;

  /// No description provided for @clothingHintYes.
  ///
  /// In ru, this message translates to:
  /// **'Включить'**
  String get clothingHintYes;

  /// No description provided for @clothingHintNo.
  ///
  /// In ru, this message translates to:
  /// **'Не нужно'**
  String get clothingHintNo;

  /// No description provided for @variantsTile.
  ///
  /// In ru, this message translates to:
  /// **'{n, plural, one{{n} размер/цвет} few{{n} размера/цвета} many{{n} размеров/цветов} other{{n} размера/цвета}}'**
  String variantsTile(int n);

  /// No description provided for @variantPickLeft.
  ///
  /// In ru, this message translates to:
  /// **'ост. {qty}'**
  String variantPickLeft(String qty);

  /// No description provided for @variantPickInCheck.
  ///
  /// In ru, this message translates to:
  /// **'В чеке: {qty}'**
  String variantPickInCheck(String qty);

  /// No description provided for @variantPickNone.
  ///
  /// In ru, this message translates to:
  /// **'Нет в наличии'**
  String get variantPickNone;

  /// No description provided for @variantPickAllOut.
  ///
  /// In ru, this message translates to:
  /// **'Все размеры этого товара закончились.'**
  String get variantPickAllOut;

  /// No description provided for @variantPickUpdating.
  ///
  /// In ru, this message translates to:
  /// **'Обновляем остатки…'**
  String get variantPickUpdating;

  /// No description provided for @variantPickStale.
  ///
  /// In ru, this message translates to:
  /// **'Остатки с телефона — без связи'**
  String get variantPickStale;

  /// No description provided for @variantNoMore.
  ///
  /// In ru, this message translates to:
  /// **'Больше нет: остаток этого размера — {qty}'**
  String variantNoMore(String qty);

  /// No description provided for @variantLoadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Размеры товара не загрузились — нет связи. Повторите, когда появится интернет.'**
  String get variantLoadFailed;

  /// No description provided for @variantScanOut.
  ///
  /// In ru, this message translates to:
  /// **'{label}: нет в наличии'**
  String variantScanOut(String label);

  /// No description provided for @variantScanInactive.
  ///
  /// In ru, this message translates to:
  /// **'{label}: размер отключён'**
  String variantScanInactive(String label);

  /// No description provided for @variantInactiveHidden.
  ///
  /// In ru, this message translates to:
  /// **'Отключённые размеры не показываются.'**
  String get variantInactiveHidden;

  /// No description provided for @catalogLoadingProgress.
  ///
  /// In ru, this message translates to:
  /// **'Загружаем каталог… {done} из {total}'**
  String catalogLoadingProgress(int done, int total);

  /// No description provided for @catalogLoadingNoTotal.
  ///
  /// In ru, this message translates to:
  /// **'Загружаем каталог… {done}'**
  String catalogLoadingNoTotal(int done);

  /// No description provided for @catalogIncomplete.
  ///
  /// In ru, this message translates to:
  /// **'Загружено {done} из {total} товаров — часть каталога ещё не на телефоне. Загрузка продолжится сама; можно нажать «Обновить каталог».'**
  String catalogIncomplete(int done, int total);

  /// No description provided for @catalogIncompleteNoTotal.
  ///
  /// In ru, this message translates to:
  /// **'Каталог загружен не полностью. Загрузка продолжится сама; можно нажать «Обновить каталог».'**
  String get catalogIncompleteNoTotal;

  /// No description provided for @catalogRefresh.
  ///
  /// In ru, this message translates to:
  /// **'Обновить каталог'**
  String get catalogRefresh;

  /// No description provided for @catalogRefreshed.
  ///
  /// In ru, this message translates to:
  /// **'Каталог обновлён: {n} товаров'**
  String catalogRefreshed(int n);

  /// No description provided for @stockScanBtn.
  ///
  /// In ru, this message translates to:
  /// **'Сканер штрихкода'**
  String get stockScanBtn;

  /// No description provided for @stockPhotoBtn.
  ///
  /// In ru, this message translates to:
  /// **'Поиск по фото'**
  String get stockPhotoBtn;

  /// No description provided for @stockScanHint.
  ///
  /// In ru, this message translates to:
  /// **'Наведите на штрихкод или QR-код товара — он подставится в поиск'**
  String get stockScanHint;

  /// No description provided for @stockScanFound.
  ///
  /// In ru, this message translates to:
  /// **'Найдено по коду {code}: {name}'**
  String stockScanFound(String code, String name);

  /// No description provided for @stockPhotoTitle.
  ///
  /// In ru, this message translates to:
  /// **'Похожие товары на складе'**
  String get stockPhotoTitle;

  /// No description provided for @stockPhotoHint.
  ///
  /// In ru, this message translates to:
  /// **'Выберите товар — он появится в списке склада'**
  String get stockPhotoHint;

  /// No description provided for @stockPhotoNone.
  ///
  /// In ru, this message translates to:
  /// **'По фото ничего похожего на складе не нашлось. Сфотографируйте ближе или найдите товар по названию.'**
  String get stockPhotoNone;

  /// No description provided for @stockPhotoOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи — поиск по фото работает только с интернетом. Найдите товар по названию или штрихкоду.'**
  String get stockPhotoOffline;

  /// No description provided for @stockCountShown.
  ///
  /// In ru, this message translates to:
  /// **'Показано {shown} из {total}'**
  String stockCountShown(int shown, int total);

  /// No description provided for @stockCountAll.
  ///
  /// In ru, this message translates to:
  /// **'Товаров: {total}'**
  String stockCountAll(int total);

  /// No description provided for @shopModeNotChosen.
  ///
  /// In ru, this message translates to:
  /// **'Не выбран'**
  String get shopModeNotChosen;

  /// No description provided for @shopModeChoose.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать режим магазина'**
  String get shopModeChoose;

  /// No description provided for @shopSearchGrocery.
  ///
  /// In ru, this message translates to:
  /// **'Название, штрихкод, PLU'**
  String get shopSearchGrocery;

  /// No description provided for @shopSearchClothing.
  ///
  /// In ru, this message translates to:
  /// **'Название, код размера'**
  String get shopSearchClothing;

  /// No description provided for @shopSearchServices.
  ///
  /// In ru, this message translates to:
  /// **'Название услуги'**
  String get shopSearchServices;

  /// No description provided for @shopSearchHardware.
  ///
  /// In ru, this message translates to:
  /// **'Название, артикул'**
  String get shopSearchHardware;

  /// No description provided for @shopEmptyGrocery.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Весовой товар ищется по названию или коду весов (PLU).'**
  String get shopEmptyGrocery;

  /// No description provided for @shopEmptyClothing.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Размеры и цвета видны у товара после открытия или скана штрихкода размера.'**
  String get shopEmptyClothing;

  /// No description provided for @shopEmptyServices.
  ///
  /// In ru, this message translates to:
  /// **'Услуг не найдено. Услуги заводятся на сайте или на кассе.'**
  String get shopEmptyServices;

  /// No description provided for @shopEmptyHardware.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Ищите по названию, артикулу или штрихкоду; единицы — м, м², упаковки.'**
  String get shopEmptyHardware;

  /// No description provided for @tileSizes.
  ///
  /// In ru, this message translates to:
  /// **'Размеры и цвета'**
  String get tileSizes;

  /// No description provided for @tileSizesSub.
  ///
  /// In ru, this message translates to:
  /// **'Остатки по размерам'**
  String get tileSizesSub;

  /// No description provided for @tileWeighed.
  ///
  /// In ru, this message translates to:
  /// **'Весовые товары'**
  String get tileWeighed;

  /// No description provided for @tileWeighedSub.
  ///
  /// In ru, this message translates to:
  /// **'Цена за кг, вес с весов'**
  String get tileWeighedSub;

  /// No description provided for @tileExpiry.
  ///
  /// In ru, this message translates to:
  /// **'Сроки годности'**
  String get tileExpiry;

  /// No description provided for @tileExpirySub.
  ///
  /// In ru, this message translates to:
  /// **'Что скоро испортится'**
  String get tileExpirySub;

  /// No description provided for @tileUnits.
  ///
  /// In ru, this message translates to:
  /// **'Метры и упаковки'**
  String get tileUnits;

  /// No description provided for @tileUnitsSub.
  ///
  /// In ru, this message translates to:
  /// **'Единицы и наборы'**
  String get tileUnitsSub;

  /// No description provided for @tileReceive.
  ///
  /// In ru, this message translates to:
  /// **'Приёмка'**
  String get tileReceive;

  /// No description provided for @tileReceiveSub.
  ///
  /// In ru, this message translates to:
  /// **'Принять товар'**
  String get tileReceiveSub;

  /// No description provided for @tileStockSub.
  ///
  /// In ru, this message translates to:
  /// **'Склад и остатки'**
  String get tileStockSub;

  /// No description provided for @tileRentalsSub.
  ///
  /// In ru, this message translates to:
  /// **'Выдача и возврат'**
  String get tileRentalsSub;

  /// No description provided for @tileDebtsSub.
  ///
  /// In ru, this message translates to:
  /// **'Кто должен'**
  String get tileDebtsSub;

  /// No description provided for @stockFilterSizes.
  ///
  /// In ru, this message translates to:
  /// **'Только с размерами'**
  String get stockFilterSizes;

  /// No description provided for @stockFilterWeight.
  ///
  /// In ru, this message translates to:
  /// **'Только весовые'**
  String get stockFilterWeight;

  /// No description provided for @stockFilterExpiry.
  ///
  /// In ru, this message translates to:
  /// **'Срок годности близко'**
  String get stockFilterExpiry;

  /// No description provided for @stockFilterUnits.
  ///
  /// In ru, this message translates to:
  /// **'Не штуки: м, м², упаковки'**
  String get stockFilterUnits;

  /// No description provided for @stockFilterClear.
  ///
  /// In ru, this message translates to:
  /// **'Сбросить'**
  String get stockFilterClear;

  /// No description provided for @expiryBadge.
  ///
  /// In ru, this message translates to:
  /// **'до {date}'**
  String expiryBadge(String date);

  /// No description provided for @expirySoonToast.
  ///
  /// In ru, this message translates to:
  /// **'{name}: срок годности до {date}'**
  String expirySoonToast(String name, String date);

  /// No description provided for @sizesScreenTitle.
  ///
  /// In ru, this message translates to:
  /// **'Размеры и цвета'**
  String get sizesScreenTitle;

  /// No description provided for @sizesEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Товаров с размерами пока нет. Откройте товар в продаже или отсканируйте штрихкод размера — размеры подтянутся.'**
  String get sizesEmpty;

  /// No description provided for @sizesTotal.
  ///
  /// In ru, this message translates to:
  /// **'Всего: {qty}'**
  String sizesTotal(String qty);

  /// No description provided for @cardSizesTitle.
  ///
  /// In ru, this message translates to:
  /// **'Размеры и цвета'**
  String get cardSizesTitle;

  /// No description provided for @cardSizesNone.
  ///
  /// In ru, this message translates to:
  /// **'Размеры этого товара ещё не загружены или их нет.'**
  String get cardSizesNone;

  /// No description provided for @cardWeightTitle.
  ///
  /// In ru, this message translates to:
  /// **'Весовой товар'**
  String get cardWeightTitle;

  /// No description provided for @cardWeightInfo.
  ///
  /// In ru, this message translates to:
  /// **'Цена за {unit}. Код для весов (PLU): {plu}'**
  String cardWeightInfo(String unit, String plu);

  /// No description provided for @cardNoPlu.
  ///
  /// In ru, this message translates to:
  /// **'не задан'**
  String get cardNoPlu;

  /// No description provided for @cardExpiryTitle.
  ///
  /// In ru, this message translates to:
  /// **'Срок годности'**
  String get cardExpiryTitle;

  /// No description provided for @cardExpiryNone.
  ///
  /// In ru, this message translates to:
  /// **'Не указан (его вносят на кассе или на сайте)'**
  String get cardExpiryNone;

  /// No description provided for @cardUnitTitle.
  ///
  /// In ru, this message translates to:
  /// **'Единица измерения'**
  String get cardUnitTitle;

  /// No description provided for @cardUnitInfo.
  ///
  /// In ru, this message translates to:
  /// **'Продаётся в: {unit}'**
  String cardUnitInfo(String unit);

  /// No description provided for @recvModeClothing.
  ///
  /// In ru, this message translates to:
  /// **'Одежда: остаток по каждому размеру вносится на кассе или на сайте; у товара с размерами здесь видно, сколько их.'**
  String get recvModeClothing;

  /// No description provided for @recvModeGrocery.
  ///
  /// In ru, this message translates to:
  /// **'Продукты: проверьте срок годности партии — дату вносят на кассе или на сайте. Весовой товар принимается в кг.'**
  String get recvModeGrocery;

  /// No description provided for @recvModeHardware.
  ///
  /// In ru, this message translates to:
  /// **'Хозтовары: количество — в единицах товара (м, м², упаковки); единица показана у каждой строки.'**
  String get recvModeHardware;

  /// No description provided for @updAvailable.
  ///
  /// In ru, this message translates to:
  /// **'Доступна версия {version}'**
  String updAvailable(String version);

  /// No description provided for @updUpdate.
  ///
  /// In ru, this message translates to:
  /// **'Обновить'**
  String get updUpdate;

  /// No description provided for @updLater.
  ///
  /// In ru, this message translates to:
  /// **'Позже'**
  String get updLater;

  /// No description provided for @updWhatsNew.
  ///
  /// In ru, this message translates to:
  /// **'Что нового'**
  String get updWhatsNew;

  /// No description provided for @updNoNotes.
  ///
  /// In ru, this message translates to:
  /// **'Описание не указано.'**
  String get updNoNotes;

  /// No description provided for @updVersionTitle.
  ///
  /// In ru, this message translates to:
  /// **'Версия приложения'**
  String get updVersionTitle;

  /// No description provided for @updVersionIs.
  ///
  /// In ru, this message translates to:
  /// **'Установлена {version}'**
  String updVersionIs(String version);

  /// No description provided for @updCheck.
  ///
  /// In ru, this message translates to:
  /// **'Проверить обновления'**
  String get updCheck;

  /// No description provided for @updChecking.
  ///
  /// In ru, this message translates to:
  /// **'Проверяем…'**
  String get updChecking;

  /// No description provided for @updUpToDate.
  ///
  /// In ru, this message translates to:
  /// **'Установлена последняя версия'**
  String get updUpToDate;

  /// No description provided for @updCheckFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось проверить обновления. Проверьте интернет.'**
  String get updCheckFailed;

  /// No description provided for @updDownloading.
  ///
  /// In ru, this message translates to:
  /// **'Скачиваем обновление… {percent}%'**
  String updDownloading(int percent);

  /// No description provided for @updDownloadFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось скачать обновление. Проверьте интернет и попробуйте ещё раз.'**
  String get updDownloadFailed;

  /// No description provided for @updCancel.
  ///
  /// In ru, this message translates to:
  /// **'Отмена'**
  String get updCancel;

  /// No description provided for @updPermTitle.
  ///
  /// In ru, this message translates to:
  /// **'Разрешите установку'**
  String get updPermTitle;

  /// No description provided for @updPermBody.
  ///
  /// In ru, this message translates to:
  /// **'Чтобы обновить NurCRM, разрешите приложению устанавливать обновления: включите переключатель на открывшемся экране, вернитесь сюда и нажмите «Обновить» ещё раз.'**
  String get updPermBody;

  /// No description provided for @updOpenSettings.
  ///
  /// In ru, this message translates to:
  /// **'Открыть настройки'**
  String get updOpenSettings;

  /// No description provided for @prnStalled.
  ///
  /// In ru, this message translates to:
  /// **'Связь с принтером оборвалась. Проверьте, напечатался ли чек, и только потом печатайте заново.'**
  String get prnStalled;

  /// No description provided for @scaleNoPlu.
  ///
  /// In ru, this message translates to:
  /// **'Весовая этикетка: товар с PLU {plu} не найден'**
  String scaleNoPlu(String plu);

  /// No description provided for @scaleBindPlu.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать товар и записать ему PLU'**
  String get scaleBindPlu;

  /// No description provided for @scaleBindAsk.
  ///
  /// In ru, this message translates to:
  /// **'Записать PLU {plu} товару «{name}»?'**
  String scaleBindAsk(String plu, String name);

  /// No description provided for @scaleLabelAgain.
  ///
  /// In ru, this message translates to:
  /// **'Эта этикетка уже в чеке. Добавить ещё раз?'**
  String get scaleLabelAgain;

  /// No description provided for @scaleNotWeighed.
  ///
  /// In ru, this message translates to:
  /// **'Это весовая этикетка, а «{name}» — штучный товар. Добавить?'**
  String scaleNotWeighed(String name);

  /// No description provided for @scaleLayoutPick.
  ///
  /// In ru, this message translates to:
  /// **'Этикетку можно прочитать двумя способами — выберите товар'**
  String get scaleLayoutPick;

  /// No description provided for @aiSlow.
  ///
  /// In ru, this message translates to:
  /// **'ИИ думает дольше обычного…'**
  String get aiSlow;

  /// No description provided for @aiElapsed.
  ///
  /// In ru, this message translates to:
  /// **'Прошло {s} с'**
  String aiElapsed(int s);

  /// No description provided for @aiAskOwner.
  ///
  /// In ru, this message translates to:
  /// **'ИИ не настроен — попросите владельца'**
  String get aiAskOwner;

  /// No description provided for @prnNotPrinted.
  ///
  /// In ru, this message translates to:
  /// **'Чек не напечатан'**
  String get prnNotPrinted;

  /// No description provided for @prnPrintAgain.
  ///
  /// In ru, this message translates to:
  /// **'Повторить печать'**
  String get prnPrintAgain;

  /// No description provided for @prnChecked.
  ///
  /// In ru, this message translates to:
  /// **'Проверено {n} из {total}'**
  String prnChecked(int n, int total);

  /// No description provided for @prnLocationOff.
  ///
  /// In ru, this message translates to:
  /// **'Чтобы найти Bluetooth-принтер на этом Android, включите «Местоположение».'**
  String get prnLocationOff;

  /// No description provided for @clearCheckAsk.
  ///
  /// In ru, this message translates to:
  /// **'Очистить текущий чек?'**
  String get clearCheckAsk;

  /// No description provided for @qtyReduced.
  ///
  /// In ru, this message translates to:
  /// **'Количество уменьшено'**
  String get qtyReduced;

  /// No description provided for @heldDeleteAsk.
  ///
  /// In ru, this message translates to:
  /// **'Удалить отложенный чек на {sum} сом?'**
  String heldDeleteAsk(String sum);

  /// No description provided for @qtySure.
  ///
  /// In ru, this message translates to:
  /// **'Точно {qty}? Это очень много.'**
  String qtySure(String qty);

  /// No description provided for @phoneClockWrong.
  ///
  /// In ru, this message translates to:
  /// **'Время на телефоне неверное — исправьте дату и время в настройках. Продажи идут по времени сервера.'**
  String get phoneClockWrong;

  /// No description provided for @payWaiting.
  ///
  /// In ru, this message translates to:
  /// **'Проводим оплату…'**
  String get payWaiting;

  /// No description provided for @payShortfall.
  ///
  /// In ru, this message translates to:
  /// **'Сервер посчитал {total} сом — доберите ещё {rest} сом'**
  String payShortfall(String total, String rest);

  /// No description provided for @closeShiftCartAsk.
  ///
  /// In ru, this message translates to:
  /// **'В чеке остались позиции: {n}. Что сделать?'**
  String closeShiftCartAsk(int n);

  /// No description provided for @syncServerDown.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не отвечает с {time}. Продажи ждут: {n}. Телефон отправит их сам.'**
  String syncServerDown(String time, int n);

  /// No description provided for @prnSunmi.
  ///
  /// In ru, this message translates to:
  /// **'Встроенный принтер Sunmi'**
  String get prnSunmi;

  /// No description provided for @prnSunmiHint.
  ///
  /// In ru, this message translates to:
  /// **'Чек печатается средствами Sunmi, все буквы (ң ө ү ş ğ) выходят правильно. Bluetooth, сеть и USB при этом не используются.'**
  String get prnSunmiHint;

  /// No description provided for @scaleBindOverwrite.
  ///
  /// In ru, this message translates to:
  /// **'У товара «{name}» PLU {old}, будет {plu}. Весы, запрограммированные на PLU {old}, перестанут его находить. Записать?'**
  String scaleBindOverwrite(String name, String old, String plu);

  /// No description provided for @apiSaleDuplicateLine.
  ///
  /// In ru, this message translates to:
  /// **'Один товар в чеке с разной ценой или единицей: сервер не может объединить строки. Оставьте одну цену или уберите лишнюю строку.'**
  String get apiSaleDuplicateLine;

  /// No description provided for @payLinesMerged.
  ///
  /// In ru, this message translates to:
  /// **'Одинаковые строки чека объединены в одну.'**
  String get payLinesMerged;

  /// No description provided for @returnMaybeDoneTitle.
  ///
  /// In ru, this message translates to:
  /// **'Возврат мог уже пройти'**
  String get returnMaybeDoneTitle;

  /// No description provided for @returnMaybeDoneBody.
  ///
  /// In ru, this message translates to:
  /// **'По этому чеку уже есть возврат в {time} на {sum} сом — после прошлой попытки. Новый возврат НЕ отправлен, чтобы не выдать деньги дважды. Проверьте возвраты по чеку в «Чеках»; если нужен ещё один возврат — откройте чек заново.'**
  String returnMaybeDoneBody(String time, String sum);

  /// No description provided for @payDuplicatePrice.
  ///
  /// In ru, this message translates to:
  /// **'«{name}» в чеке по двум ценам (розница и опт). Оставьте одну цену или уберите лишнюю строку.'**
  String payDuplicatePrice(String name);

  /// No description provided for @logoutCartTitle.
  ///
  /// In ru, this message translates to:
  /// **'Выйти с неоформленным чеком?'**
  String get logoutCartTitle;

  /// No description provided for @logoutCartAsk.
  ///
  /// In ru, this message translates to:
  /// **'В чеке позиций: {lines}, отложено чеков: {held}. При выходе они пропадут; каждая строка будет записана в «Удалено из чека».'**
  String logoutCartAsk(int lines, int held);

  /// No description provided for @apiForbidden.
  ///
  /// In ru, this message translates to:
  /// **'Недостаточно прав для этого действия. Обратитесь к владельцу.'**
  String get apiForbidden;

  /// No description provided for @apiNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Не найдено — возможно, запись уже удалена. Обновите список.'**
  String get apiNotFound;

  /// No description provided for @apiThrottled.
  ///
  /// In ru, this message translates to:
  /// **'Слишком много запросов. Подождите минуту и повторите.'**
  String get apiThrottled;

  /// No description provided for @apiFieldRequired.
  ///
  /// In ru, this message translates to:
  /// **'Заполните обязательное поле.'**
  String get apiFieldRequired;

  /// No description provided for @apiNumberInvalid.
  ///
  /// In ru, this message translates to:
  /// **'Введите число.'**
  String get apiNumberInvalid;

  /// No description provided for @apiAlreadyExists.
  ///
  /// In ru, this message translates to:
  /// **'Такая запись уже есть.'**
  String get apiAlreadyExists;

  /// No description provided for @receiptOfflineNote.
  ///
  /// In ru, this message translates to:
  /// **'Чек сохранён без связи — уйдёт на сервер автоматически'**
  String get receiptOfflineNote;

  /// No description provided for @recStageCompress.
  ///
  /// In ru, this message translates to:
  /// **'Сжимаю фото…'**
  String get recStageCompress;

  /// No description provided for @recStageReadInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Читаю накладную…'**
  String get recStageReadInvoice;

  /// No description provided for @recStageMatch.
  ///
  /// In ru, this message translates to:
  /// **'Ищу товары в каталоге…'**
  String get recStageMatch;

  /// No description provided for @recStepOf.
  ///
  /// In ru, this message translates to:
  /// **'Шаг {n} из {total}'**
  String recStepOf(int n, int total);

  /// No description provided for @recSlowAsk.
  ///
  /// In ru, this message translates to:
  /// **'Читается долго. Подождите или выберите действие:'**
  String get recSlowAsk;

  /// No description provided for @recManual.
  ///
  /// In ru, this message translates to:
  /// **'Ввести вручную'**
  String get recManual;

  /// No description provided for @recRetakeCloser.
  ///
  /// In ru, this message translates to:
  /// **'Сфотографировать ближе'**
  String get recRetakeCloser;

  /// No description provided for @bindRowTitle.
  ///
  /// In ru, this message translates to:
  /// **'Отсканируйте штрихкод товара'**
  String get bindRowTitle;

  /// No description provided for @bindRowOf.
  ///
  /// In ru, this message translates to:
  /// **'Товар {n} из {total}'**
  String bindRowOf(int n, int total);

  /// No description provided for @bindTakenDraft.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже у строки «{name}» этой накладной.'**
  String bindTakenDraft(String code, String name);

  /// No description provided for @bindTakenAskRow.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже у товара «{name}» в каталоге.\n«Выбрать» — эта строка станет товаром «{name}».\n«Оставить» — код останется у «{name}», эта строка будет без штрихкода.'**
  String bindTakenAskRow(String code, String name);

  /// No description provided for @bindUseOwner.
  ///
  /// In ru, this message translates to:
  /// **'Выбрать «{name}»'**
  String bindUseOwner(String name);

  /// No description provided for @camNoCode.
  ///
  /// In ru, this message translates to:
  /// **'Нет штрихкода'**
  String get camNoCode;

  /// No description provided for @camBindBtn.
  ///
  /// In ru, this message translates to:
  /// **'Отсканировать штрихкод'**
  String get camBindBtn;

  /// No description provided for @camCodeBound.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code}'**
  String camCodeBound(String code);

  /// No description provided for @camBindQueueBanner.
  ///
  /// In ru, this message translates to:
  /// **'Без штрихкода: {n}'**
  String camBindQueueBanner(int n);

  /// No description provided for @camBindQueueBtn.
  ///
  /// In ru, this message translates to:
  /// **'Привязать по очереди'**
  String get camBindQueueBtn;

  /// No description provided for @camBindAsk.
  ///
  /// In ru, this message translates to:
  /// **'Позиции без штрихкода: {n}. Отсканировать их по очереди?'**
  String camBindAsk(int n);

  /// No description provided for @camBindLater.
  ///
  /// In ru, this message translates to:
  /// **'Позже'**
  String get camBindLater;

  /// No description provided for @camBindStart.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать'**
  String get camBindStart;

  /// No description provided for @camBindDone.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкоды привязаны: {n}'**
  String camBindDone(int n);

  /// No description provided for @camBindQueuedNote.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод записан на телефоне — уйдёт на сервер при связи'**
  String get camBindQueuedNote;

  /// No description provided for @kindBarcode.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод товара'**
  String get kindBarcode;

  /// No description provided for @camGroupToggle.
  ///
  /// In ru, this message translates to:
  /// **'Объединять вкусы и варианты в один товар'**
  String get camGroupToggle;

  /// No description provided for @camAiCommand.
  ///
  /// In ru, this message translates to:
  /// **'Своя команда ИИ'**
  String get camAiCommand;

  /// No description provided for @camAiCommandHint.
  ///
  /// In ru, this message translates to:
  /// **'Например: объединяй вкусы; не объединяй; бренд — Асу'**
  String get camAiCommandHint;

  /// No description provided for @camAiSheetTitle.
  ///
  /// In ru, this message translates to:
  /// **'Команда ИИ для накладной'**
  String get camAiSheetTitle;

  /// No description provided for @camAiReset.
  ///
  /// In ru, this message translates to:
  /// **'Сбросить'**
  String get camAiReset;

  /// No description provided for @camAiNote.
  ///
  /// In ru, this message translates to:
  /// **'Команда запоминается на этом телефоне для вашей учётной записи.'**
  String get camAiNote;

  /// No description provided for @camVariantPlain.
  ///
  /// In ru, this message translates to:
  /// **'Обычный'**
  String get camVariantPlain;

  /// No description provided for @camSplit.
  ///
  /// In ru, this message translates to:
  /// **'Разъединить'**
  String get camSplit;

  /// No description provided for @camMergeWith.
  ///
  /// In ru, this message translates to:
  /// **'Объединить с…'**
  String get camMergeWith;

  /// No description provided for @camMergePick.
  ///
  /// In ru, this message translates to:
  /// **'С каким товаром объединить?'**
  String get camMergePick;

  /// No description provided for @camMergeAsk.
  ///
  /// In ru, this message translates to:
  /// **'«{name}»: варианты с разными ценами ({prices} сом). Объединить в один товар?'**
  String camMergeAsk(String name, String prices);

  /// No description provided for @camMergeYes.
  ///
  /// In ru, this message translates to:
  /// **'Объединить'**
  String get camMergeYes;

  /// No description provided for @camMergeNo.
  ///
  /// In ru, this message translates to:
  /// **'Не объединять'**
  String get camMergeNo;

  /// No description provided for @camGroupSummary.
  ///
  /// In ru, this message translates to:
  /// **'Товаров: {n}, вариантов (доп. кодов): {m}'**
  String camGroupSummary(int n, int m);

  /// No description provided for @camMerged.
  ///
  /// In ru, this message translates to:
  /// **'Объединено в один товар'**
  String get camMerged;

  /// No description provided for @camSplitDone.
  ///
  /// In ru, this message translates to:
  /// **'Разъединено'**
  String get camSplitDone;

  /// No description provided for @camVariantsTitle.
  ///
  /// In ru, this message translates to:
  /// **'Варианты: {n}'**
  String camVariantsTitle(int n);

  /// No description provided for @bindTakenServer.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод {code} уже у товара «{name}»'**
  String bindTakenServer(String code, String name);

  /// No description provided for @shopModeBazaar.
  ///
  /// In ru, this message translates to:
  /// **'Базар'**
  String get shopModeBazaar;

  /// No description provided for @shopModeBazaarSub.
  ///
  /// In ru, this message translates to:
  /// **'Рынок, контейнер, павильон: розница и опт'**
  String get shopModeBazaarSub;

  /// No description provided for @shopSearchBazaar.
  ///
  /// In ru, this message translates to:
  /// **'Название, штрихкод'**
  String get shopSearchBazaar;

  /// No description provided for @shopEmptyBazaar.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Ищите по названию или штрихкоду.'**
  String get shopEmptyBazaar;

  /// No description provided for @shopModeAutoparts.
  ///
  /// In ru, this message translates to:
  /// **'Автозапчасти и автотовары'**
  String get shopModeAutoparts;

  /// No description provided for @shopModeAutopartsSub.
  ///
  /// In ru, this message translates to:
  /// **'Запчасти, масла, автохимия; поиск по каталожному номеру'**
  String get shopModeAutopartsSub;

  /// No description provided for @shopSearchAutoparts.
  ///
  /// In ru, this message translates to:
  /// **'Название, каталожный номер, OEM'**
  String get shopSearchAutoparts;

  /// No description provided for @shopEmptyAutoparts.
  ///
  /// In ru, this message translates to:
  /// **'Ничего не найдено. Ищите по названию, каталожному номеру (OEM, кросс-номер) или штрихкоду.'**
  String get shopEmptyAutoparts;

  /// No description provided for @recvModeBazaar.
  ///
  /// In ru, this message translates to:
  /// **'Базар: приход по названию и штрихкоду; количество — штуки или вес.'**
  String get recvModeBazaar;

  /// No description provided for @recvModeAutoparts.
  ///
  /// In ru, this message translates to:
  /// **'Автозапчасти: находите товар по каталожному номеру; количество — в штуках, комплектах и парах.'**
  String get recvModeAutoparts;

  /// No description provided for @loginDeviceKeyRequired.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось определить это устройство. Обновите приложение NurCRM и повторите вход.'**
  String get loginDeviceKeyRequired;

  /// No description provided for @deviceSlotTitle.
  ///
  /// In ru, this message translates to:
  /// **'Вход уже есть на другом устройстве'**
  String get deviceSlotTitle;

  /// No description provided for @deviceSlotBody.
  ///
  /// In ru, this message translates to:
  /// **'Вы уже входили на другом устройстве. Выйти там и войти здесь?\n\nНа том устройстве вход закроется.'**
  String get deviceSlotBody;

  /// No description provided for @deviceSlotConfirm.
  ///
  /// In ru, this message translates to:
  /// **'Выйти там и войти здесь'**
  String get deviceSlotConfirm;

  /// No description provided for @pinTitle.
  ///
  /// In ru, this message translates to:
  /// **'PIN владельца или администратора'**
  String get pinTitle;

  /// No description provided for @pinReturnInfo.
  ///
  /// In ru, this message translates to:
  /// **'Для возврата этого чека сервер просит подтверждение: введите PIN владельца или администратора (не пароль от входа).'**
  String get pinReturnInfo;

  /// No description provided for @pinFieldLabel.
  ///
  /// In ru, this message translates to:
  /// **'PIN'**
  String get pinFieldLabel;

  /// No description provided for @pinConfirm.
  ///
  /// In ru, this message translates to:
  /// **'Подтвердить'**
  String get pinConfirm;

  /// No description provided for @pinInvalid.
  ///
  /// In ru, this message translates to:
  /// **'PIN неверный.'**
  String get pinInvalid;

  /// No description provided for @pinInvalidLeft.
  ///
  /// In ru, this message translates to:
  /// **'PIN неверный. Осталось попыток: {n}.'**
  String pinInvalidLeft(int n);

  /// No description provided for @pinLocked.
  ///
  /// In ru, this message translates to:
  /// **'PIN заблокирован после неверных попыток. Повторите позже.'**
  String get pinLocked;

  /// No description provided for @pinNotSet.
  ///
  /// In ru, this message translates to:
  /// **'PIN не задан — задайте в Настройки → Сотрудники.'**
  String get pinNotSet;

  /// No description provided for @pinRequiredText.
  ///
  /// In ru, this message translates to:
  /// **'Это действие нужно подтвердить PIN-кодом владельца или администратора. Повторите и введите PIN.'**
  String get pinRequiredText;

  /// No description provided for @klWhyNoWifi.
  ///
  /// In ru, this message translates to:
  /// **'Телефон не подключён к Wi-Fi. Включите Wi-Fi и подключитесь к той же сети, что и компьютер с кассой (мобильный интернет не подходит).'**
  String get klWhyNoWifi;

  /// No description provided for @klWhyOtherNet.
  ///
  /// In ru, this message translates to:
  /// **'Телефон в другой сети Wi-Fi ({phone}), а касса — по адресу {kassa}. Подключите телефон к Wi-Fi того же роутера, что и касса, и отсканируйте QR снова.'**
  String klWhyOtherNet(String phone, String kassa);

  /// No description provided for @klWhyNoAnswer.
  ///
  /// In ru, this message translates to:
  /// **'Касса не отвечает, хотя телефон в той же сети. Чаще всего это брандмауэр Windows: на кассе в окне «Подключить телефон» будет красная подсказка — сделайте сеть «Частной» или разрешите NurCRM. Окно «Подключить телефон» на кассе должно быть открыто.'**
  String get klWhyNoAnswer;

  /// No description provided for @klWhyRefused.
  ///
  /// In ru, this message translates to:
  /// **'Компьютер с кассой найден, но приём с телефонов закрыт. На кассе: Настройки → включите «Принимать сканы с телефонов», затем «Подключить телефон».'**
  String get klWhyRefused;

  /// No description provided for @klWhyCodeExpired.
  ///
  /// In ru, this message translates to:
  /// **'Касса на связи, но код не подошёл: он действует 5 минут и меняется по кнопке «Новый код». На кассе нажмите «Новый код» и отсканируйте QR снова.'**
  String get klWhyCodeExpired;

  /// No description provided for @klQrCloser.
  ///
  /// In ru, this message translates to:
  /// **'Не читается? Поднесите телефон ближе (15–25 см), чтобы QR занял почти весь квадрат, и уберите блики. Или сфотографируйте QR.'**
  String get klQrCloser;

  /// No description provided for @klPhotoQr.
  ///
  /// In ru, this message translates to:
  /// **'Сфотографировать QR'**
  String get klPhotoQr;

  /// No description provided for @klPhotoQrNone.
  ///
  /// In ru, this message translates to:
  /// **'На фото не найден QR-код кассы. Сфотографируйте его ближе и ровнее.'**
  String get klPhotoQrNone;

  /// No description provided for @saTitle.
  ///
  /// In ru, this message translates to:
  /// **'Аналитика склада'**
  String get saTitle;

  /// No description provided for @saDesc.
  ///
  /// In ru, this message translates to:
  /// **'Сколько товаров на складе, на какую сумму, что закончилось и где не хватает цены или штрихкода.'**
  String get saDesc;

  /// No description provided for @saPositions.
  ///
  /// In ru, this message translates to:
  /// **'Товаров (позиций)'**
  String get saPositions;

  /// No description provided for @saUnits.
  ///
  /// In ru, this message translates to:
  /// **'Единиц на складе'**
  String get saUnits;

  /// No description provided for @saRetail.
  ///
  /// In ru, this message translates to:
  /// **'Стоимость по продаже'**
  String get saRetail;

  /// No description provided for @saPurchase.
  ///
  /// In ru, this message translates to:
  /// **'Стоимость по закупке'**
  String get saPurchase;

  /// No description provided for @saMarkup.
  ///
  /// In ru, this message translates to:
  /// **'Наценка на остаток'**
  String get saMarkup;

  /// No description provided for @saZero.
  ///
  /// In ru, this message translates to:
  /// **'Нет в наличии'**
  String get saZero;

  /// No description provided for @saLow.
  ///
  /// In ru, this message translates to:
  /// **'Заканчивается'**
  String get saLow;

  /// No description provided for @saMinus.
  ///
  /// In ru, this message translates to:
  /// **'В минусе'**
  String get saMinus;

  /// No description provided for @saNoPrice.
  ///
  /// In ru, this message translates to:
  /// **'Без цены'**
  String get saNoPrice;

  /// No description provided for @saNoCode.
  ///
  /// In ru, this message translates to:
  /// **'Без штрихкода'**
  String get saNoCode;

  /// No description provided for @saAttention.
  ///
  /// In ru, this message translates to:
  /// **'Что требует внимания'**
  String get saAttention;

  /// No description provided for @saAttentionHint.
  ///
  /// In ru, this message translates to:
  /// **'Нажмите на плитку — откроется список склада с этим фильтром.'**
  String get saAttentionHint;

  /// No description provided for @saBySale.
  ///
  /// In ru, this message translates to:
  /// **'по цене продажи'**
  String get saBySale;

  /// No description provided for @saByCategory.
  ///
  /// In ru, this message translates to:
  /// **'Склад по категориям'**
  String get saByCategory;

  /// No description provided for @saNoCategory.
  ///
  /// In ru, this message translates to:
  /// **'Без категории'**
  String get saNoCategory;

  /// No description provided for @saTop.
  ///
  /// In ru, this message translates to:
  /// **'Топ-10 товаров по стоимости остатка'**
  String get saTop;

  /// No description provided for @saRecent.
  ///
  /// In ru, this message translates to:
  /// **'Последние поступления'**
  String get saRecent;

  /// No description provided for @saRecentNone.
  ///
  /// In ru, this message translates to:
  /// **'Приходов от поставщиков не найдено'**
  String get saRecentNone;

  /// No description provided for @saRecentNoLink.
  ///
  /// In ru, this message translates to:
  /// **'Поступления загрузятся, когда появится связь'**
  String get saRecentNoLink;

  /// No description provided for @saPurchaseMissing.
  ///
  /// In ru, this message translates to:
  /// **'Закупка не задана у {n} товаров — в стоимость по закупке они не вошли.'**
  String saPurchaseMissing(int n);

  /// No description provided for @saEmpty.
  ///
  /// In ru, this message translates to:
  /// **'На складе пока нет товаров'**
  String get saEmpty;

  /// No description provided for @saEmptyHint.
  ///
  /// In ru, this message translates to:
  /// **'Загрузите каталог: «Склад» → «Обновить каталог».'**
  String get saEmptyHint;

  /// No description provided for @saHow.
  ///
  /// In ru, this message translates to:
  /// **'Считается по товарам, загруженным на телефон (услуги не входят). Единицы — без весовых товаров. Стоимость — остаток × цена; товары в минусе в стоимость не входят. Цену закупки видят только владелец и администратор.'**
  String get saHow;

  /// No description provided for @apTitle.
  ///
  /// In ru, this message translates to:
  /// **'Автозапчасть'**
  String get apTitle;

  /// No description provided for @apPartNo.
  ///
  /// In ru, this message translates to:
  /// **'Номер детали (артикул / OEM)'**
  String get apPartNo;

  /// No description provided for @apPartNoHint.
  ///
  /// In ru, this message translates to:
  /// **'Например CZ-031 или 0986-452-041'**
  String get apPartNoHint;

  /// No description provided for @apPartNoNeed.
  ///
  /// In ru, this message translates to:
  /// **'Укажите номер детали: по нему запчасть находят и продают.'**
  String get apPartNoNeed;

  /// No description provided for @apCross.
  ///
  /// In ru, this message translates to:
  /// **'Кросс-номера и аналоги (необязательно)'**
  String get apCross;

  /// No description provided for @apCrossHint.
  ///
  /// In ru, this message translates to:
  /// **'Через запятую: Mann W 811/80, Knecht OC 983'**
  String get apCrossHint;

  /// No description provided for @apCond.
  ///
  /// In ru, this message translates to:
  /// **'Состояние'**
  String get apCond;

  /// No description provided for @apCondNew.
  ///
  /// In ru, this message translates to:
  /// **'Новая'**
  String get apCondNew;

  /// No description provided for @apCondUsed.
  ///
  /// In ru, this message translates to:
  /// **'Б/у'**
  String get apCondUsed;

  /// No description provided for @apCondRefurb.
  ///
  /// In ru, this message translates to:
  /// **'Восстановленная'**
  String get apCondRefurb;

  /// No description provided for @apCell.
  ///
  /// In ru, this message translates to:
  /// **'Ячейка (например A-3-2)'**
  String get apCell;

  /// No description provided for @apFits.
  ///
  /// In ru, this message translates to:
  /// **'Подходит к (марка, модель авто)'**
  String get apFits;

  /// No description provided for @apFitsHint.
  ///
  /// In ru, this message translates to:
  /// **'Toyota Camry 2012-2017; каждое авто с новой строки'**
  String get apFitsHint;

  /// No description provided for @apPartLine.
  ///
  /// In ru, this message translates to:
  /// **'Арт. {no}'**
  String apPartLine(String no);

  /// No description provided for @apCellShort.
  ///
  /// In ru, this message translates to:
  /// **'яч. {cell}'**
  String apCellShort(String cell);

  /// No description provided for @apNotFoundAsk.
  ///
  /// In ru, this message translates to:
  /// **'Номер или код «{code}» не найден в каталоге. Добавить новый товар с этим номером детали?'**
  String apNotFoundAsk(String code);

  /// No description provided for @apOem.
  ///
  /// In ru, this message translates to:
  /// **'OEM-номера (оригинальные)'**
  String get apOem;

  /// No description provided for @apFound.
  ///
  /// In ru, this message translates to:
  /// **'Найдено: {info}'**
  String apFound(String info);

  /// No description provided for @apFill.
  ///
  /// In ru, this message translates to:
  /// **'Подставить'**
  String get apFill;

  /// No description provided for @apOpen.
  ///
  /// In ru, this message translates to:
  /// **'Открыть / приход'**
  String get apOpen;

  /// No description provided for @apExists.
  ///
  /// In ru, this message translates to:
  /// **'Такая деталь уже есть в каталоге. Чтобы не создавать дубль, откройте её и оформите приход. Данные можно подставить и в новую карточку (например, б/у).'**
  String get apExists;

  /// No description provided for @apSearching.
  ///
  /// In ru, this message translates to:
  /// **'Ищем номер в каталоге…'**
  String get apSearching;

  /// No description provided for @ocrPhotoNumber.
  ///
  /// In ru, this message translates to:
  /// **'Фото номера'**
  String get ocrPhotoNumber;

  /// No description provided for @ocrReading.
  ///
  /// In ru, this message translates to:
  /// **'Читаю номер с фото…'**
  String get ocrReading;

  /// No description provided for @ocrPickTitle.
  ///
  /// In ru, this message translates to:
  /// **'Выберите номер детали'**
  String get ocrPickTitle;

  /// No description provided for @ocrNone.
  ///
  /// In ru, this message translates to:
  /// **'На фото не нашлось номера детали. Снимите ближе и ровнее или введите номер вручную.'**
  String get ocrNone;

  /// No description provided for @ocrMore.
  ///
  /// In ru, this message translates to:
  /// **'Распознать точнее (ИИ)'**
  String get ocrMore;

  /// No description provided for @ocrAiReading.
  ///
  /// In ru, this message translates to:
  /// **'ИИ ищет номер детали…'**
  String get ocrAiReading;

  /// No description provided for @ocrCameraDenied.
  ///
  /// In ru, this message translates to:
  /// **'Нет доступа к камере. Разрешите камеру для NurCRM в настройках телефона.'**
  String get ocrCameraDenied;

  /// No description provided for @ocrOffline.
  ///
  /// In ru, this message translates to:
  /// **'Нет интернета — распознать точнее (ИИ) сейчас нельзя. Номер на телефоне распознаётся и без связи.'**
  String get ocrOffline;

  /// No description provided for @ocrFailed.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось распознать фото: {error}'**
  String ocrFailed(String error);

  /// No description provided for @ocrAiInfo.
  ///
  /// In ru, this message translates to:
  /// **'ИИ: {info}'**
  String ocrAiInfo(String info);

  /// No description provided for @apSrcCatalog.
  ///
  /// In ru, this message translates to:
  /// **'Справочник деталей'**
  String get apSrcCatalog;

  /// No description provided for @apSrcSupplier.
  ///
  /// In ru, this message translates to:
  /// **'Прайс: {supplier}'**
  String apSrcSupplier(String supplier);

  /// No description provided for @apSrcOwn.
  ///
  /// In ru, this message translates to:
  /// **'Вы уже подставляли'**
  String get apSrcOwn;

  /// No description provided for @apRefPrice.
  ///
  /// In ru, this message translates to:
  /// **'Закупка: {price}'**
  String apRefPrice(String price);

  /// No description provided for @recvPartAdd.
  ///
  /// In ru, this message translates to:
  /// **'В приход'**
  String get recvPartAdd;

  /// No description provided for @recvPartNew.
  ///
  /// In ru, this message translates to:
  /// **'Новая деталь'**
  String get recvPartNew;

  /// No description provided for @recvPartNumberLine.
  ///
  /// In ru, this message translates to:
  /// **'Номер детали: {number}'**
  String recvPartNumberLine(String number);

  /// No description provided for @recvPartNothing.
  ///
  /// In ru, this message translates to:
  /// **'По номеру ничего не найдено'**
  String get recvPartNothing;

  /// No description provided for @checkScanQr.
  ///
  /// In ru, this message translates to:
  /// **'Сканировать QR чека'**
  String get checkScanQr;

  /// No description provided for @checkNumberHint.
  ///
  /// In ru, this message translates to:
  /// **'Номер чека или товар'**
  String get checkNumberHint;

  /// No description provided for @checkSearchingNumber.
  ///
  /// In ru, this message translates to:
  /// **'Ищу чек №{number}…'**
  String checkSearchingNumber(String number);

  /// No description provided for @checkFoundServer.
  ///
  /// In ru, this message translates to:
  /// **'Найден на сервере'**
  String get checkFoundServer;

  /// No description provided for @checkNotFoundNumber.
  ///
  /// In ru, this message translates to:
  /// **'Чек №{number} не найден'**
  String checkNotFoundNumber(String number);

  /// No description provided for @checkOfflineNumber.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи — чек №{number} ищется только среди загруженных'**
  String checkOfflineNumber(String number);

  /// No description provided for @checkQrUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Это не QR чека NurCRM'**
  String get checkQrUnknown;

  /// No description provided for @checkQrNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Чек по этому QR не найден среди последних продаж. Введите номер чека с бумаги.'**
  String get checkQrNotFound;

  /// No description provided for @suppliersCached.
  ///
  /// In ru, this message translates to:
  /// **'Данные из сохранённой копии (нет связи)'**
  String get suppliersCached;

  /// No description provided for @lpTitle.
  ///
  /// In ru, this message translates to:
  /// **'Языковой пакет не подключён'**
  String get lpTitle;

  /// No description provided for @lpBody.
  ///
  /// In ru, this message translates to:
  /// **'Английский, турецкий и узбекский языки входят в пакет «Язык». Его подключает владелец компании в программе владельца: Маркетплейс (Дополнения) → «Язык». После подключения нажмите «Проверить снова» — язык включится сразу, без перезапуска.'**
  String get lpBody;

  /// No description provided for @lpCheck.
  ///
  /// In ru, this message translates to:
  /// **'Проверить снова'**
  String get lpCheck;

  /// No description provided for @lpStillOff.
  ///
  /// In ru, this message translates to:
  /// **'Пакет «Язык» пока не подключён у компании'**
  String get lpStillOff;

  /// No description provided for @lpNoServer.
  ///
  /// In ru, this message translates to:
  /// **'Не удалось проверить: нет связи с сервером'**
  String get lpNoServer;

  /// No description provided for @retBonusBack.
  ///
  /// In ru, this message translates to:
  /// **'Вернётся клиенту ≈{n} баллов'**
  String retBonusBack(String n);

  /// No description provided for @retBonusRevert.
  ///
  /// In ru, this message translates to:
  /// **'Спишется начисленных ≈{n} баллов'**
  String retBonusRevert(String n);

  /// No description provided for @phoneReqDone.
  ///
  /// In ru, this message translates to:
  /// **'Сделано'**
  String get phoneReqDone;

  /// No description provided for @phoneReqSaved.
  ///
  /// In ru, this message translates to:
  /// **'Номер телефона сохранён.'**
  String get phoneReqSaved;

  /// No description provided for @phoneReqSaveFailed.
  ///
  /// In ru, this message translates to:
  /// **'Номер не сохранён. {reason}'**
  String phoneReqSaveFailed(String reason);

  /// No description provided for @phoneReqRemoveFailed.
  ///
  /// In ru, this message translates to:
  /// **'Убрать плашку не удалось. {reason}'**
  String phoneReqRemoveFailed(String reason);

  /// No description provided for @phoneReqSavedNotRemoved.
  ///
  /// In ru, this message translates to:
  /// **'Номер сохранён, но плашку убрать не удалось — нажмите «Убрать» позже. {reason}'**
  String phoneReqSavedNotRemoved(String reason);

  /// No description provided for @shiftAlreadyClosedAuto.
  ///
  /// In ru, this message translates to:
  /// **'Смена уже закрыта сервером в {time} (автозакрытие). Для новых продаж откройте новую смену.'**
  String shiftAlreadyClosedAuto(String time);

  /// No description provided for @shiftAlreadyClosedAt.
  ///
  /// In ru, this message translates to:
  /// **'Смена уже закрыта в {time}.'**
  String shiftAlreadyClosedAt(String time);

  /// No description provided for @shiftAlreadyClosed.
  ///
  /// In ru, this message translates to:
  /// **'Смена уже закрыта.'**
  String get shiftAlreadyClosed;

  /// No description provided for @shiftClosedByServerTitle.
  ///
  /// In ru, this message translates to:
  /// **'Смена закрыта сервером'**
  String get shiftClosedByServerTitle;

  /// No description provided for @shiftClosedByServerBody.
  ///
  /// In ru, this message translates to:
  /// **'Оплата не проведена: сервер уже закрыл вашу смену (например, в полночь). Чек сохранён — откройте новую смену и нажмите «Оплатить» ещё раз.'**
  String get shiftClosedByServerBody;

  /// No description provided for @shiftClosedPayRefreshed.
  ///
  /// In ru, this message translates to:
  /// **'Смена обновлена с сервера. Нажмите «Оплатить» ещё раз.'**
  String get shiftClosedPayRefreshed;

  /// No description provided for @apiSaleShiftClosedWait.
  ///
  /// In ru, this message translates to:
  /// **'Смена закрыта сервером — чек дождётся смены и уйдёт сам. Деньги и чек не потеряны.'**
  String get apiSaleShiftClosedWait;

  /// No description provided for @couponLine.
  ///
  /// In ru, this message translates to:
  /// **'Купон {mask}: −{sum} сом'**
  String couponLine(String mask, String sum);

  /// No description provided for @couponLineLeft.
  ///
  /// In ru, this message translates to:
  /// **'Купон {mask}: −{sum} сом · осталось применений: {n}'**
  String couponLineLeft(String mask, String sum, int n);

  /// No description provided for @couponMenu.
  ///
  /// In ru, this message translates to:
  /// **'Купон'**
  String get couponMenu;

  /// No description provided for @couponEnterTitle.
  ///
  /// In ru, this message translates to:
  /// **'Скидочный купон'**
  String get couponEnterTitle;

  /// No description provided for @couponEnterHint.
  ///
  /// In ru, this message translates to:
  /// **'Код купона (NMC…)'**
  String get couponEnterHint;

  /// No description provided for @couponApply.
  ///
  /// In ru, this message translates to:
  /// **'Применить'**
  String get couponApply;

  /// No description provided for @couponRemove.
  ///
  /// In ru, this message translates to:
  /// **'Снять купон'**
  String get couponRemove;

  /// No description provided for @couponCartEmpty.
  ///
  /// In ru, this message translates to:
  /// **'Сначала добавьте товары в чек, потом отсканируйте купон.'**
  String get couponCartEmpty;

  /// No description provided for @couponNoLink.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с сервером: скидочный купон проверяет только он. Купон не применён — продайте без него или повторите, когда связь появится.'**
  String get couponNoLink;

  /// No description provided for @couponNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Купон не найден: такого кода нет в системе. Скидка не применена.'**
  String get couponNotFound;

  /// No description provided for @couponBlocked.
  ///
  /// In ru, this message translates to:
  /// **'Купон заблокирован. Скидка не применена.'**
  String get couponBlocked;

  /// No description provided for @couponExpired.
  ///
  /// In ru, this message translates to:
  /// **'Срок действия купона истёк. Скидка не применена.'**
  String get couponExpired;

  /// No description provided for @couponExhausted.
  ///
  /// In ru, this message translates to:
  /// **'Купон уже использован: применений не осталось. Скидка не применена.'**
  String get couponExhausted;

  /// No description provided for @couponNotStarted.
  ///
  /// In ru, this message translates to:
  /// **'Срок действия купона ещё не начался. Скидка не применена.'**
  String get couponNotStarted;

  /// No description provided for @couponWrongClient.
  ///
  /// In ru, this message translates to:
  /// **'Это именной купон другого клиента. Скидка не применена.'**
  String get couponWrongClient;

  /// No description provided for @couponMinReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Сумма чека меньше минимальной для этого купона. Добавьте товары и примените купон ещё раз.'**
  String get couponMinReceipt;

  /// No description provided for @couponTooMany.
  ///
  /// In ru, this message translates to:
  /// **'Слишком много неверных кодов подряд. Подождите минуту и повторите.'**
  String get couponTooMany;

  /// No description provided for @couponUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Купон не принят сервером. Скидка не применена.'**
  String get couponUnknown;

  /// No description provided for @couponPayRefused.
  ///
  /// In ru, this message translates to:
  /// **'Купон снят из чека, оплата не проведена.'**
  String get couponPayRefused;

  /// No description provided for @couponReplacedDiscount.
  ///
  /// In ru, this message translates to:
  /// **'Скидку на чек заменил купон.'**
  String get couponReplacedDiscount;

  /// No description provided for @couponNoBonus.
  ///
  /// In ru, this message translates to:
  /// **'Баллы нельзя списать вместе с купоном.'**
  String get couponNoBonus;

  /// No description provided for @couponHint.
  ///
  /// In ru, this message translates to:
  /// **'Скидку по купону считает сервер — итог чека уточнится после оплаты.'**
  String get couponHint;

  /// No description provided for @modUpdateApp.
  ///
  /// In ru, this message translates to:
  /// **'Обновите приложение до {v}'**
  String modUpdateApp(String v);

  /// No description provided for @debtPrepayHow.
  ///
  /// In ru, this message translates to:
  /// **'Чем внесена предоплата'**
  String get debtPrepayHow;

  /// No description provided for @checkPickOne.
  ///
  /// In ru, this message translates to:
  /// **'Выберите чек в списке слева'**
  String get checkPickOne;

  /// No description provided for @shiftWaitReleaseTitle.
  ///
  /// In ru, this message translates to:
  /// **'Отправить чеки в текущую смену?'**
  String get shiftWaitReleaseTitle;

  /// No description provided for @shiftWaitReleaseBody.
  ///
  /// In ru, this message translates to:
  /// **'Чеков, которые сервер не принял в закрытую смену: {n}. Деньги по ним уже взяты, чеки не потеряны. Если отправить сейчас, сервер отнесёт их по времени продажи или к открытой смене, и наличные могут попасть в сегодняшний Z-отчёт. Продажи «в долг» останутся ждать.'**
  String shiftWaitReleaseBody(int n);

  /// No description provided for @shiftWaitReleaseOk.
  ///
  /// In ru, this message translates to:
  /// **'Отправить в текущую смену'**
  String get shiftWaitReleaseOk;

  /// No description provided for @shiftWaitDebtHeld.
  ///
  /// In ru, this message translates to:
  /// **'Продажи «в долг» ждут отдельного решения: {n}. Нажмите «Решить» в плашке.'**
  String shiftWaitDebtHeld(int n);

  /// No description provided for @shiftWaitDebtBar.
  ///
  /// In ru, this message translates to:
  /// **'Продаж «в долг» ждут решения: {n}. Сервер закрыл их смену, долг клиента пока не записан. Закрытию смены они не мешают.'**
  String shiftWaitDebtBar(int n);

  /// No description provided for @shiftWaitDebtDecide.
  ///
  /// In ru, this message translates to:
  /// **'Решить'**
  String get shiftWaitDebtDecide;

  /// No description provided for @shiftWaitDebtTitle.
  ///
  /// In ru, this message translates to:
  /// **'Продажи «в долг» ждут решения'**
  String get shiftWaitDebtTitle;

  /// No description provided for @shiftWaitDebtBody.
  ///
  /// In ru, this message translates to:
  /// **'Продаж «в долг», которые сервер не принял в закрытую смену: {n}. Товар отдан, долг клиента пока не записан. «Отправить в текущую смену» — сервер запишет их в открытую смену или по времени продажи. «Снять» — чек уйдёт из очереди, долг клиента НЕ запишется, остаток товара на телефоне вернётся. Сами они ничего не отправляют.'**
  String shiftWaitDebtBody(int n);

  /// No description provided for @shiftWaitDebtSend.
  ///
  /// In ru, this message translates to:
  /// **'Отправить в текущую смену'**
  String get shiftWaitDebtSend;

  /// No description provided for @shiftWaitDebtDrop.
  ///
  /// In ru, this message translates to:
  /// **'Снять'**
  String get shiftWaitDebtDrop;

  /// No description provided for @shiftWaitDebtDropAsk.
  ///
  /// In ru, this message translates to:
  /// **'Снять продажи «в долг»: {n}? Долг клиента НЕ запишется, чеки пропадут из очереди. Отменить это нельзя.'**
  String shiftWaitDebtDropAsk(int n);

  /// No description provided for @shiftWaitDebtDropOk.
  ///
  /// In ru, this message translates to:
  /// **'Снять чеки'**
  String get shiftWaitDebtDropOk;

  /// No description provided for @shiftWaitDebtSending.
  ///
  /// In ru, this message translates to:
  /// **'Отправляется… Дождитесь результата.'**
  String get shiftWaitDebtSending;

  /// No description provided for @shiftWaitDebtSendDone.
  ///
  /// In ru, this message translates to:
  /// **'Продажи «в долг» отправлены.'**
  String get shiftWaitDebtSendDone;

  /// No description provided for @shiftWaitDebtSendStill.
  ///
  /// In ru, this message translates to:
  /// **'Не все отправлены, ещё ждут: {n}. Проверьте связь и смену — чеки не потеряны.'**
  String shiftWaitDebtSendStill(int n);

  /// No description provided for @shiftWaitDebtNeedShift.
  ///
  /// In ru, this message translates to:
  /// **'Сначала откройте смену: продажи «в долг» уйдут в открытую смену.'**
  String get shiftWaitDebtNeedShift;

  /// No description provided for @shiftWaitDebtDropPrepay.
  ///
  /// In ru, this message translates to:
  /// **'Внесённая предоплата ({sum} сом) остаётся в ящике — оформите её отдельно.'**
  String shiftWaitDebtDropPrepay(String sum);

  /// No description provided for @payDebtMixedUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Наличная часть ({cash} сом) принята. Безналичная часть ({non} сом): исход неизвестен — связь оборвалась. Сверьте остаток долга клиента; повторять можно только ту же сумму (повтор безопасен).'**
  String payDebtMixedUnknown(String cash, String non);

  /// No description provided for @payDebtSameRecent.
  ///
  /// In ru, this message translates to:
  /// **'Такая же оплата {sum} сом от этого клиента уже принята в {time}. Если это повторное нажатие — отмените.'**
  String payDebtSameRecent(String sum, String time);

  /// No description provided for @shiftWaitBar.
  ///
  /// In ru, this message translates to:
  /// **'Чеков ждут смену: {n}. Сервер закрыл их смену — чеки и деньги не потеряны, они уйдут после решения.'**
  String shiftWaitBar(int n);

  /// No description provided for @closeShiftWaitClosedBody.
  ///
  /// In ru, this message translates to:
  /// **'Сервер уже закрыл смену сам (например, в полночь). Чеков ждут новую смену: {n}. Они не потеряны. Откройте смену — и решите, куда отправить эти чеки.'**
  String closeShiftWaitClosedBody(int n);

  /// No description provided for @closeShiftNoShiftBody.
  ///
  /// In ru, this message translates to:
  /// **'Закрывать нечего: открытой смены нет. Откройте новую смену, чтобы продолжить продажи.'**
  String get closeShiftNoShiftBody;

  /// No description provided for @subTitle.
  ///
  /// In ru, this message translates to:
  /// **'Подписка'**
  String get subTitle;

  /// No description provided for @subValidUntil.
  ///
  /// In ru, this message translates to:
  /// **'Подписка до {date}'**
  String subValidUntil(String date);

  /// No description provided for @subPlan.
  ///
  /// In ru, this message translates to:
  /// **'Тариф'**
  String get subPlan;

  /// No description provided for @subTerm.
  ///
  /// In ru, this message translates to:
  /// **'Срок'**
  String get subTerm;

  /// No description provided for @subMonths.
  ///
  /// In ru, this message translates to:
  /// **'{n} мес.'**
  String subMonths(int n);

  /// No description provided for @subDiscountBadge.
  ///
  /// In ru, this message translates to:
  /// **'скидка {p} %'**
  String subDiscountBadge(String p);

  /// No description provided for @subGiftBadge.
  ///
  /// In ru, this message translates to:
  /// **'+{n} мес. в подарок'**
  String subGiftBadge(int n);

  /// No description provided for @subFeeNote.
  ///
  /// In ru, this message translates to:
  /// **'К оплате: {price} + комиссия банка {fee} (её платит клиент, один раз на счёт) = {total}. Точный итог покажет сервер на следующем шаге.'**
  String subFeeNote(String price, String fee, String total);

  /// No description provided for @subFeeNoteShort.
  ///
  /// In ru, this message translates to:
  /// **'К оплате — цена тарифа за выбранный срок плюс комиссия банка {fee}. Точный итог покажет сервер на следующем шаге.'**
  String subFeeNoteShort(String fee);

  /// No description provided for @subPayElqr.
  ///
  /// In ru, this message translates to:
  /// **'Оплатить через ELQR'**
  String get subPayElqr;

  /// No description provided for @subToPay.
  ///
  /// In ru, this message translates to:
  /// **'К оплате: {amount}'**
  String subToPay(String amount);

  /// No description provided for @subExtend.
  ///
  /// In ru, this message translates to:
  /// **'Подписка продлится на {total} мес. ({months} + {gift} в подарок)'**
  String subExtend(int total, int months, int gift);

  /// No description provided for @subWaiting.
  ///
  /// In ru, this message translates to:
  /// **'Ожидаем оплату…'**
  String get subWaiting;

  /// No description provided for @subProcessing.
  ///
  /// In ru, this message translates to:
  /// **'Банк проверяет оплату…'**
  String get subProcessing;

  /// No description provided for @subTimeLeft.
  ///
  /// In ru, this message translates to:
  /// **'Осталось {t}'**
  String subTimeLeft(String t);

  /// No description provided for @subOpenBank.
  ///
  /// In ru, this message translates to:
  /// **'Открыть банк'**
  String get subOpenBank;

  /// No description provided for @subCopyLink.
  ///
  /// In ru, this message translates to:
  /// **'Скопировать ссылку'**
  String get subCopyLink;

  /// No description provided for @subLinkCopied.
  ///
  /// In ru, this message translates to:
  /// **'Ссылка скопирована'**
  String get subLinkCopied;

  /// No description provided for @subCancelInvoice.
  ///
  /// In ru, this message translates to:
  /// **'Отменить счёт'**
  String get subCancelInvoice;

  /// No description provided for @subPaid.
  ///
  /// In ru, this message translates to:
  /// **'Оплачено'**
  String get subPaid;

  /// No description provided for @subPaidUntil.
  ///
  /// In ru, this message translates to:
  /// **'Подписка продлена до {date}'**
  String subPaidUntil(String date);

  /// No description provided for @subReceipt.
  ///
  /// In ru, this message translates to:
  /// **'Квитанция отправлена на почту'**
  String get subReceipt;

  /// No description provided for @subDone.
  ///
  /// In ru, this message translates to:
  /// **'Готово'**
  String get subDone;

  /// No description provided for @subNewQr.
  ///
  /// In ru, this message translates to:
  /// **'Новый QR'**
  String get subNewQr;

  /// No description provided for @subTryAgain.
  ///
  /// In ru, this message translates to:
  /// **'Попробовать снова'**
  String get subTryAgain;

  /// No description provided for @subExpired.
  ///
  /// In ru, this message translates to:
  /// **'Время оплаты вышло'**
  String get subExpired;

  /// No description provided for @subCancelled.
  ///
  /// In ru, this message translates to:
  /// **'Счёт отменён'**
  String get subCancelled;

  /// No description provided for @subFailed.
  ///
  /// In ru, this message translates to:
  /// **'Оплата не прошла. Деньги не списаны'**
  String get subFailed;

  /// No description provided for @subNewQrHint.
  ///
  /// In ru, this message translates to:
  /// **'Старый QR использовать нельзя — создайте новый счёт.'**
  String get subNewQrHint;

  /// No description provided for @subRetryHint.
  ///
  /// In ru, this message translates to:
  /// **'Можно нажать «Оплатить через ELQR» ещё раз — счёт не задвоится.'**
  String get subRetryHint;

  /// No description provided for @subPayMenu.
  ///
  /// In ru, this message translates to:
  /// **'Оплатить подписку'**
  String get subPayMenu;

  /// No description provided for @subPayMenuHint.
  ///
  /// In ru, this message translates to:
  /// **'Продление на 1, 3, 6 или 12 месяцев со скидкой за срок — счёт ELQR, оплата из любого банковского приложения.'**
  String get subPayMenuHint;

  /// No description provided for @subNoRights.
  ///
  /// In ru, this message translates to:
  /// **'Подписку оплачивает владелец или администратор компании.'**
  String get subNoRights;

  /// No description provided for @modFreeOnPlan.
  ///
  /// In ru, this message translates to:
  /// **'Входит в ваш тариф'**
  String get modFreeOnPlan;

  /// No description provided for @modUpdateBtn.
  ///
  /// In ru, this message translates to:
  /// **'Обновить приложение'**
  String get modUpdateBtn;

  /// No description provided for @srvErrPriceBelowCost.
  ///
  /// In ru, this message translates to:
  /// **'Цена продажи ниже закупочной. Сервер не принимает такую цену без права «продавать ниже закупки» — поднимите цену или обратитесь к владельцу.'**
  String get srvErrPriceBelowCost;

  /// No description provided for @srvErrPriceZero.
  ///
  /// In ru, this message translates to:
  /// **'Цена 0: сервер не принимает такую цену без подтверждения.'**
  String get srvErrPriceZero;

  /// No description provided for @srvErrBarcodeChecksum.
  ///
  /// In ru, this message translates to:
  /// **'Штрихкод не проходит проверку контрольной цифры — проверьте, правильно ли он введён.'**
  String get srvErrBarcodeChecksum;

  /// No description provided for @srvErrReceiptDuplicate.
  ///
  /// In ru, this message translates to:
  /// **'Накладная с таким номером от этого поставщика уже есть. Проверьте номер или не проводите приход повторно.'**
  String get srvErrReceiptDuplicate;

  /// No description provided for @srvErrQuantityBelowMin.
  ///
  /// In ru, this message translates to:
  /// **'Количество меньше минимального для этого товара. Увеличьте количество.'**
  String get srvErrQuantityBelowMin;

  /// No description provided for @srvErrQuantityStep.
  ///
  /// In ru, this message translates to:
  /// **'Количество не кратно шагу этого товара. Выберите количество, кратное шагу.'**
  String get srvErrQuantityStep;

  /// No description provided for @srvErrSaleUnit.
  ///
  /// In ru, this message translates to:
  /// **'Единица продажи (упаковка) выбрана неверно или её нет у товара. Обновите товар и выберите единицу заново.'**
  String get srvErrSaleUnit;

  /// No description provided for @srvErrObjectNotFound.
  ///
  /// In ru, this message translates to:
  /// **'Объект (стройка, заказ) не найден. Обновите список и выберите заново.'**
  String get srvErrObjectNotFound;

  /// No description provided for @srvErrCreditLimit.
  ///
  /// In ru, this message translates to:
  /// **'Превышен лимит долга клиента. Возьмите оплату или обратитесь к владельцу.'**
  String get srvErrCreditLimit;

  /// No description provided for @srvErrNegativeStock.
  ///
  /// In ru, this message translates to:
  /// **'Приход удалить нельзя: часть товара из него уже продана или списана — остаток стал бы отрицательным.'**
  String get srvErrNegativeStock;

  /// No description provided for @srvErrHasReturns.
  ///
  /// In ru, this message translates to:
  /// **'Приход удалить нельзя: по нему уже оформлен возврат поставщику.'**
  String get srvErrHasReturns;

  /// No description provided for @srvErrDebtPaid.
  ///
  /// In ru, this message translates to:
  /// **'Приход удалить нельзя: по его долгу уже платили поставщику.'**
  String get srvErrDebtPaid;

  /// No description provided for @srvErrVersionRequired.
  ///
  /// In ru, this message translates to:
  /// **'Данные изменились на сервере. Обновите экран и повторите.'**
  String get srvErrVersionRequired;

  /// No description provided for @srvErrReadOnly.
  ///
  /// In ru, this message translates to:
  /// **'У вас нет права менять товары (режим «только просмотр»). Обратитесь к владельцу.'**
  String get srvErrReadOnly;

  /// No description provided for @srvErrPinInvalid.
  ///
  /// In ru, this message translates to:
  /// **'PIN неверный.'**
  String get srvErrPinInvalid;

  /// No description provided for @srvErrPinLocked.
  ///
  /// In ru, this message translates to:
  /// **'PIN заблокирован после неверных попыток. Повторите позже.'**
  String get srvErrPinLocked;

  /// No description provided for @srvErrPinNotSet.
  ///
  /// In ru, this message translates to:
  /// **'PIN не задан — задайте его в настройках сотрудников.'**
  String get srvErrPinNotSet;

  /// No description provided for @srvErrSerialSold.
  ///
  /// In ru, this message translates to:
  /// **'Этот серийный номер уже продан. Проверьте номер.'**
  String get srvErrSerialSold;

  /// No description provided for @srvErrSerialCount.
  ///
  /// In ru, this message translates to:
  /// **'Число серийных номеров не совпадает с количеством в строке. Введите по номеру на каждую единицу.'**
  String get srvErrSerialCount;

  /// No description provided for @srvErrSerialDup.
  ///
  /// In ru, this message translates to:
  /// **'Серийный номер повторяется в одной строке чека. Уберите повтор.'**
  String get srvErrSerialDup;

  /// No description provided for @srvErrSerialLong.
  ///
  /// In ru, this message translates to:
  /// **'Серийный номер слишком длинный. Проверьте номер.'**
  String get srvErrSerialLong;

  /// No description provided for @srvErrNotEnoughStock.
  ///
  /// In ru, this message translates to:
  /// **'Товара на складе недостаточно. Уменьшите количество или оформите приход.'**
  String get srvErrNotEnoughStock;

  /// No description provided for @srvErrClientOutdated.
  ///
  /// In ru, this message translates to:
  /// **'Эта версия приложения устарела, сервер её не принимает. Обновите приложение — очередь сохранена и уйдёт после обновления.'**
  String get srvErrClientOutdated;

  /// No description provided for @srvErrBillingUnavailable.
  ///
  /// In ru, this message translates to:
  /// **'Оплата подписки через приложение ещё не подключена для вашей компании.'**
  String get srvErrBillingUnavailable;

  /// No description provided for @srvErrBillingInvalid.
  ///
  /// In ru, this message translates to:
  /// **'Срок подписки выбран неверно — выберите 1, 3, 6 или 12 месяцев.'**
  String get srvErrBillingInvalid;

  /// No description provided for @srvErrPlanUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Сервер не знает выбранный тариф — обновите экран и выберите заново.'**
  String get srvErrPlanUnknown;

  /// No description provided for @srvErrTooManyInvoices.
  ///
  /// In ru, this message translates to:
  /// **'Слишком много счетов — подождите немного и повторите.'**
  String get srvErrTooManyInvoices;

  /// No description provided for @srvErrBankUnavailable.
  ///
  /// In ru, this message translates to:
  /// **'Банк сейчас не отвечает. Деньги не списаны — попробуйте создать счёт ещё раз.'**
  String get srvErrBankUnavailable;

  /// No description provided for @srvErrInvoiceFinal.
  ///
  /// In ru, this message translates to:
  /// **'Этот счёт уже закрыт — создайте новый.'**
  String get srvErrInvoiceFinal;

  /// No description provided for @pcDefaultName.
  ///
  /// In ru, this message translates to:
  /// **'ПК'**
  String get pcDefaultName;

  /// No description provided for @pcSavedTitle.
  ///
  /// In ru, this message translates to:
  /// **'Товар сохранён на ПК'**
  String get pcSavedTitle;

  /// No description provided for @pcSavedBanner.
  ///
  /// In ru, this message translates to:
  /// **'Нет интернета — товар сохранён на ПК «{pc}». Он отправится на сервер, когда у ПК появится интернет.'**
  String pcSavedBanner(String pc);

  /// No description provided for @pcStQueued.
  ///
  /// In ru, this message translates to:
  /// **'Статус: ждёт отправки на сервер'**
  String get pcStQueued;

  /// No description provided for @pcStSent.
  ///
  /// In ru, this message translates to:
  /// **'Статус: отправлено на сервер'**
  String get pcStSent;

  /// No description provided for @pcStFailed.
  ///
  /// In ru, this message translates to:
  /// **'Статус: сервер не принял — {error}. Исправьте или уберите товар на ПК в «Неотправленном».'**
  String pcStFailed(String error);

  /// No description provided for @pcStUnknown.
  ///
  /// In ru, this message translates to:
  /// **'Статус: ПК такого товара не знает — его убрали из «Неотправленного»'**
  String get pcStUnknown;

  /// No description provided for @pcStNoLink.
  ///
  /// In ru, this message translates to:
  /// **'Нет связи с ПК — статус не проверен'**
  String get pcStNoLink;

  /// No description provided for @pcCheckStatus.
  ///
  /// In ru, this message translates to:
  /// **'Проверить статус'**
  String get pcCheckStatus;

  /// No description provided for @pcDone.
  ///
  /// In ru, this message translates to:
  /// **'Готово'**
  String get pcDone;

  /// No description provided for @pcPhotosSkipped.
  ///
  /// In ru, this message translates to:
  /// **'Фото через ПК не передаются — добавьте их позже в карточке товара.'**
  String get pcPhotosSkipped;

  /// No description provided for @pcSectionTitle.
  ///
  /// In ru, this message translates to:
  /// **'Товары через ПК'**
  String get pcSectionTitle;

  /// No description provided for @pcSectionHint.
  ///
  /// In ru, this message translates to:
  /// **'Товары, добавленные без интернета через ПК. Статус обновляется, когда ПК в сети.'**
  String get pcSectionHint;

  /// No description provided for @pcRemoveOp.
  ///
  /// In ru, this message translates to:
  /// **'Убрать из списка'**
  String get pcRemoveOp;

  /// No description provided for @pcQtyHint.
  ///
  /// In ru, this message translates to:
  /// **'Остаток добавите приходом, когда появится интернет.'**
  String get pcQtyHint;
}

class _AppLocalizationsDelegate
    extends LocalizationsDelegate<AppLocalizations> {
  const _AppLocalizationsDelegate();

  @override
  Future<AppLocalizations> load(Locale locale) {
    return SynchronousFuture<AppLocalizations>(lookupAppLocalizations(locale));
  }

  @override
  bool isSupported(Locale locale) =>
      <String>['en', 'ky', 'ru', 'tr', 'uz'].contains(locale.languageCode);

  @override
  bool shouldReload(_AppLocalizationsDelegate old) => false;
}

AppLocalizations lookupAppLocalizations(Locale locale) {
  // Lookup logic when only language code is specified.
  switch (locale.languageCode) {
    case 'en':
      return AppLocalizationsEn();
    case 'ky':
      return AppLocalizationsKy();
    case 'ru':
      return AppLocalizationsRu();
    case 'tr':
      return AppLocalizationsTr();
    case 'uz':
      return AppLocalizationsUz();
  }

  throw FlutterError(
    'AppLocalizations.delegate failed to load unsupported locale "$locale". This is likely '
    'an issue with the localizations generation tool. Please file an issue '
    'on GitHub with a reproducible sample app and the gen-l10n configuration '
    'that was used.',
  );
}
