// ignore: unused_import
import 'package:intl/intl.dart' as intl;

import 'app_localizations.dart';

// ignore_for_file: type=lint

/// The translations for Turkish (`tr`).
class AppLocalizationsTr extends AppLocalizations {
  AppLocalizationsTr([String locale = 'tr']) : super(locale);

  @override
  String get som => 'som';

  @override
  String get cancel => 'İptal';

  @override
  String get done => 'Tamam';

  @override
  String get save => 'Kaydet';

  @override
  String get retry => 'Tekrar dene';

  @override
  String get all => 'Tümü';

  @override
  String get loginTagline => 'Kasadaki ve webdeki ile aynı giriş';

  @override
  String get loginLabel => 'Kullanıcı adı veya telefon';

  @override
  String get loginHint => 'e-posta veya telefon';

  @override
  String get passwordLabel => 'Şifre';

  @override
  String get signIn => 'Giriş yap';

  @override
  String get loginEmpty => 'Kullanıcı adı ve şifreyi girin.';

  @override
  String get loginWrong => 'Kullanıcı adı veya şifre yanlış.';

  @override
  String get chooseCashbox => 'Kasa seçin';

  @override
  String get cashbox => 'Kasa';

  @override
  String get tabHome => 'Ana sayfa';

  @override
  String get tabSale => 'Satış';

  @override
  String get tabScan => 'Tarayıcı';

  @override
  String get tabChecks => 'Fişler';

  @override
  String get tabStock => 'Depo';

  @override
  String get newCheck => 'Yeni fiş';

  @override
  String get scanTileSub => 'Barkoda göre fiyat ve stok';

  @override
  String get checksTileSub => 'Gönder, yazdır';

  @override
  String get stockTileSub => 'Stok ve mal kabul';

  @override
  String shiftOpenSince(String time) {
    return 'Vardiya açık · $time';
  }

  @override
  String get shiftClosed => 'Vardiya kapalı';

  @override
  String get mySalesForShift => 'Bu vardiyadaki satışlarım';

  @override
  String checksCount(int n) {
    return '$n fiş';
  }

  @override
  String get openShift => 'Vardiyayı aç';

  @override
  String get closeShift => 'Vardiyayı kapat';

  @override
  String get openingCashHint => 'Başlangıçta kasadaki nakit';

  @override
  String get openShiftFirst => 'Önce ana ekranda vardiyayı açın.';

  @override
  String get offlineWorking =>
      'Sunucuyla bağlantı yok — satışlar telefonda saklanır. Bağlantı gelir gelmez gönderilir: uygulama açıksa hemen, arka planda yaklaşık 15 dakikada bir veya bir sonraki açılışta.';

  @override
  String runningOut(int n) {
    return '$n ürün tükeniyor';
  }

  @override
  String get runningOutShort => 'Tükeniyor';

  @override
  String get outOfStock => 'Stokta yok';

  @override
  String get tellAdmin => 'Yöneticiye bildirin';

  @override
  String get searchProduct => 'Ürün veya barkod';

  @override
  String get favorites => 'Favoriler';

  @override
  String get nothingFound => 'Hiçbir şey bulunamadı';

  @override
  String get inCheck => 'Fişte';

  @override
  String positions(int n) {
    return '$n kalem';
  }

  @override
  String get swipeToRemove => 'Kaldırmak için satırı sola kaydırın';

  @override
  String payAmount(String sum) {
    return '$sum som öde';
  }

  @override
  String get orderDiscount => 'Fiş indirimi';

  @override
  String get discountPercentHint => 'Yüzde, ör. 10';

  @override
  String get extraService => 'Ek hizmet';

  @override
  String get clearCheck => 'Fişi temizle';

  @override
  String get price => 'Fiyat';

  @override
  String weightOf(String name) {
    return 'Ağırlık: $name';
  }

  @override
  String get kg => 'kilogram, ör. 0,5';

  @override
  String get lineDiscount => 'Ürün indirimi';

  @override
  String get sumHint => 'Som cinsinden tutar';

  @override
  String get discount => 'İndirim';

  @override
  String barcodeNotFound(String code) {
    return '$code barkodu katalogda yok.';
  }

  @override
  String get cameraUnavailable =>
      'Kamera kullanılamıyor. Telefon ayarlarından kamera izni verin veya barkodu elle girin.';

  @override
  String get scanHint => 'Barkoda doğrultun — ürün kendiliğinden eklenir';

  @override
  String scanReceiveHint(int n) {
    return 'Tarandı: $n';
  }

  @override
  String get toCheck => 'Fişe';

  @override
  String get checkPrice => 'Fiyat sor';

  @override
  String get receiving => 'Mal kabul';

  @override
  String doneCount(int n) {
    return 'Tamam · $n';
  }

  @override
  String inStock(String qty, String unit) {
    return 'depoda $qty $unit';
  }

  @override
  String get scanContinuous => 'Onaysız art arda tara';

  @override
  String checkN(int n) {
    return 'Fiş · $n';
  }

  @override
  String get addToCheck => 'Fişe ekle';

  @override
  String get addedAutomatically => 'Fişe eklendi';

  @override
  String get profileTitle => 'Profil';

  @override
  String get discountInPercent => 'Yüzde';

  @override
  String get discountInSom => 'Tutar, som';

  @override
  String discountResult(String sum) {
    return 'İndirimli toplam: $sum som';
  }

  @override
  String get clothingMode => 'Satışta beden ve renk';

  @override
  String get clothingModeSub => 'Giyim ve ayakkabı mağazası için';

  @override
  String get chooseSize => 'Beden ve renk';

  @override
  String get colorLabel => 'Renk';

  @override
  String get sizeLabel => 'Beden';

  @override
  String toCheckSize(String size) {
    return 'Fişe · $size';
  }

  @override
  String sizeLowStock(String qty) {
    return 'Bu bedenden $qty adet kaldı. Yine de eklensin mi?';
  }

  @override
  String get rentals => 'Kiralama';

  @override
  String get rentalNew => 'Yeni kiralama';

  @override
  String get rentalActive => 'Dışarıda';

  @override
  String get rentalOverdue => 'Gecikmiş';

  @override
  String get rentalReturn => 'İadeyi al';

  @override
  String get rentalReturned => 'İade alındı.';

  @override
  String get rentalCondOk => 'Sağlam';

  @override
  String get rentalCondDamaged => 'Hasarlı';

  @override
  String get rentalPenalty => 'Depozitodan ceza';

  @override
  String get rentalClient => 'Müşteri';

  @override
  String get rentalItem => 'Ürün';

  @override
  String get rentalUntil => 'Bitiş';

  @override
  String get rentalPerDay => 'Günlük fiyat';

  @override
  String rentalDays(int n) {
    return '$n gün';
  }

  @override
  String get rentalDeposit => 'Nakit depozito';

  @override
  String get rentalDocument => 'Belge depozito';

  @override
  String get rentalDocumentHint => 'Pasaport ID…, ad';

  @override
  String get rentalCreate => 'Ver ve fişe';

  @override
  String rentalCreated(int n) {
    return '#$n kiralama oluşturuldu — tutar fişte.';
  }

  @override
  String rentalLine(int n, String days) {
    return 'Kiralama #$n · $days gün';
  }

  @override
  String get chooseClient => 'Müşteri seç';

  @override
  String get chooseItem => 'Ürün seçin';

  @override
  String get marginPercent => 'Kâr, %';

  @override
  String get marginSum => 'Kâr, som';

  @override
  String get kindProduct => 'Ürün';

  @override
  String get kindClothes => 'Giyim';

  @override
  String get kindService => 'Hizmet';

  @override
  String get sizesLabel => 'Bedenler';

  @override
  String get colorsLabel => 'Renkler';

  @override
  String get addColor => 'Renk ekle';

  @override
  String get colorName => 'Renk adı';

  @override
  String get colorSizeGrid => 'Renk × beden — kaç adet';

  @override
  String variantsSummary(int n, String qty) {
    return '$n varyant · $qty adet';
  }

  @override
  String variantsSaved(int n) {
    return 'Kaydedilen varyant: $n';
  }

  @override
  String get saveService => 'Hizmeti kaydet';

  @override
  String get findInternet => 'İnternette bul';

  @override
  String get internetFound => 'NurCRM tabanında bulundu';

  @override
  String get barcodeMatched => 'barkod eşleşti · kesin';

  @override
  String get takeLabel => 'Al';

  @override
  String get categoryLabel => 'Kategori';

  @override
  String get brandLabel => 'Marka';

  @override
  String get fillProduct => 'Ürünü doldur';

  @override
  String get searchInBrowser => 'Tarayıcıda ara';

  @override
  String get priceNotTaken =>
      'İnternetten fiyat alınmaz — kendinizinkini girin.';

  @override
  String get dayToday => 'Bugün';

  @override
  String get pricesTitle => 'Satış fiyatları';

  @override
  String pricesSub(int a, int b) {
    return 'alış değişti: $a · yeni: $b';
  }

  @override
  String get ruleLabel => 'Kural';

  @override
  String get roundTo => 'Yuvarla';

  @override
  String get applyToAll => 'Tüm satırlara';

  @override
  String costWas(String was, String now) {
    return 'alış $was → $now';
  }

  @override
  String get newItemShort => 'yeni';

  @override
  String get applyPrices => 'Fiyatları uygula';

  @override
  String postSummary(int a, String qty, int b, int n, String sum) {
    return 'Satır: $a · adet: $qty\nYeni ürün: $b\nDeğişen fiyat: $n\nAlış: $sum';
  }

  @override
  String get quotesTitle => 'Teklifler ve faturalar';

  @override
  String get quoteNew => 'Ticari teklif';

  @override
  String get invoiceNew => 'Fatura';

  @override
  String get quotesWaiting => 'Yanıt bekliyor';

  @override
  String get invoicesUnpaid => 'Ödenmedi';

  @override
  String get invoicesOverdue => 'Gecikmiş';

  @override
  String get filterAll => 'Tümü';

  @override
  String get filterQuotes => 'Teklifler';

  @override
  String get filterInvoices => 'Faturalar';

  @override
  String get stDraft => 'Taslak';

  @override
  String get stSent => 'Gönderildi';

  @override
  String get stAccepted => 'Kabul → fatura';

  @override
  String get stDeclined => 'Reddedildi';

  @override
  String get stIssued => 'Ödeme bekliyor';

  @override
  String get stPartial => 'Kısmen ödendi';

  @override
  String get stPaid => 'Ödendi';

  @override
  String validUntil(String date) {
    return '$date tarihine kadar geçerli';
  }

  @override
  String payUntil(String date) {
    return '$date tarihine kadar öde';
  }

  @override
  String get fromCart => 'Mevcut fişten';

  @override
  String get useWholesale => 'Toptan fiyatlar';

  @override
  String get innLabel => 'VKN';

  @override
  String get docSendPdf => 'PDF gönder';

  @override
  String get invoiceFromQuote => 'Tekliften fatura';

  @override
  String get takePayment => 'Ödeme al';

  @override
  String get sellFromDoc => 'Satışı yap';

  @override
  String get markDeclined => 'Müşteri reddetti';

  @override
  String get editDoc => 'Düzenle';

  @override
  String get deleteDoc => 'Belgeyi sil';

  @override
  String paidOf(String paid, String total) {
    return '$total içinden $paid ödendi';
  }

  @override
  String basedOnQuote(String number) {
    return '$number üzerinden';
  }

  @override
  String get quotesLocalNote =>
      'Teklifler ve faturalar PC\'deki sahip programı ve şirketin diğer telefonlarıyla ortaktır. Faturadan satış normal NurCRM fişidir.';

  @override
  String get addLine => 'Ürün ekle';

  @override
  String get docDiscount => 'İndirim, som';

  @override
  String get esfTitle => 'ÖKC ve e-fatura';

  @override
  String esfQueue(int n) {
    return 'Kuyrukta $n fiş — bağlantı gelince gider';
  }

  @override
  String get esfOnline => 'Kasa çevrimiçi, kuyruk boş';

  @override
  String get esfIssue => 'E-fatura düzenle';

  @override
  String get esfBuyerInn => 'Alıcı VKN';

  @override
  String get esfBuyerName => 'Alıcı';

  @override
  String get esfPayForm => 'Ödeme şekli';

  @override
  String get esfCash => 'Nakit';

  @override
  String get esfNonCash => 'Nakitsiz';

  @override
  String get esfContract => 'Sözleşme no ve tarih';

  @override
  String get esfSum => 'Tutar, som';

  @override
  String get esfDraftSaved => 'E-fatura taslağı kaydedildi';

  @override
  String get esfSendTax => 'Vergi dairesine gönder';

  @override
  String get esfDrafts => 'E-fatura taslakları';

  @override
  String get esfIncoming => 'Gelen e-faturalar';

  @override
  String get esfStub =>
      'Vergi dairesine gönderim ve gelen e-faturalar NurCRM sunucusu bağlandığında çalışacak. Şimdilik taslak hazırlayabilirsiniz.';

  @override
  String get smartCam => 'Akıllı kamera';

  @override
  String get byLook => 'Görünüşe göre';

  @override
  String get byLookHint =>
      'Barkodsuz ürünü çekin — YZ tanır ve katalogda bulur';

  @override
  String get recognizing => 'Tanınıyor…';

  @override
  String get recognizedNone => 'Tanınmadı — daha yakından ve ışıkta çekin';

  @override
  String get seenOnPhoto => 'Fotoğrafta';

  @override
  String get notInCatalog => 'katalogda yok';

  @override
  String get aiKeyNeeded =>
      'Akıllı kamera için YZ anahtarı (Gemini) gerekir — kasadaki Nur Danışman ile aynı. Buraya yapıştırabilirsiniz.';

  @override
  String get aiKeyLabel => 'Gemini anahtarı';

  @override
  String get smartShelf => 'Raf';

  @override
  String get smartInvoice => 'İrsaliye';

  @override
  String get smartLabels => 'Etiketler';

  @override
  String get smartHint => 'Telefonu düz tutun — kamera ürün ve etiket arar';

  @override
  String get takePhoto => 'Fotoğraf çek';

  @override
  String get morePhoto => 'Bir fotoğraf daha';

  @override
  String seenInBase(int n) {
    return 'Katalogda · $n';
  }

  @override
  String seenNew(int n) {
    return 'Yeni · $n';
  }

  @override
  String smartNext(int n) {
    return 'İleri — mal kabule · $n';
  }

  @override
  String get bulkImport => 'Toplu yükleme';

  @override
  String get bulkPickFile => 'Excel veya CSV dosyası seç';

  @override
  String get bulkPaste => 'Excel\'den kopyalananı yapıştır';

  @override
  String get bulkTemplate => 'Dosya şablonu';

  @override
  String get bulkHint =>
      'Sütunlar: Ad · Barkod · Satış fiyatı · Alış · Miktar · Birim · Kategori. İlk satır başlıklar. Aynı barkodlu ürün çoğaltılmaz: miktar eklenir, fiyatlar güncellenir.';

  @override
  String bulkSummary(int n, int a, int b) {
    return 'Satır: $n · yeni $a · mevcut $b';
  }

  @override
  String get bulkBad => 'atlandı: ad veya fiyat yok';

  @override
  String get bulkExists => 'mevcut — eklenecek';

  @override
  String bulkUpload(int n) {
    return '$n yükle';
  }

  @override
  String bulkDone(int n) {
    return 'Yüklendi: $n';
  }

  @override
  String get bulkNothing => 'Dosyada ürün satırı bulunamadı';

  @override
  String get notFoundTitle => 'Ürün katalogda yok';

  @override
  String notFoundAsk(String code) {
    return 'Barkod $code. Bu barkodla yeni ürün eklensin mi?';
  }

  @override
  String get addNewProduct => 'Ürün ekle';

  @override
  String get supplierLabel => 'Tedarikçi';

  @override
  String get supplierDiscount => 'Tedarikçi indirimi, %';

  @override
  String costWithDiscount(String sum) {
    return 'İndirimli alış: $sum';
  }

  @override
  String get supplierReceiptNote =>
      'Miktar tedarikçiden giriş olarak gelir — NurCRM kimden ve kaça alındığını gösterir.';

  @override
  String get retailPrice => 'Perakende fiyat';

  @override
  String get altBarcodesLabel => 'Ek barkodlar';

  @override
  String get altBarcodesHint =>
      'Aynı ürünün veya paketin başka barkodu: kolide kaç adet olduğunu yazın — koli taranınca hepsi eklenir.';

  @override
  String get altBarcodeAdd => 'Barkod ekle';

  @override
  String get packQty => 'Adet';

  @override
  String get packName => 'Paket';

  @override
  String get photosLabel => 'Ürün fotoğrafları';

  @override
  String get photoCamera => 'Kamera';

  @override
  String get photoGallery => 'Galeri';

  @override
  String get photoInternet => 'İnternetten';

  @override
  String get photosSearching => 'Fotoğraf aranıyor…';

  @override
  String get photoFirstMain => 'İlk fotoğraf ana fotoğraftır';

  @override
  String get descriptionLabel => 'Açıklama — site ve bot için';

  @override
  String get descriptionFind => 'İnternette açıklama bul';

  @override
  String get descriptionWriting => 'Açıklama yazılıyor…';

  @override
  String get lowStockPull => '↑ Yukarı çekin — tükenenler';

  @override
  String lowStockTitle(int n) {
    return 'Tükeniyor · $n';
  }

  @override
  String get lowStockEmpty => 'Her şey stokta';

  @override
  String get summaryTitle => 'Özet';

  @override
  String get periodToday => 'Bugün';

  @override
  String get periodWeek => 'Hafta';

  @override
  String get periodMonth => 'Ay';

  @override
  String get kpiRevenue => 'Ciro';

  @override
  String get kpiChecks => 'Fiş';

  @override
  String get kpiAvg => 'Ortalama fiş';

  @override
  String get kpiProfit => 'Kâr';

  @override
  String get revenueByDay => 'Günlere göre ciro';

  @override
  String get paymentMethods => 'Ödeme yöntemleri';

  @override
  String get chartBestDay => 'En iyi gün';

  @override
  String get chartWorstDay => 'En zayıf gün';

  @override
  String get topProducts => 'En çok satanlar';

  @override
  String get noSalesPeriod => 'Bu dönemde satış yok';

  @override
  String get abcTitle => 'ABC analizi';

  @override
  String get abcByRevenue => 'Ciroya göre';

  @override
  String get abcByProfit => 'Kâra göre';

  @override
  String get abcByQty => 'Adede göre';

  @override
  String get abcA => 'Mağazayı besler';

  @override
  String get abcB => 'Orta';

  @override
  String get abcC => 'Kuyruk';

  @override
  String abcGroupNote(int n, String share) {
    return '$n kalem · %$share';
  }

  @override
  String get paretoTitle => 'Pareto grafiği';

  @override
  String get paretoHint =>
      'Çubuklar — ürünün payı, çizgi — kümülatif pay. %80 işaretinin solundakiler A grubu.';

  @override
  String get advisorTitle => 'Nur Danışman';

  @override
  String get advisorOnline => 'Mağazanızın verilerine göre yanıtlar';

  @override
  String get advisorAsk => 'Mağazanız hakkında sorun…';

  @override
  String get advisorThinking => 'Danışman düşünüyor…';

  @override
  String get advisorQ1 => 'Dün ne kadar sattık?';

  @override
  String get advisorQ2 => 'Kim borçlu?';

  @override
  String get advisorQ3 => 'Ne sipariş etmeliyim?';

  @override
  String get advisorQ4 => 'Hafta nasıl geçti?';

  @override
  String get advisorNew => 'Yeni sohbet';

  @override
  String get advisorNoKey =>
      'YZ anahtarı yok. Bu telefonda “Yapay zekâ ayarları” → “Gemini anahtarları” bölümünden ekleyin (veya sahip programında: Nur Danışman → ⚙ → YZ modelleri ve anahtarlar)';

  @override
  String get advisorStageData => 'Mağaza verileri toplanıyor…';

  @override
  String get advisorStageAsk => 'YZ\'ye soruluyor…';

  @override
  String advisorError(String error) {
    return 'Danışman yanıt vermedi: $error';
  }

  @override
  String get callTitle => 'Sesli görüşme';

  @override
  String get callConnecting => 'Bağlanıyor…';

  @override
  String get callPreparing => 'Mağaza verileri hazırlanıyor…';

  @override
  String get callListening => 'Dinliyorum…';

  @override
  String get callThinking => 'Düşünüyorum…';

  @override
  String get callSpeaking => 'Konuşuyorum… (kesmek için dokunun)';

  @override
  String get callEnded => 'Görüşme bitti';

  @override
  String get callEnd => 'Bitir';

  @override
  String get callMicOff => 'Mikrofon kapalı';

  @override
  String get callMicOn => 'Mikrofon açık';

  @override
  String get callSpeakerOn => 'Hoparlör';

  @override
  String get callSpeakerOff => 'Ahize';

  @override
  String callCost(int n) {
    return 'Görüşme en fazla $n dk sürer ve YZ anahtarının kotasını sohbetten daha hızlı harcar.';
  }

  @override
  String get callLimitSoon => 'Görüşme bir dakika içinde bitecek';

  @override
  String callEndedLimit(int n) {
    return 'Görüşme bitti: $n dk geçti. Tekrar arayabilirsiniz.';
  }

  @override
  String get callEndedFocus =>
      'Görüşme kesildi: gelen arama veya uygulama küçültüldü.';

  @override
  String callFailed(String error) {
    return 'Görüşme başarısız: $error';
  }

  @override
  String get callNoMic =>
      'Mikrofon erişimi yok. Telefon ayarlarında NurCRM için mikrofona izin verin.';

  @override
  String get callOpenSettings => 'Ayarları aç';

  @override
  String get callUnsupported => 'Sesli görüşme Android telefonda çalışır.';

  @override
  String get callTableReady => 'Rakamlı tablo görüşmeden sonra sohbette olacak';

  @override
  String get callClose => 'Kapat';

  @override
  String get callYou => 'Siz';

  @override
  String checkTab(int n) {
    return 'Fiş · $n';
  }

  @override
  String get deleteProduct => 'Ürünü sil';

  @override
  String deleteProductAsk(String name) {
    return '«$name» silinsin mi? Satışları ve raporları kalır.';
  }

  @override
  String get productDeleted => 'Ürün silindi';

  @override
  String smartUpload(int n) {
    return '$n ürünü depoya yükle';
  }

  @override
  String get smartToReceive => 'Tedarikçiyle mal kabule';

  @override
  String smartShots(int n) {
    return 'Çekim: $n';
  }

  @override
  String get smartPriceRule => 'Yenilerin fiyatı: alış +%30, 5\'e yuvarlı';

  @override
  String smartUploaded(int n) {
    return 'Depoya yüklendi: $n';
  }

  @override
  String get sellingPrice => 'Satış fiyatı';

  @override
  String get photoLabel => 'Fotoğraf';

  @override
  String get shiftDetails => 'Vardiya raporu';

  @override
  String get shOpened => 'Açıldı';

  @override
  String get shClosed => 'Kapandı';

  @override
  String get shOpeningCash => 'Açılış nakit';

  @override
  String get shNonCash => 'Nakitsiz';

  @override
  String get shDebt => 'Veresiye';

  @override
  String get shReturns => 'İadeler';

  @override
  String get shIncome => 'Diğer gelir';

  @override
  String get shExpected => 'Kasada olması gereken';

  @override
  String get shCounted => 'Sayılan';

  @override
  String get shDifference => 'Fark';

  @override
  String orderReadyNotify(String name, String num, String sum) {
    return 'Merhaba $name! №$num siparişiniz teslime hazır. Ödenecek $sum som. Sizi bekliyoruz!';
  }

  @override
  String get customSize => 'Özel beden';

  @override
  String get pickSupplier => 'Tedarikçi seç';

  @override
  String get addProductsHint => 'Ürünü bulun ve eklemek için dokunun';

  @override
  String get removeAction => 'Kaldır';

  @override
  String get esfExportCsv => 'Excel\'e aktar (CSV)';

  @override
  String get esfExportAll => 'Tüm taslaklar Excel\'e (CSV)';

  @override
  String get esfTaxSoon =>
      'Vergi dairesine gönderim, NurCRM sunucusu ESF\'yi bağladığında çalışacak. Şimdilik Excel\'e aktarıp vergi sitesine yükleyin.';

  @override
  String get dateLabel => 'Tarih';

  @override
  String get supplierNoLow => 'Bu tedarikçinin azalan ürünü yok';

  @override
  String get supplierLowAdd => 'Tedarikçinin azalan ürünlerini ekle';

  @override
  String get inStockOnly => 'Stokta';

  @override
  String get allCategories => 'Tüm kategoriler';

  @override
  String get catalogPick => 'Katalogdan';

  @override
  String get themeAuto => 'Saate göre';

  @override
  String get darkFrom => 'Koyu başlangıç';

  @override
  String get darkTo => 'bitiş';

  @override
  String get leaveAsk => 'Çıkmak istediğinize emin misiniz?';

  @override
  String get leaveAskSub => 'Kaydedilmemiş değişiklikler kaybolacak.';

  @override
  String get leaveYes => 'Evet, çık';

  @override
  String get leaveNo => 'Hayır, yanlışlıkla bastım';

  @override
  String get aiSettings => 'Yapay zekâ ayarları';

  @override
  String get aiSettingsHint =>
      'Nur Danışman Gemini ile yanıtlar. Gemini\'nin ücretsiz limiti biterse Groq, ardından OpenRouter. Anahtarlar ücretsizdir; NurCRM\'de saklanır.';

  @override
  String get aiConnected => 'bağlı';

  @override
  String get aiNoKeyShort => 'anahtar yok';

  @override
  String get aiGetKey => 'Anahtar al';

  @override
  String get aiTest => 'Test et';

  @override
  String get aiTestOk => 'Çalışıyor ✓';

  @override
  String get aiKeysSaved => 'Anahtarlar kaydedildi';

  @override
  String get aiPasteKey => 'Yeni anahtarı yapıştırın';

  @override
  String get aiRemoveKey => 'Anahtarı kaldır';

  @override
  String get payQrTitle => 'Ödeme QR';

  @override
  String get payQrHint =>
      'Bankalarınızın QR kodlarını ekleyin. Müşteri fiş tutarlı QR\'ı tarayıp öder. Hangi kasiyerin hangi QR\'ı göreceğini seçin — en fazla 5 banka.';

  @override
  String get payQrAdd => 'QR ekle';

  @override
  String get payQrBank => 'Banka';

  @override
  String get payQrCode => 'Banka QR';

  @override
  String get payQrScan => 'Tara';

  @override
  String get payQrGallery => 'Galeriden (ekran görüntüsü)';

  @override
  String get payQrPaste => 'Bağlantıyı yapıştır';

  @override
  String get payQrDynamic => 'Fiş tutarı QR\'da';

  @override
  String get payQrDynamicSub =>
      'Müşteri tutarı yazmaz (ELQR). Banka kabul etmezse kapatın.';

  @override
  String get payQrStaticOnly => 'Bu QR ELQR değil — tutarsız gösterilir';

  @override
  String get payQrCashiers => 'Kime göster';

  @override
  String get payQrAllCashiers => 'Tüm kasiyerler';

  @override
  String get payQrNotRecognized => 'QR tanınmadı';

  @override
  String get payQrShowCustomer =>
      'Müşteriye gösterin. Ödemeden sonra Öde\'ye basın.';

  @override
  String get payQrNone =>
      'Ödeme QR\'ı yok — sahibi Yönetim → Ödeme QR\'dan ekler.';

  @override
  String get payQrNoneOwner => 'Henüz QR yok. QR ekle\'ye dokunun.';

  @override
  String get payQrSaved => 'QR kaydedildi';

  @override
  String get payQrDelete => 'QR sil';

  @override
  String get grpAi => 'Yapay zekâ ve analiz';

  @override
  String get grpStock => 'Ürünler ve depo';

  @override
  String get grpMoney => 'Satış ve para';

  @override
  String get grpClients => 'Müşteriler ve belgeler';

  @override
  String get grpTeam => 'Ekip';

  @override
  String get findSection => 'Bölüm bul';

  @override
  String get liveAuto => 'Otomatik';

  @override
  String get liveHintSale => 'Ürüne doğrultun ve «Tara»ya basın';

  @override
  String get liveHintShelf => 'Rafa doğrultun';

  @override
  String get liveHintInvoice => 'Faturanın tamamını çerçeveye alın';

  @override
  String get liveHintLabels => 'Etiketlere doğrultun';

  @override
  String get auditTitle => 'Denetim günlüğü';

  @override
  String get auditSub => 'Bu telefondaki tüm işlemler';

  @override
  String get auditSearch => 'Personel, ürün, fiş no';

  @override
  String get auditKind => 'İşlem';

  @override
  String get auditWhat => 'Ne yapıldı';

  @override
  String get auditSale => 'Satış';

  @override
  String get auditCart => 'Fişe';

  @override
  String get auditReturn => 'İade';

  @override
  String get auditPrice => 'Fiyat ve stok';

  @override
  String get auditProduct => 'Ürünler';

  @override
  String get auditSettings => 'Ayarlar';

  @override
  String get auditLogin => 'Giriş/çıkış';

  @override
  String get auditOpen => 'Ekran açtı';

  @override
  String get teachCamera => 'Akıllı kamerayı öğret: 3–5 fotoğraf + barkod';

  @override
  String get teachRight => '3\'te 1 · sağdan';

  @override
  String get teachLeft => '3\'te 2 · soldan';

  @override
  String get teachTop => '3\'te 3 · üstten';

  @override
  String get teachHint => 'Ürün tamamen çerçevede';

  @override
  String get teachDone => 'Kamera öğrendi';

  @override
  String teachShots(int n) {
    return 'Akıllı kamera için: $n fotoğraf';
  }

  @override
  String get scanShoot => 'Tara';

  @override
  String get scanBusy => 'Taranıyor…';

  @override
  String get scanNext => 'Sonraki ürün — yine «Tara»';

  @override
  String get scanChecking => 'Öğretilen ürünlerle karşılaştırılıyor…';

  @override
  String scanTook(String sec) {
    return '$sec sn';
  }

  @override
  String teachPhotoOf(int a, int b) {
    return 'Fotoğraf $a/$b';
  }

  @override
  String get teachAngleRight => 'sağdan';

  @override
  String get teachAngleLeft => 'soldan';

  @override
  String get teachAngleTop => 'üstten';

  @override
  String get teachAngleFront => 'önden etiket';

  @override
  String get teachAngleBack => 'arkadan';

  @override
  String get teachCanFinish => '«Tamam»a basın veya bir açı daha çekin';

  @override
  String get teachRetake => 'Yeniden çek';

  @override
  String get weighAim =>
      'Ürünü teraziye koyun, ekrana doğrultun ve «Tara»ya basın';

  @override
  String get weighAimDisplay =>
      'Terazi ekranı görünmüyor — ağırlık penceresine doğrultun, feneri kapatın ve «Tara»ya basın';

  @override
  String get aiErrNoNet =>
      'İnternet yok — bağlantıyı kontrol edip yine «Tara»ya basın';

  @override
  String get aiErrSlow =>
      'Yapay zekâ zamanında cevap vermedi (yavaş bağlantı) — tekrar deneyin';

  @override
  String get aiErrLimit =>
      'Ücretsiz yapay zekâ limiti doldu — bir dakika sonra deneyin';

  @override
  String get aiErrBusy => 'Yapay zekâ şu an yoğun — bir dakika sonra deneyin';

  @override
  String get aiErrOther => 'Yapay zekâ fotoğrafı tanıyamadı';

  @override
  String addAgain(String name) {
    return '«$name» zaten fişte. Bir tane daha eklensin mi?';
  }

  @override
  String get yesAdd => 'Ekle';

  @override
  String get shelfAddAsk =>
      'Raf fotoğrafı raftaki mevcut ürünleri gösterir. Bu miktarlar teslimat olarak stoka eklensin mi?';

  @override
  String isItProduct(String name) {
    return 'Bu «$name» mi?';
  }

  @override
  String notFoundOffline(String code) {
    return '$code kodu telefonda yok, sunucu cevap vermiyor. Bağlantıyı kontrol edin — ürün PC\'de zaten olabilir, ikincisini oluşturmayın.';
  }

  @override
  String get scaleLabelsTitle => 'Terazi etiketleri';

  @override
  String get scaleLabelsHint =>
      'Terazi etiketi barkodu bir önekle (20–29) başlar. Hangi öneklerin TUTAR, hangilerinin AĞIRLIK taşıdığını belirtin. Şirketin tüm telefonları için.';

  @override
  String get scaleAmountPrefixes => '«Tutar» önekleri';

  @override
  String get scaleWeightPrefixes => '«Ağırlık» önekleri';

  @override
  String get cameraShotFailed =>
      'Kamera fotoğraf çekemedi — yine «Tara»ya basın';

  @override
  String get saved => 'Kaydedildi';

  @override
  String get exactMatch => 'kesin';

  @override
  String get noAccess => 'Erişim yok';

  @override
  String get noAccessHint =>
      'Bu bölüm veya işlem hesabınıza kapalı. Sahibi açabilir: NurCRM → Çalışanlar → erişim.';

  @override
  String get clientOptional => 'Müşteri — bonus ve alışveriş geçmişi için';

  @override
  String get bonusRedeem => 'Bonusla öde';

  @override
  String get bonusNone => 'Kullanma';

  @override
  String bonusAll(String sum) {
    return 'Maksimum · $sum';
  }

  @override
  String bonusEarn(String sum) {
    return 'Kazanılacak bonus: $sum';
  }

  @override
  String bonusPaid(String sum) {
    return 'Bonusla: −$sum som';
  }

  @override
  String get removeClient => 'Müşteriyi kaldır';

  @override
  String get discountRemove => 'İndirimi kaldır';

  @override
  String get addedToCheck => 'Fişe eklendi';

  @override
  String get payment => 'Ödeme';

  @override
  String toPayPositions(int n) {
    return 'Ödenecek · $n kalem';
  }

  @override
  String get payMethod => 'Ödeme yöntemi';

  @override
  String get cash => 'Nakit';

  @override
  String get card => 'Kart';

  @override
  String get debt => 'Veresiye';

  @override
  String get mixed => 'Karma';

  @override
  String get client => 'Müşteri';

  @override
  String get received => 'Alınan';

  @override
  String get receivedNowDebt => 'Şimdi alınan (0 — tamamı borç)';

  @override
  String get exact => 'Tam tutar';

  @override
  String get change => 'Para üstü';

  @override
  String notEnough(String sum) {
    return '$sum som eksik';
  }

  @override
  String get receiptToCustomer => 'Müşteriye fiş';

  @override
  String get notNeeded => 'Gerekmez';

  @override
  String get doPay => 'Ödemeyi tamamla';

  @override
  String get check => 'Fiş';

  @override
  String get total => 'Toplam';

  @override
  String get paidOk => 'Ödeme tamamlandı';

  @override
  String get savedOffline => 'Fiş telefonda kaydedildi';

  @override
  String get savedOfflineHint =>
      'Fiş telefonda saklandı. Bağlantı gelince sunucuya gönderilir: uygulama açıksa hemen, arka planda yaklaşık 15 dakika içinde veya bir sonraki açılışta. İkinci kez işlenmez.';

  @override
  String get receiptQr => 'QR kod';

  @override
  String get showQr => 'Müşteriye QR göster';

  @override
  String get qrPointCamera => 'Müşteri telefon kamerasını tutar';

  @override
  String get qrDownloadHint =>
      'Müşteri fişi tarayıcıda düzgün bir sayfa olarak görür: PDF veya resim olarak kaydedebilir';

  @override
  String get qrTextHint =>
      'Fiş bağlantısı henüz hazır değil. Bağlantıyı kontrol edip «Tekrar dene»ye basın veya aşağıdaki düğmeyle PDF gönderin.';

  @override
  String get qrOfflineHint =>
      'Bu fiş henüz sunucuya gönderilmedi. QR kod eşitlemeden sonra görünür: bağlantı gelince fişi «Fişler» bölümünden açın.';

  @override
  String get openReceiptLink => 'Fişi aç';

  @override
  String get shareReceiptLink => 'Bağlantıyı paylaş';

  @override
  String shareReceiptText(String number) {
    return 'Fişiniz No. $number';
  }

  @override
  String get cashInOut => 'Para girişi / çıkışı';

  @override
  String get cashIn => 'Para girişi';

  @override
  String get cashOut => 'Para çıkışı';

  @override
  String get amount => 'Tutar';

  @override
  String get reason => 'Neden';

  @override
  String get reasonChange => 'Bozuk para';

  @override
  String get reasonCollection => 'Tahsilat';

  @override
  String get reasonExpense => 'Giderler';

  @override
  String get reasonOther => 'Diğer';

  @override
  String get cashOpDone => 'Vardiyaya kaydedildi';

  @override
  String get debts => 'Müşteri borçları';

  @override
  String get debtorsTotal => 'Toplam borç';

  @override
  String get payDebt => 'Borç ödemesi al';

  @override
  String get payDebtDone => 'Borç ödemesi kaydedildi';

  @override
  String get noDebts => 'Borçlu yok';

  @override
  String get heldChecks => 'Bekleyen fişler';

  @override
  String get holdCheck => 'Fişi beklet';

  @override
  String get holdNote => 'Kimin için veya not';

  @override
  String get heldEmpty => 'Bekleyen fiş yok';

  @override
  String get restoreCheck => 'Geri yükle';

  @override
  String get delete => 'Sil';

  @override
  String get checkBusy => 'Fişte ürün var — önce bekletin veya ödeyin';

  @override
  String get returnTitle => 'Fişten iade';

  @override
  String get returnAll => 'Tüm fişi iade et';

  @override
  String get returnSelected => 'Seçileni iade et';

  @override
  String get returnDone => 'İade tamamlandı';

  @override
  String get returnToCustomer => 'Müşteriye iade';

  @override
  String get showReceipt => 'Fişi görüntüle';

  @override
  String get sendPdf => 'PDF gönder';

  @override
  String get sendReceipt => 'Fişi gönder';

  @override
  String get newClient => 'Yeni müşteri';

  @override
  String get clientName => 'Ad';

  @override
  String get phone => 'Telefon';

  @override
  String get clientSearch => 'Ad veya telefon';

  @override
  String get myChecks => 'Fişlerim';

  @override
  String get thisShift => 'Bu vardiya';

  @override
  String unsentN(int n) {
    return 'Gönderilmemiş · $n';
  }

  @override
  String get checkSearch => 'Fiş numarası veya ürün';

  @override
  String get noChecks => 'Henüz fiş yok';

  @override
  String get checkNotSent => 'Fiş gönderilmedi';

  @override
  String get notAccepted => 'kabul edilmedi';

  @override
  String get waitsForNetwork => 'bağlantı bekliyor';

  @override
  String get returned => 'iade';

  @override
  String get offlineCheckHint =>
      'Fiş kaydedildi ve gönderilmeyi bekliyor: bağlantı gelince gider (uygulama açıksa hemen, kapalıysa arka planda veya bir sonraki açılışta)';

  @override
  String get sendToCustomer => 'Müşteriye gönder';

  @override
  String get sendAgain => 'Tekrar gönder';

  @override
  String get returnByAdmin => 'İade — yönetici izniyle';

  @override
  String get receiveByScanner => 'Tarayıcıyla mal kabul';

  @override
  String get audit => 'Sayım';

  @override
  String get findProduct => 'Ürün bul';

  @override
  String get pricesByAdmin => 'Fiyatları ve yeni ürünleri yönetici değiştirir';

  @override
  String get receiveNoSupplier => 'Tedarikçisiz ve fiyatsız';

  @override
  String get scanProduct => 'Ürünü tara';

  @override
  String get eachScanPlusOne => 'Her tarama — +1 adet';

  @override
  String get accepted => 'Kabul edildi';

  @override
  String goodsPieces(int n, String qty) {
    return '$n ürün · $qty adet';
  }

  @override
  String wasPieces(String qty) {
    return 'önce $qty';
  }

  @override
  String get unknownBarcode => 'Bilinmeyen barkod';

  @override
  String unknownBarcodeHint(String code) {
    return '$code · kataloğunuzda (sunucuda kontrol edildi) ve NurCRM rehberinde yok. Ürünü ekleyin — kod hiçbir yere gönderilmez';
  }

  @override
  String get postpone => 'Ertele';

  @override
  String postPieces(String qty) {
    return 'Kaydet · $qty adet';
  }

  @override
  String get receivedOk => 'Mal kabul kaydedildi.';

  @override
  String get receivedQueued =>
      'Mal kabul kaydedildi — bağlantı gelince gönderilecek.';

  @override
  String get allStock => 'Tüm depo';

  @override
  String get chooseWhatToCount => 'Neyi sayacağız';

  @override
  String checkedOf(int a, int b) {
    return '$b üründen $a kontrol edildi';
  }

  @override
  String get notChecked => 'Kontrol edilmedi';

  @override
  String get differences => 'Farklar';

  @override
  String byProgram(String qty, String unit) {
    return 'sistemde $qty $unit';
  }

  @override
  String get matches => 'eşleşti';

  @override
  String shortBy(String qty) {
    return '$qty eksik';
  }

  @override
  String extraBy(String qty) {
    return 'fazla $qty';
  }

  @override
  String get auditAdminApplies => 'Stoku yönetici kontrolden sonra günceller';

  @override
  String get sendToAdmin => 'Yöneticiye gönder';

  @override
  String get auditSent => 'Sayım yöneticiye gönderildi.';

  @override
  String get auditQueued => 'Sayım kaydedildi — bağlantı gelince gönderilecek.';

  @override
  String sinceChecks(String time, int n) {
    return '$time itibarıyla · $n fiş';
  }

  @override
  String get revenue => 'Ciro';

  @override
  String get shouldBeInDrawer => 'Kasada olması gereken';

  @override
  String get recountCash => 'Nakdi sayın';

  @override
  String get howMuchInDrawer => 'Kasada ne kadar nakit var';

  @override
  String cashDiff(String sum) {
    return 'Sistemle fark: $sum som';
  }

  @override
  String get cashDiffHint => 'Tutar tutmazsa yönetici farkı raporda görür';

  @override
  String closeShiftPending(int n) {
    return 'Önce $n fiş sunucuya gönderilmeli — bağlantı gerekli.';
  }

  @override
  String get shiftClosedOk => 'Vardiya kapatıldı';

  @override
  String get receiptPrinter => 'Fiş yazıcısı';

  @override
  String get prnSub => 'Bluetooth, Wi-Fi/LAN veya USB · 58/80 mm';

  @override
  String get prnNotSet => 'Ayarlanmadı';

  @override
  String get prnConnection => 'Bağlantı';

  @override
  String get prnOff => 'Yok';

  @override
  String get prnNetwork => 'Ağ (Wi-Fi/LAN)';

  @override
  String get prnUsb => 'USB (OTG)';

  @override
  String get prnSearch => 'Yazıcı bul';

  @override
  String get prnSearching => 'Aranıyor…';

  @override
  String get prnNothingFound =>
      'Hiçbir şey bulunamadı. Yazıcı açık ve yakında mı?';

  @override
  String get prnPairHint =>
      'Yazıcı listede yok mu? Açın ve «Bul»a dokunun — ya da telefonun Bluetooth ayarlarında eşleştirin (PIN genelde 0000 veya 1234).';

  @override
  String get prnUsbHint =>
      'Yazıcıyı OTG kablosuyla bağlayıp açın. Android izin isteyecek — «İzin ver»e dokunun.';

  @override
  String get prnBtSettings => 'Bluetooth ayarları';

  @override
  String get prnPaired => 'eşleşmiş';

  @override
  String get prnNotPaired => 'yakında, eşleşmemiş';

  @override
  String get prnIp => 'Yazıcı IP adresi';

  @override
  String get prnPort => 'Port';

  @override
  String get prnPaper => 'Kağıt genişliği';

  @override
  String prnPaperMm(int a, int b) {
    return '$a mm · $b karakter';
  }

  @override
  String get prnCodepage => 'Kiril kodlaması';

  @override
  String get prnCodeTable => 'ESC t tablosu';

  @override
  String get prnCodepageHint =>
      'Kiril harfleri yerine çince karakter veya «?» — kodlamayı ya da tablo numarasını değiştirin (CP866 — 17, bazen 6 veya 7; CP1251 — 46, bazen 73) ve tekrar deneyin.';

  @override
  String get prnAuto => 'Ödemeden hemen sonra fişi yazdır';

  @override
  String get prnTest => 'Test baskısı';

  @override
  String get prnTestSent => 'Test sayfası yazıcıya gönderildi';

  @override
  String get prnTestHint =>
      'Test sayfasına bakın: rakam satırı tüm genişliği doldurmalı, kiril harfleri okunmalı.';

  @override
  String get prnPrint => 'Fişi yazdır';

  @override
  String get prnSent => 'Fiş yazıcıya gönderildi';

  @override
  String get prnErrNotConfigured =>
      'Yazıcı ayarlanmadı: Profil → Fiş yazıcısı.';

  @override
  String get prnErrUnsupported => 'Bu yazdırma yöntemi bu cihazda yok.';

  @override
  String get prnErrBtOff => 'Bluetooth kapalı — açıp tekrar deneyin.';

  @override
  String get prnErrPermission =>
      '«Yakındaki cihazlar» (Bluetooth) izni yok. Android penceresinde veya uygulama ayarlarında izin verin.';

  @override
  String get prnErrNotFound =>
      'Yazıcı bulunamadı — açık olduğunu kontrol edip yeniden seçin.';

  @override
  String get prnErrBleOnly =>
      'Bu yazıcı yalnızca BLE ile çalışıyor — klasik Bluetooth (SPP) yazıcı gerekli.';

  @override
  String get prnErrTimeout =>
      'Yazıcı yanıt vermiyor. Açık, yakında ve kağıt var mı? Tekrar deneyin.';

  @override
  String get prnErrRefused =>
      'Ağ yazıcısı işi reddediyor — IP adresini ve portu kontrol edin (genelde 9100).';

  @override
  String get prnErrUsbDenied =>
      'USB yazıcıya erişim yok — Android penceresinde «İzin ver»e dokunun.';

  @override
  String get prnErrUsbNotFound =>
      'USB yazıcı bulunamadı — OTG kablosunu ve yazıcının gücünü kontrol edin.';

  @override
  String prnErrIo(String text) {
    return 'Yazdırma hatası: $text';
  }

  @override
  String get kgUnit => 'kg';

  @override
  String get weighShort => 'Terazi';

  @override
  String get weighTitle => 'Tartılı ürün';

  @override
  String get weighHint =>
      'Ürünü teraziye koyun. Kamerayı ürün ve terazi ekranı görünecek şekilde tutun.';

  @override
  String get weighReading => 'Ürün tanınıyor ve terazi okunuyor…';

  @override
  String get weighWaiting => 'Ağırlığın sabitlenmesi bekleniyor…';

  @override
  String get weighZero => 'Terazide 0 — ürünü koyun.';

  @override
  String get weighNoDisplay =>
      'Terazi ekranı görünmüyor — kamerayı ağırlık rakamlarına tutun.';

  @override
  String get weighNoAi =>
      'Akıllı kamera kullanılamıyor (bağlantı veya YZ anahtarı yok) — ürünü seçip ağırlığı elle girin.';

  @override
  String get weighConfirm => 'Ürünü ve ağırlığı kontrol edin';

  @override
  String weighRead(String name, String kg) {
    return 'Kamera okudu: $name · $kg kg';
  }

  @override
  String weighLine(String name, String kg, String price, String sum) {
    return '$name $kg kg × $price = $sum som';
  }

  @override
  String weighTooHeavy(String kg) {
    return 'Ağırlık $kg kg — 50 kg\'dan fazla. Yine de eklensin mi?';
  }

  @override
  String get weighNotStable => 'Ağırlık sabitlenmedi — değeri kontrol edin.';

  @override
  String get weighEditKg => 'Ağırlığı değiştir';

  @override
  String get weighOther => 'Başka ürün — listeden seç';

  @override
  String get linkWithKassa => 'Kasa ile bağlantı';

  @override
  String get linkWithKassaSub =>
      'Mağaza Wi-Fi\'ı üzerinden — bir sonraki güncellemede';

  @override
  String get language => 'Dil';

  @override
  String get darkTheme => 'Koyu tema';

  @override
  String get offlineMode => 'İnternetsiz çalışma';

  @override
  String waitingToSend(int n) {
    return 'Gönderilmeyi bekleyen: $n';
  }

  @override
  String get logout => 'Çıkış yap';

  @override
  String logoutPending(int n) {
    return 'Telefonda $n gönderilmemiş kayıt var. Çıkıştan sonra kalır ve bu hesabın bir sonraki girişinde gönderilir. Çıkılsın mı?';
  }

  @override
  String get sync => 'Senkronizasyon';

  @override
  String catalogUpdated(String time) {
    return 'Katalog güncellendi $time';
  }

  @override
  String get nothingToSend => 'Her şey gönderildi';

  @override
  String get sent => 'gönderildi';

  @override
  String get sendNow => 'Şimdi gönder';

  @override
  String get kindSale => 'Satış';

  @override
  String get payInProgressScan =>
      'Ödeme sürüyor — yanıtı bekleyin, sonra ürünü tarayın';

  @override
  String updMobileWarn(String mb) {
    return 'Dosya yaklaşık $mb MB, Wi‑Fi\'de değilsiniz — indirilsin mi?';
  }

  @override
  String get returnedPartly => 'Kısmen iade edildi';

  @override
  String returnNetTotal(String sum) {
    return 'İadelerden sonra fiş toplamı: $sum som';
  }

  @override
  String get prevSaleMayPass =>
      'Önceki ödeme tamamlanmadı — o fiş geçmiş olabilir. Yeniden ödemeden önce «Fişler» bölümünü kontrol edin.';

  @override
  String get pdHasHistory =>
      'Ürün silinemez — belgeleri var (satışlar, girişler). Arşive gönderilsin mi? Satıştan kalkar, geçmişi kalır.';

  @override
  String get pdToArchive => 'Arşive';

  @override
  String get pdArchived => 'Ürün arşive gönderildi';

  @override
  String pricesPartlyUnchecked(int n) {
    return '$n ürünün fiyatı sunucuyla karşılaştırılamadı — güncel olmayabilir.';
  }

  @override
  String get kindBonus => 'Müşteri bonusları';

  @override
  String get bonusQueued =>
      'Müşterinin bonusları hemen kaydedilemedi — bağlantı gelince otomatik gönderilecek';

  @override
  String payReceivedHuge(String change) {
    return 'Para üstü $change som — doğru mu? «Alınan» alanındaki tutarı kontrol edin.';
  }

  @override
  String get apiSaleTooOld =>
      'Fiş 7 günden eski: sunucu onu sahibin onayı olmadan kabul etmez. Fişi kaldırmayın, sahibine bildirin.';

  @override
  String staleSalesBanner(int n) {
    return 'Kuyrukta 5 günden eski fişler: $n. 7 günden sonra sunucu bunları sahibin onayı olmadan kabul etmez — telefonu en kısa sürede ağa bağlayın.';
  }

  @override
  String get admin => 'Yönetim';

  @override
  String get adminSub => 'Fiyatlar, vardiyalar, siparişler, müşteriler';

  @override
  String get revenueToday => 'Bugünkü ciro';

  @override
  String get checksToday => 'Bugünkü fişler';

  @override
  String get clientsOwe => 'Müşteri borcu';

  @override
  String get productPrice => 'Ürün — fiyat ve stok';

  @override
  String get shifts => 'Vardiyalar ve rapor';

  @override
  String get siteOrders => 'Site siparişleri';

  @override
  String get clientsBonuses => 'Müşteriler ve bonuslar';

  @override
  String get supplierOrder => 'Tedarikçi siparişi';

  @override
  String get deletedFromCheck => 'Fişten silinenler';

  @override
  String get nameOrBarcode => 'Ad veya barkod';

  @override
  String get salePrice => 'Satış fiyatı';

  @override
  String get purchasePrice => 'Alış fiyatı';

  @override
  String get wholesalePrice => 'Toptan fiyat';

  @override
  String get onStockLabel => 'Stokta';

  @override
  String get priceSaved => 'Fiyat kaydedildi.';

  @override
  String markup(String pct) {
    return 'Kâr $pct %';
  }

  @override
  String get belowCost => 'Fiyat alışın altında — zararına satış';

  @override
  String get shiftOpenNow => 'açık';

  @override
  String shiftClosedAt(String time) {
    return '$time kapandı';
  }

  @override
  String get cashierLabel => 'Kasiyer';

  @override
  String get orderNew => 'Yeni';

  @override
  String get orderPicking => 'Toplanıyor';

  @override
  String get orderReady => 'Hazır';

  @override
  String get orderDone => 'Teslim edildi';

  @override
  String get orderCanceled => 'İptal';

  @override
  String get pickOrder => 'Siparişi topla';

  @override
  String get pickScanHint => 'Ürünü tarayın — kendisi işaretlenir';

  @override
  String pickedOf(int a, int b) {
    return '$b / $a toplandı';
  }

  @override
  String get orderPicked => 'Sipariş toplandı';

  @override
  String get notInOrder => 'Bu ürün siparişte yok';

  @override
  String get notifyCustomer => 'Müşteriye bildir';

  @override
  String get handOver => 'Teslim et';

  @override
  String orderReadyMsg(String num, String sum, String code) {
    return '$num siparişi hazır! Ödenecek $sum som. Teslim kodu $code.';
  }

  @override
  String get statusSaved => 'Durum kaydedildi.';

  @override
  String get bonusBalance => 'Bonus bakiyesi';

  @override
  String get addBonus => 'Bonus ekle';

  @override
  String get bonusAdded => 'Bonuslar eklendi.';

  @override
  String get noPhone => 'numara yok';

  @override
  String get orderToSupplier => 'WhatsApp ile gönder';

  @override
  String get supplierName => 'Tedarikçi';

  @override
  String get supplierPhone => 'Tedarikçi telefonu';

  @override
  String get runningLowAdd => 'Azalan her şeyi ekle';

  @override
  String get orderQty => 'Sipariş miktarı';

  @override
  String get deleteReason => 'Neden çıkarıyorsunuz?';

  @override
  String get reasonChanged => 'Müşteri vazgeçti';

  @override
  String get reasonScanError => 'Tarama hatası';

  @override
  String get reasonNoMoney => 'Para yetmedi';

  @override
  String get reasonDefect => 'Kusurlu veya tarihi geçmiş';

  @override
  String get remove => 'Çıkar';

  @override
  String get noDeletions => 'Silme yok.';

  @override
  String get loading => 'Yükleniyor…';

  @override
  String get empty => 'Burada bir şey yok.';

  @override
  String get share => 'Paylaş';

  @override
  String get documentPdf => 'İrsaliye, satış fişi, fatura';

  @override
  String get docSalesReceipt => 'Satış fişi';

  @override
  String get docWaybill => 'İrsaliye';

  @override
  String get docInvoice => 'Fatura';

  @override
  String get staff => 'Personel ve yetkiler';

  @override
  String get rightSale => 'Satış ve ödeme';

  @override
  String get rightReturn => 'İade ve değişim';

  @override
  String get rightDiscount => 'İndirimler';

  @override
  String get rightEditPrice => 'Fişte fiyat değiştirme';

  @override
  String get rightDeleteLine => 'Fişten silme';

  @override
  String get rightStock => 'Depo, kabul, sayım';

  @override
  String get rightReports => 'Raporlar ve analiz';

  @override
  String get rightShifts => 'Vardiyalar';

  @override
  String get rightClients => 'Müşteriler';

  @override
  String get rightSettings => 'Ayarlar';

  @override
  String get rightsSaved => 'Yetkiler kaydedildi.';

  @override
  String get notifications => 'Bildirimler';

  @override
  String get notifyNewOrder => 'Yeni site siparişi';

  @override
  String get notifyRunningOut => 'Ürünler azalıyor';

  @override
  String notifyRunningOutSub(int n) {
    return '$n kalem · sipariş zamanı';
  }

  @override
  String get notifyBigDebt => 'Büyük müşteri borcu';

  @override
  String get notifyNotSent => 'Sunucuya gönderilmedi';

  @override
  String get noNotifications => 'Yeni bildirim yok.';

  @override
  String get newProductSub => 'Barkod, ad, fiyatlar';

  @override
  String get findByBarcode => 'Barkodla bul';

  @override
  String alreadyInStock(String name) {
    return 'Bu ürün zaten var: $name';
  }

  @override
  String get productCreated => 'Ürün oluşturuldu.';

  @override
  String get quantityLabel => 'Miktar';

  @override
  String get barcodeLabel => 'Barkod';

  @override
  String get retail => 'Perakende';

  @override
  String get wholesale => 'Toptan';

  @override
  String get wholesaleOn =>
      'Toptan satış: toptan fiyatı olan ürünler toptan fiyatla.';

  @override
  String get wholesaleNone => 'Bu fişteki ürünlerin toptan fiyatı yok.';

  @override
  String get wholesaleTag => 'toptan';

  @override
  String get cashJournal => 'Vardiyadaki giriş ve çıkışlar';

  @override
  String get noCashOps => 'Henüz giriş veya çıkış yok.';

  @override
  String get themeLight => 'Açık';

  @override
  String get themeDark => 'Koyu';

  @override
  String get themeSystem => 'Sistemdeki gibi';

  @override
  String get appearance => 'Görünüm';

  @override
  String get searchAll => 'Ürün, müşteri veya bölüm';

  @override
  String get sectionsTitle => 'Bölümler';

  @override
  String get productsTitle => 'Ürünler';

  @override
  String get clientsTitle => 'Müşteriler';

  @override
  String get openAction => 'Aç';

  @override
  String get returnAction => 'Geri al';

  @override
  String addedToCheckName(String name) {
    return 'Fişe eklendi: $name';
  }

  @override
  String get receiveWithPrices => 'Fiyatlı mal kabul';

  @override
  String get receiveWithPricesSub => 'Tedarikçi, alış, satış, yeni ürünler';

  @override
  String get noSupplier => 'Tedarikçisiz';

  @override
  String get newProduct => 'Yeni ürün';

  @override
  String barcodeNotInStock(String code) {
    return '$code barkodu depoda yok';
  }

  @override
  String get foundInBase => 'Ortak tabanda bulundu — kontrol edin';

  @override
  String get unitLabel => 'Birim';

  @override
  String get createAndAdd => 'Oluştur ve ekle';

  @override
  String markupRule(String pct) {
    return 'Satış fiyatı: alış +%$pct';
  }

  @override
  String get payNowCash => 'Hemen ödendi';

  @override
  String get onCredit => 'Veresiye';

  @override
  String purchaseSum(String sum) {
    return 'Alış $sum som';
  }

  @override
  String get postReceipt => 'Girişi işle';

  @override
  String receiptPosted(int n) {
    return 'Giriş işlendi: $n kalem';
  }

  @override
  String partlyFailed(String text) {
    return 'Başarısız: $text';
  }

  @override
  String get shiftsOpen => 'Açık';

  @override
  String get shiftsClosed => 'Kapalı';

  @override
  String get debtAccessTitle => 'Veresiye yetkisi';

  @override
  String get debtAccessHint =>
      'Hangi çalışanlar veresiye satabilir: izinli, yasak veya limitli — günlük fiş ve tutar. Kurallar şirketin tüm kasaları ve telefonları için ortaktır. Sahip ve yöneticiler sınırsızdır.';

  @override
  String get debtAllStaff => 'Tüm çalışanlar';

  @override
  String get debtSameAsAll => 'Herkes gibi';

  @override
  String get debtAllow => 'İzinli';

  @override
  String get debtDeny => 'Yasak';

  @override
  String get debtLimit => 'Limitli';

  @override
  String get debtReceiptsPerDay => 'Günlük veresiye fiş';

  @override
  String get debtSumPerDay => 'Günlük veresiye tutarı, som';

  @override
  String get debtNoLimit => 'sınırsız';

  @override
  String get debtAccessSaved =>
      'Kaydedildi — kurallar tüm kasa ve telefonlarda geçerli.';

  @override
  String get debtStaffNotLoaded =>
      'Çalışan listesi alınamadı — herkes için kural koyabilirsiniz.';

  @override
  String get debtDenied =>
      'Sahip size veresiye satışı yasakladı. Başka bir ödeme yöntemi seçin veya sahibi çağırın.';

  @override
  String debtLimitReceipts(int a, int b) {
    return 'Bugünkü veresiye limiti doldu: $a / $b fiş. Sahibe başvurun.';
  }

  @override
  String debtLimitSum(String left, String max, String sum) {
    return 'Bugünkü veresiye limiti aşıldı: $max som\'dan $left som kaldı, borç $sum som. Ödemenin bir kısmını şimdi alın veya sahibi çağırın.';
  }

  @override
  String debtReceiptsOf(int a, int b) {
    return 'fiş $a / $b';
  }

  @override
  String debtSumOf(String used, String max) {
    return 'borç $used / $max som';
  }

  @override
  String debtYourLimit(String text) {
    return 'Bugünkü veresiye limitiniz: $text';
  }

  @override
  String get promoTag => 'kampanya';

  @override
  String get promoNoManualDiscount =>
      'Bu ürün kampanyada — indirimi sunucu uygular; bu satıra elle indirim verilemez.';

  @override
  String get quoteSearch => 'Numara, müşteri veya telefon';

  @override
  String get quotesEmpty => 'Henüz teklif veya fatura yok';

  @override
  String get quotesEmptyHint =>
      '“Oluştur”a dokunun: müşteri ve ürünleri seçin — PDF WhatsApp\'a veya e-postaya gider.';

  @override
  String get quotesNoMatch =>
      'Hiçbir şey bulunamadı — aramayı veya filtreyi değiştirin.';

  @override
  String get createDoc => 'Oluştur';

  @override
  String get makeInvoice => 'Fatura oluştur';

  @override
  String get sendToClient => 'Gönder';

  @override
  String docWaText(String doc, String number, String sum, String until) {
    return '$doc No. $number, tutar $sum som. $until.';
  }

  @override
  String get docSubtotal => 'İndirimsiz tutar';

  @override
  String get discountShort => 'İndirim';

  @override
  String get paidLabel => 'Ödendi';

  @override
  String get leftToPay => 'Kalan ödeme';

  @override
  String get findClient => 'Müşteri bul';

  @override
  String get companyLabel => 'Şirket (Ltd., şahıs)';

  @override
  String get clientExists =>
      'Bu telefonla müşteri NurCRM\'de zaten var — o seçildi.';

  @override
  String get clientSaved => 'Müşteri NurCRM\'e kaydedildi';

  @override
  String get clientLocalOnly =>
      'NurCRM bağlantısı yok — müşteri yalnızca bu belgeye yazıldı.';

  @override
  String get clientNameRequired => 'Ad veya şirket girin';

  @override
  String get innDigits => 'VKN — yalnızca rakam, genelde 14';

  @override
  String get discountHint => 'Tutar veya yüzde, ör. %10';

  @override
  String get stExpired => 'Süresi doldu';

  @override
  String deleteDocAsk(String number) {
    return '$number silinsin mi?';
  }

  @override
  String get deleteDocAskSub =>
      'Belge sahip programından da kalıcı olarak silinir.';

  @override
  String get requisitesTitle => 'Fatura bilgileri';

  @override
  String get requisitesHint =>
      'Banka, hesap, BIC, telefon — PDF\'te mağaza adının altında yazdırılır.';

  @override
  String scannedAdded(String name) {
    return 'Eklendi: $name';
  }

  @override
  String invoiceCreated(String number) {
    return '$number faturası oluşturuldu';
  }

  @override
  String get historyLabel => 'Geçmiş';

  @override
  String get docLines => 'Ürünler ve hizmetler';

  @override
  String docFrom(String date) {
    return '$date tarihli';
  }

  @override
  String get clientNotChosen => 'Müşteri seçilmedi';

  @override
  String get linesEmptyHint =>
      'Ürün ekleyin: arama, tarayıcı veya mevcut fişten.';

  @override
  String get quotesSyncing => 'Ortak liste güncelleniyor…';

  @override
  String get quotesShared => 'Sahip programıyla ortak liste';

  @override
  String quotesSharedAt(String time) {
    return 'Ortak liste güncellendi: $time';
  }

  @override
  String get quotesOffline =>
      'Sunucu bağlantısı yok — telefondaki kopya gösteriliyor';

  @override
  String quotesNotSent(int n) {
    return 'Gönderilmedi: $n. Bağlantı olunca sahip programına gider — tekrar için dokunun.';
  }

  @override
  String get quotesForbidden =>
      'Şirketin ortak ayarlarına yetki yok — değişiklikler yalnızca bu telefonda. Sahip veya yönetici girişi gerekir.';

  @override
  String get notSentMark => 'gönderilmedi';

  @override
  String quoteChangedElsewhere(String number) {
    return '$number daha sonra başka yerde değiştirildi — son sürüm gösteriliyor';
  }

  @override
  String quoteRenumbered(String from, String to) {
    return '$from numarası dolu — belge artık $to';
  }

  @override
  String get payOutcomeUnknown =>
      'Sunucu yanıt vermedi — satış gerçekleşmiş olabilir. Hiçbir şeyi değiştirmeden tekrar «Öde»ye dokunun: tekrar ikinci kez işlenmez. Borç ve bonus kullanımı bağlantı gerektirir.';

  @override
  String get debtDueLabel => 'Son ödeme tarihi';

  @override
  String debtDueDays(int n) {
    return '$n gün';
  }

  @override
  String get debtDueNotSaved =>
      'Borç vadesi sunucuya kaydedilmedi — web sitesinden düzeltin (varsayılan 30 gün).';

  @override
  String returnAmount(String sum) {
    return 'İade tutarı: $sum som';
  }

  @override
  String returnGive(String what) {
    return 'Müşteriye verilecek: $what';
  }

  @override
  String returnInCash(String sum) {
    return 'nakit $sum som';
  }

  @override
  String returnToCard(String sum) {
    return 'karta/havale ile $sum som';
  }

  @override
  String returnDebtReduced(String sum) {
    return 'Müşterinin borcu $sum som azaldı — bu para verilmez.';
  }

  @override
  String returnDebtUnknown(String sum) {
    return 'Dikkat: müşterinin kalan borcu sunucudan alınamadı. Hesaba göre borç $sum som azaldı, ancak müşteri bu fişin borcunu zaten ödediyse kendisine $sum som\'a kadar iade edilmeli. Ödemeden önce müşterinin borcunu kontrol edin.';
  }

  @override
  String get returnViaBank =>
      'Kart/havale kısmı — kasadan değil, banka üzerinden iade edin.';

  @override
  String returnPaidInfo(String paid, String done) {
    return 'Fiş için ödenen: $paid som · iade edilen: $done som';
  }

  @override
  String returnedQty(String qty) {
    return 'iade edildi: $qty';
  }

  @override
  String get returnNothingLeft => 'Bu fişteki her şey zaten iade edildi.';

  @override
  String cashOutTooMuch(String sum) {
    return 'Çekilen tutar kasadakinden fazla ($sum som).';
  }

  @override
  String payDebtToDebt(String sum) {
    return 'Borca mahsuben: $sum som';
  }

  @override
  String get payDebtOverCard => 'Havale ile — borçtan fazla olamaz.';

  @override
  String get payDebtMixedNonCash => 'Bunun nakitsiz kısmı';

  @override
  String payDebtMixedSplit(String cash, String non) {
    return 'Nakit: $cash som · nakitsiz: $non som';
  }

  @override
  String get payDebtMixedBad =>
      'Nakitsiz kısım 0’dan büyük ve toplamdan küçük olmalı; toplam borcu aşmamalı.';

  @override
  String payDebtMixedPartial(String sum) {
    return 'Nakit kısım ($sum som) alındı, nakitsiz kısım ALINMADI. Nakdi tekrar almayın: kalan borç yenilendi, nakitsiz kısmı ayrı bir ödeme olarak alın.';
  }

  @override
  String payDebtMixedDone(String parts) {
    return 'Karışık ödeme alındı: $parts.';
  }

  @override
  String receiveNotAccepted(String reason) {
    return 'Mal kabul sunucu tarafından kabul edilmedi: $reason. Kayıt «Eşitleme»de.';
  }

  @override
  String get auditApply => 'Sayımı işle';

  @override
  String get auditApplyHint =>
      'Stoklar sayılan miktarlara eşitlenir — PC kasasındaki sayım gibi. Bağlantı gerekir.';

  @override
  String auditApplyAsk(int n, int a) {
    return 'Kontrol edilen ürün: $n, fark: $a. Stoklar sayılan miktarlara eşitlenecek. İşlensin mi?';
  }

  @override
  String get auditApplied => 'Sayım işlendi — stoklar güncellendi.';

  @override
  String get auditApplyQueued =>
      'Sayım belgesi oluşturuldu ancak işlenmedi (bağlantı yoktu). Yeniden sayıp işleyin — belge taslak olarak kalır.';

  @override
  String get auditOnlineOnly =>
      'Sayım yalnızca sunucu bağlantısıyla işlenir — sayım kaydedildi, sonra tekrar deneyin.';

  @override
  String auditContinue(int n) {
    return 'Sayıma devam et ($n ürün)';
  }

  @override
  String get countedCash => 'Sayılan';

  @override
  String get openingCashLabel => 'Vardiya başında';

  @override
  String closeShiftFailed(int n) {
    return 'Sunucu $n fişi kabul etmedi — vardiya raporuna girmeyecek. Tekrar gönderin veya «Eşitleme»de kaldırın.';
  }

  @override
  String get closeShiftAsk => 'Vardiya kapatılsın mı?';

  @override
  String get closeShiftAskSub =>
      'Kapatıldıktan sonra bu vardiyada satış yapılamaz.';

  @override
  String get xReport => 'X raporu';

  @override
  String get foreignShiftHint =>
      'Bu kasada başka bir kasiyerin vardiyası açık — ona satış yapılamaz. Kendi vardiyanızı açın.';

  @override
  String get loadMore => 'Daha fazla';

  @override
  String get dropRow => 'Kaldır';

  @override
  String get dropRowAsk =>
      'Fiş kuyruktan kaldırılsın mı? Sunucuya gitmez, ürün telefondaki stoğa döner. Para alındıysa müşteriye iade edin veya satışı yeniden yapın.';

  @override
  String get dropRowAskStock =>
      'Kayıt kuyruktan kaldırılsın mı? Sunucuya gitmez — ürün stoğunu elle kontrol edin.';

  @override
  String get otherAccount => 'başka hesap';

  @override
  String otherAccountHint(String email) {
    return '$email girişiyle kaydedildi — bu kullanıcı adıyla giriş yapılınca gönderilir.';
  }

  @override
  String pAStockUnclear(String name, String now, String before) {
    return '$name: önceki deneme sunucudan yanıt alamadı ve stok o zamandan beri değişti (şu an $now, eklemeden önce $before idi). İki katına çıkmasın diye tekrar EKLENMEDİ. Stoğu sayımla kontrol edin: eklendiyse satırı silin, eklenmediyse silip ürünü yeniden ekleyin.';
  }

  @override
  String get pAWeightLabel =>
      'Bu bir terazi etiketi (tek alışverişin ağırlığı) — mal kabulünde kullanılmaz. Ürün barkodunu tarayın veya adıyla bulun.';

  @override
  String get pANoServerCheck =>
      'Sunucuyla bağlantı yok — bu barkodlu ürünün zaten olup olmadığı kontrol edilemiyor. Bağlantı gelince tekrar deneyin.';

  @override
  String pALinesLeft(int n) {
    return 'Kabul edilmeyen satır: $n — listede kaldılar, düzeltip yeniden işleyin.';
  }

  @override
  String get pAPluLabel => 'Terazi için PLU';

  @override
  String get pAPluHint => 'boş — otomatik atanır';

  @override
  String get pAStockAdd => 'Stoğa ekle';

  @override
  String get pAStockSet => 'Stoğu ayarla';

  @override
  String get pAStockAddHint =>
      'Dosyadaki miktar, mal kabulü gibi stoğa eklenir.';

  @override
  String get pAStockSetHint =>
      'Stok dosyadaki miktara eşit olur (değiştirilir, eklenmez).';

  @override
  String pADupRow(int n) {
    return '$n. satırın tekrarı — atlanıyor';
  }

  @override
  String get pAUploaded => 'yüklendi';

  @override
  String get rightCashier => 'Kasiyer arayüzü';

  @override
  String get rightOrders => 'Site siparişleri';

  @override
  String get rightProcurement => 'Satın almalar';

  @override
  String get rightSuppliers => 'Tedarikçiler';

  @override
  String get rightSelfLocked =>
      'Kendi yetkilerinizi kapatamazsınız — bunu sahip veya başka bir yönetici yapar.';

  @override
  String get staffYou => 'bu sizsiniz';

  @override
  String get screenUnavailable =>
      'Ekran yeniden açıldı ve verileri kayboldu. Geri dönüp tekrar açın.';

  @override
  String get cancelOrder => 'Siparişi iptal et';

  @override
  String cancelOrderAsk(String number) {
    return '$number numaralı sipariş iptal edilsin mi? Müşteri onu teslim almayacak.';
  }

  @override
  String pickShortAsk(String got, String need) {
    return '$need üründen $got toplandı. Sipariş eksik toplanmış olarak işaretlensin mi?';
  }

  @override
  String pickupCodeLabel(String code) {
    return 'Teslim kodu: $code';
  }

  @override
  String get torchToggle => 'El feneri';

  @override
  String get payTransferQr => 'Havale / QR';

  @override
  String get reportLoadFailed =>
      'Rapor yüklenmedi. Bağlantıyı kontrol edip «Tekrar dene»ye basın.';

  @override
  String get rentalLatePerDay => 'Gecikilen gün başına ceza';

  @override
  String rentalLateHint(int n, String rate, String sum) {
    return 'Gecikme $n gün × $rate = $sum som (kiralama koşullarına göre)';
  }

  @override
  String rentalBackDeposit(String sum) {
    return 'Depozitoyu iade edin: $sum som';
  }

  @override
  String rentalWithheld(String sum) {
    return 'tutulan $sum som';
  }

  @override
  String rentalBackDocument(String doc) {
    return 'Belgeyi iade edin: $doc';
  }

  @override
  String rentalExcess(String sum) {
    return 'Depozitoyu aşan ceza: $sum som — fişe eklenecek';
  }

  @override
  String rentalPenaltyLine(int n) {
    return 'Kiralama #$n cezası';
  }

  @override
  String rentalPenaltyInCart(String sum) {
    return 'İade alındı. $sum som ceza fişe eklendi — ödemeyi alın.';
  }

  @override
  String get waybillDoc => 'İrsaliye';

  @override
  String get waybillsFilter => 'İrsaliyeler';

  @override
  String get docPayMarkOnly =>
      'Bu yalnızca belgede bir işarettir: para vardiya kasasına ve müşteri borcu NurCRM\'e yazılmaz. Parayı kasadan geçirmek için \"Satışı yap\"ı kullanın.';

  @override
  String get docPayMarkOk => 'Ödemeyi işaretle';

  @override
  String get docSellCartBusy =>
      'Fişte zaten ürünler var. Belgenin ürünleriyle değiştirilsin mi?';

  @override
  String get docSellReplace => 'Değiştir';

  @override
  String get docSentToSale => 'Satışa aktarıldı';

  @override
  String docSellMissing(String names) {
    return 'Telefon kataloğunda yok — elle ekleyin: $names';
  }

  @override
  String docVatIncl(String p) {
    return 'KDV dahil $p%';
  }

  @override
  String get prnQr => 'Fişte QR kod';

  @override
  String get prnQrHint =>
      'Mali fiş doğrulama veya e-fiş. Yazıcı QR yerine fazladan karakter basıyorsa kapatın.';

  @override
  String get prnDrawer => 'Yazıcı üzerinden para çekmecesi';

  @override
  String get prnDrawerHint =>
      'Nakit satıştan sonra açılır (çekmece yazıcıya kabloyla bağlı).';

  @override
  String prnDrawerPin(int n) {
    return 'Pin $n';
  }

  @override
  String get prnDrawerTest => 'Çekmeceyi aç';

  @override
  String get prnDrawerSent =>
      'Çekmece komutu gönderildi. Açılmadıysa diğer pini seçin.';

  @override
  String get stepPhoto => 'Fotoğraf';

  @override
  String get stepBarcode => 'Barkod';

  @override
  String get bindTitle =>
      'Fotoğraflar kaydedildi ✓ — şimdi ürünün barkodunu tarayın';

  @override
  String get bindSub => 'Üründe barkod yoksa «Atla»ya basın';

  @override
  String get bindSkip => 'Atla';

  @override
  String get bindManual => 'Elle gir';

  @override
  String get bindManualHint => 'Barkodun altındaki rakamlar';

  @override
  String get bindChecking => 'Barkod kontrol ediliyor…';

  @override
  String bindWillLink(String code, String name) {
    return '$code barkodu «$name» ürününe bağlanacak';
  }

  @override
  String bindWillLinkNew(String code) {
    return '$code barkodu yeni ürüne bağlanacak';
  }

  @override
  String bindAlreadyOwn(String code, String name) {
    return '$code barkodu zaten «$name» ürününe bağlı — değiştirmeye gerek yok';
  }

  @override
  String get bindTakenTitle => 'Barkod başka bir üründe';

  @override
  String bindTakenAsk(String code, String name) {
    return '$code barkodu zaten «$name» ürününe bağlı.\n«Değiştir» — barkod bu ürüne geçer.\n«Bırak» — «$name» üründe kalır, bu ürün barkodsuz olur.';
  }

  @override
  String bindTakenAskNew(String code, String name) {
    return '$code barkodu zaten «$name» ürününe bağlı — bu ürün depoda zaten olabilir.\n«Bırak» — barkod «$name» üründe kalır, yeni ürün barkodsuz olur.';
  }

  @override
  String get bindReplace => 'Değiştir';

  @override
  String get bindKeep => 'Bırak';

  @override
  String get bindRescan => 'Yeniden tara';

  @override
  String bindLinked(String code, String name) {
    return '$code barkodu «$name» ürününe bağlandı';
  }

  @override
  String get teachNext =>
      'Ürünü 3–5 açıdan çekin, sonra «Tamam» — sıradaki adım barkod';

  @override
  String get teachNextNoCode => 'Ürünü 3–5 açıdan çekin, sonra «Tamam»a basın';

  @override
  String get liveNextSale =>
      'Bulunan ürünler aşağıda görünür — fişe eklemek için birine dokunun';

  @override
  String get liveNextList =>
      'Çekimden sonra kamera bulduklarını listeler — listeyi düzeltebilirsiniz';

  @override
  String get scanCodesHint =>
      'Çerçeveyi barkoda doğrultun — kod kendiliğinden kaydedilir. Sonra «Tamam»a basın';

  @override
  String get weighNext => 'Kamera ürünü tanır, ağırlığı okur ve fişe ekler';

  @override
  String get weighManualBtn => 'Kamerasız — ürünü seçip ağırlığı girin';

  @override
  String get peEdit => 'Ürünü düzenle';

  @override
  String get peName => 'Ad';

  @override
  String get peMinQty => 'Asgari stok';

  @override
  String get peMinQtyHint => 'Bunun altında ürün \"Azalıyor\" listesine girer';

  @override
  String get peStock => 'Stok';

  @override
  String get peStockHint =>
      'Stok yalnızca belgeyle değişir — gerekçeli giriş, zayiat veya sayım, bilgisayardaki gibi. Böylece tutarsızlık olmaz.';

  @override
  String get peIncome => 'Giriş';

  @override
  String get peWriteOff => 'Zayiat';

  @override
  String get peRecount => 'Sayım';

  @override
  String get peQtyIn => 'Kaç adet geldi';

  @override
  String get peQtyOut => 'Kaç adet düşülecek';

  @override
  String get peQtyFact => 'Gerçekte kaç adet';

  @override
  String get peReason => 'Gerekçe';

  @override
  String get peReasonNeed => 'Gerekçeyi girin.';

  @override
  String get peReasonExpired => 'Son kullanma tarihi geçti';

  @override
  String get peReasonDefect => 'Kusurlu';

  @override
  String get peReasonSpoiled => 'Bozuldu';

  @override
  String get peReasonTheft => 'Hırsızlık';

  @override
  String get peReasonOther => 'Diğer';

  @override
  String get peReasonSupplier => 'Tedarik';

  @override
  String get peReasonCount => 'Yeniden sayım';

  @override
  String get peApply => 'İşle';

  @override
  String peStockDone(String from, String to) {
    return 'Stok: $from → $to';
  }

  @override
  String peStockSame(String qty) {
    return 'Stok zaten $qty — hiçbir şey değişmedi.';
  }

  @override
  String get peStockQueued =>
      'Belge oluşturuldu ancak işlenmedi (bağlantı yoktu). Yeniden sayıp işleyin.';

  @override
  String get peStockOffline =>
      'Sunucuyla bağlantı yok — stok alınamadı, hiçbir şey değişmedi.';

  @override
  String peStockBelowZero(String qty) {
    return 'Stoktan fazla düşülemez (mevcut $qty).';
  }

  @override
  String get peSaved => 'Ürün kaydedildi.';

  @override
  String get peNoChanges => 'Değişiklik yok.';

  @override
  String pePriceRestored(String price) {
    return 'Sunucu satış fiyatını kâr marjına göre yeniden hesapladı — girdiğiniz $price fiyatı geri yüklendi.';
  }

  @override
  String get pePriceLocked =>
      'Fiyatları \"Fiyat değiştirme\" yetkisi olan çalışan değiştirir.';

  @override
  String get peLoadFailed =>
      'Ürün kartı sunucudan yüklenemedi — düzenleme bağlantı varken yapılabilir.';

  @override
  String get peNameNeed => 'Adı girin.';

  @override
  String peBarcodeTaken(String code, String name) {
    return '$code barkodu zaten \"$name\" ürününde.';
  }

  @override
  String peBarcodeTwice(String code) {
    return '$code barkodu iki kez girilmiş.';
  }

  @override
  String get peScan => 'Tara';

  @override
  String get bcGenTooltip => 'Barkod oluştur';

  @override
  String get bcGenReplace => 'Mevcut barkod yenisiyle değiştirilsin mi?';

  @override
  String get bcGenDo => 'Oluştur';

  @override
  String pePackQty(String qty) {
    return 'pakette $qty';
  }

  @override
  String get peNoAccess =>
      'Ürünü \"Depo\" yetkisi olan çalışan veya yönetici düzenleyebilir.';

  @override
  String get smartNoLink =>
      'Sunucu ile bağlantı yok — hiçbir şey işlenmedi. Liste ekranda kaldı, internet gelince tekrarlayın.';

  @override
  String smartPartial(int done, int total, int left) {
    return '$total satırdan $done işlendi, $left işlenmedi — «Yükle»ye tekrar basın: işlenenler ikinci kez eklenmez.';
  }

  @override
  String get smartPendingReceipt =>
      'Önceki tedarikçi girişi yanıtsız kaldı — önce «Tedarikçiyle kabul»den tekrarlayın, aksi halde stok iki kez eklenebilir.';

  @override
  String get smartPendingStock =>
      'Bazı satırlar için sunucudan yanıt yok — önce «Yükle»ye tekrar basın: stok iki kez eklenmez.';

  @override
  String get smartRowLocked =>
      'Bu satır sunucuya zaten gönderildi — ürün ve ad değiştirilemez, yüklemeyi tekrarlayın.';

  @override
  String smartRowRejected(String reason) {
    return 'Reddedildi: $reason';
  }

  @override
  String get smartRowUnknown =>
      'Sunucudan yanıt yok — tekrarlayın: stok iki kez eklenmez.';

  @override
  String payDebtLeft(String sum) {
    return 'Kalan borç: $sum';
  }

  @override
  String get debtReceiptTitle => 'Borç ödeme makbuzu';

  @override
  String get returnsTitle => 'İadeler';

  @override
  String get shDebtPayments => 'Borç ödemeleri';

  @override
  String get shDebtPrepay => 'Borca ön ödeme';

  @override
  String get exitPressAgain => 'Çıkmak için tekrar basın';

  @override
  String get createProductWithCode => 'Bu kodla ürün oluştur';

  @override
  String get printLabel => 'Etiket yazdır';

  @override
  String get openingCashField => 'Vardiya başında kasadaki tutar';

  @override
  String get advisorGreeting =>
      'Merhaba! Ben Nur Danışman. Satışlar, borçlar veya stok hakkında sorun — mağazanızın verilerine göre yanıtlarım.';

  @override
  String get a11yBack => 'Geri';

  @override
  String get a11yShowPassword => 'Şifreyi göster';

  @override
  String get a11yHidePassword => 'Şifreyi gizle';

  @override
  String get a11yScanner => 'Tarayıcı';

  @override
  String get a11yCallAi => 'YZ\'yi ara';

  @override
  String get stockNone => 'yok';

  @override
  String get cartEmptyHint =>
      'Ürün ekleyin: arayın, tarayın veya kutuya dokunun';

  @override
  String get toProductsBtn => 'Ürünlere';

  @override
  String get closeBtn => 'Kapat';

  @override
  String clientDebtLine(String sum) {
    return 'Borç: $sum som';
  }

  @override
  String get apiNoToken => 'Sunucu jeton döndürmedi.';

  @override
  String get apiSessionExpired => 'Oturum süresi doldu — tekrar giriş yapın.';

  @override
  String get apiTimeout => 'Sunucu zamanında yanıt vermedi.';

  @override
  String get apiNoConnection => 'Sunucu ile bağlantı yok.';

  @override
  String apiServerError(String code) {
    return 'Sunucu hatası $code.';
  }

  @override
  String get apiNetworkError => 'Ağ hatası.';

  @override
  String get adminNoLink => 'bağlantı yok';

  @override
  String printLabelAsk(String name, String code) {
    return '\"$name\" için etiket yazdırılsın mı? Barkod $code';
  }

  @override
  String get notNow => 'Şimdi değil';

  @override
  String get bcGenTaken =>
      'Bu kod sunucuda zaten kullanılıyor — yenisi verildi.';

  @override
  String get tapePrint => 'Yazdır';

  @override
  String get tapeSend => 'Gönder';

  @override
  String get zReport => 'Vardiya Z-raporu';

  @override
  String get xReportNote => 'X raporu ara rapordur: vardiya kapatılmadı.';

  @override
  String get shSalesBlock => 'Satışlar';

  @override
  String get shCashBlock => 'Kasadaki para';

  @override
  String get shPrepayIncluded => 'nakit/nakitsizde: borca ön ödeme dahil';

  @override
  String get shReturnsUnknown => 'Vardiya iadeleri yüklenemedi — bağlantı yok.';

  @override
  String shReturnsPartial(int n) {
    return 'Kısmen: sunucu yanıtında kasiyeri olmayan $n iade sayılmadı. Siteden kontrol edin.';
  }

  @override
  String returnsCountN(int n) {
    return '$n iade';
  }

  @override
  String get shReturnsCash => 'Nakit iadeler';

  @override
  String get shCalcRow => 'Satırlardan hesap';

  @override
  String shMismatch(String sum) {
    return 'Satır toplamı sunucudan $sum som farklı — sunucu rakamına güvenin.';
  }

  @override
  String get shNoSplit =>
      'İade ve borç ödemesi dökümü yok — «Kasada olması gereken» sunucudan alındı.';

  @override
  String get shPartial =>
      'Bazı veriler yüklenemedi (bağlantı yok) — ekranı yenileyin.';

  @override
  String get debtReceiptBefore => 'Ödemeden önceki borç';

  @override
  String get debtReceiptMethod => 'Ödeme yöntemi';

  @override
  String get debtReceiptAccepted => 'Kabul edildi';

  @override
  String get debtReceiptCleared => 'Borç tamamen ödendi.';

  @override
  String debtReceiptAcceptedLine(String sum, String left) {
    return 'Kabul edildi $sum, kalan $left';
  }

  @override
  String get returnReasonTitle => 'İade nedeni (isteğe bağlı)';

  @override
  String get returnReasonLabelShort => 'Neden';

  @override
  String get returnReasonDefect => 'Kusurlu';

  @override
  String get returnReasonNotFit => 'Uymadı';

  @override
  String get returnReasonCashier => 'Kasiyer hatası';

  @override
  String get listCachedNote =>
      'Bağlantı yok — son kaydedilen liste gösteriliyor.';

  @override
  String get checksLoadFailed => 'Fişler yüklenemedi';

  @override
  String get debtsLoadFailed => 'Borçlar yüklenemedi';

  @override
  String get callMinimize => 'Küçült';

  @override
  String get callAiListens => 'YZ dinliyor';

  @override
  String get callInterrupted => 'Sözünüz kesildi — dinliyorum';

  @override
  String get callExtend => '10 dakika daha';

  @override
  String get callExtended => 'Görüşme 10 dakika uzatıldı';

  @override
  String get callNoLink => 'YZ ile bağlantı yok';

  @override
  String get callNoLinkWork => 'YZ ile bağlantı yok, ekrandan devam edin';

  @override
  String callNoLinkEnds(int n) {
    return 'Bağlantı gelmezse $n sn sonra biter';
  }

  @override
  String get callNoLinkHelp => 'Sepet, arama ve depo YZ olmadan çalışır.';

  @override
  String get callSlowServer => 'Sunucu yavaş yanıt veriyor…';

  @override
  String get callStillLoading => 'Veriler hâlâ yükleniyor — gelince söylerim';

  @override
  String get callSearching => 'Arıyorum…';

  @override
  String get callSpeakingShort => 'Konuşuyorum…';

  @override
  String get callHush => 'Sus';

  @override
  String get callOpenFull =>
      'Nur Danışman ile görüşme — genişlet; basılı tut — «Sus»';

  @override
  String aiSays(String text) {
    return 'YZ: $text';
  }

  @override
  String get aiUndo => 'Geri al';

  @override
  String get aiCantUndo => 'geri alınamaz';

  @override
  String get aiPickTitle => 'Hangisi?';

  @override
  String get aiAmbiguousHint => 'Numarayı söyleyin veya dokunun';

  @override
  String get aiNotThat => 'Hiçbiri';

  @override
  String aiYesNumber(String num) {
    return 'Evet, $num';
  }

  @override
  String get aiNoRepeat => 'Hayır, tekrar söyleyeceğim';

  @override
  String aiConfirmDo(String what) {
    return 'Yap: $what';
  }

  @override
  String get aiDo => 'Yap';

  @override
  String get aiDont => 'Gerek yok';

  @override
  String get aiOrSayYes => 'veya «evet» deyin';

  @override
  String get aiModeAskMoney => 'Paradan önce sor';

  @override
  String get aiWhatPay => 'ödeme';

  @override
  String get aiWhatReturn => 'iade';

  @override
  String get aiWhatReceive => 'mal kabulünü işleme';

  @override
  String get aiWhatWriteOff => 'stoktan düşme';

  @override
  String get aiWhatCount => 'sayım';

  @override
  String get aiWhatCloseShift => 'vardiyayı kapatma';

  @override
  String get aiWhatSalary => 'çalışana ödeme';

  @override
  String get aiWhatDebt => 'borç ödemesi';

  @override
  String get aiWhatDelete => 'ürünü silme';

  @override
  String get aiWhatPrice => 'fiyat değişikliği';

  @override
  String get aiWhatCash => 'kasaya giriş veya çıkış';

  @override
  String get aiWhatOther => 'işlem';

  @override
  String get tblBigger => 'Büyüt';

  @override
  String get tblSmaller => 'Küçült';

  @override
  String get tblToChat => 'Sohbete';

  @override
  String get tblPdf => 'PDF';

  @override
  String get tblShare => 'Paylaş';

  @override
  String get tblPin => 'Sabitle';

  @override
  String get tblPinned => 'Sabitlendi';

  @override
  String tblMore(int n) {
    return '$n tane daha göster';
  }

  @override
  String tblMoreLeft(int n) {
    return '$n kaldı';
  }

  @override
  String get tblAllShown => 'Tüm satırlar gösteriliyor';

  @override
  String tblSource(String source, String time) {
    return 'uygulama verisi · $source · $time';
  }

  @override
  String get tblEmpty => 'Henüz boş';

  @override
  String tblEmptyFilter(String q) {
    return '«$q» için sonuç bulunamadı';
  }

  @override
  String get tblClearFilter => 'Filtreyi kaldır';

  @override
  String get tblOpenObject => 'Aç';

  @override
  String tblRowsN(int n) {
    return '$n satır';
  }

  @override
  String get tblPrev => 'Önceki tablo';

  @override
  String get tblNext => 'Sonraki tablo';

  @override
  String get tblCollapse => 'Paneli küçült';

  @override
  String get tblClose => 'Tabloyu kapat';

  @override
  String get tblSentChat => 'Tablo sohbete eklendi';

  @override
  String get tblPdfFailed => 'PDF oluşturulamadı';

  @override
  String get vcCamera => 'Kamera';

  @override
  String get vcCameraOn => 'Kamera açık';

  @override
  String get vcCameraOff => 'Kamera kapalı';

  @override
  String get vcSwitchCamera => 'Diğer kamera';

  @override
  String get vcTorch => 'Fener';

  @override
  String get vcRecording => 'Kamera';

  @override
  String get vcAiSees => 'YZ görüyor';

  @override
  String get vcEconomy => 'Veri tasarrufu';

  @override
  String get vcEconomyHint => '3 saniyede 1 kare, yalnızca siz konuşurken';

  @override
  String get vcStarting => 'Kamera açılıyor…';

  @override
  String get vcSearching => 'Katalogda arıyorum…';

  @override
  String get vcWhatIsIt => 'Bu ne?';

  @override
  String get vcInvoice => 'İrsaliye';

  @override
  String get vcShelf => 'Raf';

  @override
  String get vcPriceTag => 'Fiyat etiketi';

  @override
  String get wizAddProduct => 'Ürün ekle';

  @override
  String get wizTitle => 'Ürün ekleniyor';

  @override
  String get wizSlotFront => 'Ön';

  @override
  String get wizSlotBack => 'Arka';

  @override
  String get wizSlotSide => 'Yan';

  @override
  String get wizSlotCode => 'Barkod';

  @override
  String wizShootSide(String side) {
    return 'Çek: $side';
  }

  @override
  String get wizCreate => 'Ürün oluştur';

  @override
  String wizDraft(String name, String price) {
    return '\"$name\" · $price som';
  }

  @override
  String get wizHint => '\"Hazır\" deyin veya Çek\'e basın';

  @override
  String wizDuplicate(String name) {
    return 'Zaten var: \"$name\"';
  }

  @override
  String wizPhotoAlt(String side) {
    return 'Çekim: $side';
  }

  @override
  String get wizEnterCode => 'Barkod gir';

  @override
  String get wizEnterCodeHint => 'Tarayıcıyla okutun veya rakamları girin';

  @override
  String get vcCardProduct => 'Ürün';

  @override
  String get vcNotFound =>
      'Katalogda bulunamadı. Yaklaştırın veya barkodu gösterin';

  @override
  String get vcExact => 'kesin';

  @override
  String get vcByBarcode => 'barkod';

  @override
  String get vcByPhoto => 'fotoğrafa göre';

  @override
  String get vcLooksLike => 'Benziyor:';

  @override
  String get vcPickHint => 'seçmek için dokunun';

  @override
  String vcPrice(String sum) {
    return 'Fiyat: $sum som';
  }

  @override
  String vcStock(String qty) {
    return 'Stok: $qty';
  }

  @override
  String vcInvoiceSummary(int n, int known, int fresh) {
    return 'Satır: $n · katalogda: $known · yeni: $fresh';
  }

  @override
  String vcOpenReceive(int n) {
    return 'Mal kabulünü aç ($n)';
  }

  @override
  String get vcReceiveEndsCall => 'Görüşme sona erecek, konuşma sohbette kalır';

  @override
  String get vcNewItemsHint =>
      'Yeni ürünler katalogda yok — «Depo → İrsaliye» ile ekleyin';

  @override
  String get vcNoProcure => 'Mal kabulünü yönetici işler';

  @override
  String get vcShelfHint =>
      'YZ gözle sayar — sayımdan önce tekrar kontrol edin';

  @override
  String get vcShelfCols => 'görünen · programda';

  @override
  String get vcShelfThing => 'ürün';

  @override
  String get vcOnTag => 'Etikette';

  @override
  String get vcInProgram => 'Programda';

  @override
  String vcTagMismatch(String tag, String sum) {
    return 'Etikette $tag som, programda $sum som — uyuşmuyor';
  }

  @override
  String get vcTagOk => 'Etiket fiyatı programla uyuşuyor';

  @override
  String get vcTagFixHint =>
      'Fiyat burada değiştirilmez — ürün kartından yapın';

  @override
  String vcMoreLines(int n) {
    return '$n satır daha';
  }

  @override
  String get vcNewTag => 'yeni';

  @override
  String get vcConsentTitle => 'Görüşmede kamera açılsın mı?';

  @override
  String get vcConsentBody =>
      'Kamera açıkken kareler (saniyede yaklaşık 1) mağazanızın YZ anahtarıyla Google Gemini\'ye gider. Telefonda da NurCRM\'de de saklanmaz — sohbette yalnızca konuşmanın metni kalır. Ücretsiz anahtarda Google verileri modellerini geliştirmek için kullanabilir. Müşterilerin yüzlerini, banka kartlarını ve başkalarının belgelerini göstermeyin.';

  @override
  String get vcConsentPtSends =>
      'Kamera açıkken kareler (saniyede yaklaşık 1) mağazanızın YZ anahtarıyla Google Gemini\'ye gider.';

  @override
  String get vcConsentPtSaved =>
      'Telefonda da NurCRM\'de de saklanmaz — sohbette yalnızca konuşmanın metni kalır.';

  @override
  String get vcConsentPtFree =>
      'Ücretsiz anahtarda Google verileri modellerini geliştirmek için kullanabilir.';

  @override
  String get vcConsentPtWarn =>
      'Müşterilerin yüzlerini, banka kartlarını ve başkalarının belgelerini göstermeyin.';

  @override
  String get vcConsentAgree => 'Kamerayı aç';

  @override
  String get vcConsentLater => 'Şimdi değil';

  @override
  String vcCost(int n) {
    return 'Görüntülü görüşme $n dakikaya kadar sürer ve YZ anahtarı limitini sesliden birkaç kat hızlı harcar';
  }

  @override
  String get aiAccTitle => 'YZ erişimi';

  @override
  String get aiAccSection => 'YZ\'yi kimler kullanabilir';

  @override
  String aiAccLimitInfo(int n) {
    return 'Ücretsiz YZ limiti (Google Gemini) tüm proje için ortaktır: dakikada ve günde az istek yapılabilir. Bu yüzden YZ\'yi — Nur Danışman, görüşme, akıllı kamera, fotoğraftan fatura, görüntüden tartı — en fazla $n mağaza çalışanı kullanabilir. Kime izin verileceğini seçin.';
  }

  @override
  String aiAccCounter(int a, int b) {
    return '$a / $b';
  }

  @override
  String aiAccLimitReached(int n) {
    return 'En fazla $n çalışan seçilebilir. Başkasına erişim vermek için önce seçililerden birinin işaretini kaldırın.';
  }

  @override
  String aiAccDenied(int n, String names) {
    return 'YZ yalnızca $n mağaza çalışanına açık: $names. Lütfen mağaza sahibiyle görüşün.';
  }

  @override
  String get aiAccDeniedNone =>
      'YZ şu anda tüm mağaza çalışanları için kapalı. Lütfen mağaza sahibiyle görüşün.';

  @override
  String get aiAccRecommend =>
      'YZ\'yi iki çalışanla sınırlamanızı öneririz (ortak ücretsiz limit)';

  @override
  String get aiAccConfigure => 'Ayarla';

  @override
  String get aiAccSaved => 'YZ erişimi kaydedildi';

  @override
  String get aiAccOwnerTag => 'sahibi';

  @override
  String get aiAccYouTag => 'siz';

  @override
  String get aiAccStaffNotLoaded =>
      'Çalışan listesi alınamadı (bağlantı yok mu?). Yalnızca önceden seçilenler gösteriliyor.';

  @override
  String get aiAccNobody =>
      'Kimse seçilmedi — YZ tüm çalışanlar için kapatılacak.';

  @override
  String get aiAccManagerOnly =>
      'Listeyi yalnızca sahip veya yönetici değiştirebilir.';

  @override
  String get aiAccNoticeTitle => 'YZ — ortak limit';

  @override
  String aiAccNoticeBody(int n) {
    return 'Mağazanın YZ\'si Google\'ın ortak ücretsiz limitiyle çalışır; bu yüzden en fazla $n çalışanın hakkı vardır — sizde var. Uzun görüşmeleri ve gereksiz istekleri boş yere başlatmayın.';
  }

  @override
  String get aiAccGotIt => 'Anladım';

  @override
  String get aiAccMineYes => 'YZ\'ye erişiminiz var';

  @override
  String get aiAccMineNo => 'YZ size açık değil — sahibiyle görüşün';

  @override
  String get aiAccMineOpen => 'YZ tüm çalışanlara açık (limit belirlenmedi)';

  @override
  String get aiAccNotSet =>
      'Belirlenmedi — YZ tüm çalışanlara açık (sahip ve yönetici için her zaman)';

  @override
  String get assistantTitle => 'Yardımcı';

  @override
  String get assistantSub => 'sesli kontrol modu';

  @override
  String get aiModeDo => 'İstek üzerine yap';

  @override
  String get aiModeDoHint =>
      'Ekranları açar, okur, tabloları gösterir ve istediğinizi hemen yapar; sonucu sesli söyler, «Geri al» düğmesi sunar.';

  @override
  String get aiModeAskHint =>
      'İstek üzerine gibi, ancak ödeme, iade, mal kabulü, stoktan düşme, sayım, vardiya kapatma, ödeme yapma, borç, silme ve fiyat değişikliğinden önce «Yap» kartı çıkar.';

  @override
  String get aiModeWatch => 'Yalnızca görüntüle';

  @override
  String get aiModeWatchHint =>
      'Yalnızca ekranlar, okuma ve tablolar. Bir şey yapmasını isterseniz: «Bu modda veri değiştirmem — ekrandan yapın veya modu değiştirin» der.';

  @override
  String get aiModeDefault => 'varsayılan';

  @override
  String get aiModeSofterLocked =>
      'Sahibinin belirlediğinden daha gevşek — kullanılamaz';

  @override
  String get aiModeOwnerSet => 'Sahibi bu telefondaki herkes için belirledi:';

  @override
  String get aiModeStricterSelf => 'Kendiniz için daha sıkısını seçebilirsiniz';

  @override
  String get aiModeNoVoice => 'Mod sesle değiştirilemez — yalnızca burada';

  @override
  String get aiModeAskWhatTitle => 'Önce neyi soracak';

  @override
  String get aiModeAskNote =>
      '«Yap: … tutar …» kartı ve tek düğme — veya sesle «evet». Çift onay yok.';

  @override
  String get aiModeFooter => 'Yardımcının yetkileri kullanıcının rolüne göre';

  @override
  String get aiModeSaved => 'Mod kaydedildi';

  @override
  String get aiLogTitle => 'YZ işlemleri';

  @override
  String get aiLogSubAll => 'telefondaki tüm kayıtlar';

  @override
  String get aiLogMoneyOnly => 'Yalnızca para';

  @override
  String get aiLogUndone => 'Geri alınanlar';

  @override
  String get aiLogByDate => 'Tarihe göre filtre';

  @override
  String get dayYesterday => 'Dün';

  @override
  String aiLogUndoneAt(String time) {
    return 'geri alındı $time';
  }

  @override
  String get aiLogCantUndoWriteOff => 'geri alınamaz · stoktan düşebilirsiniz';

  @override
  String get aiUndoRequest => 'iptal — sahibine talep ile';

  @override
  String get aiLogUndoGone => 'geri alma yalnızca görüşmedeydi';

  @override
  String aiLogUndoneToast(String what) {
    return 'Geri alındı: $what';
  }

  @override
  String get aiLogUndoConflict =>
      'YZ\'den sonra değişmiş — ekrandan kontrol edin';

  @override
  String aiLogUndoFailed(String what) {
    return 'Geri alınamadı: $what. Bağlantıyı ve ekranı kontrol edin.';
  }

  @override
  String get aiLogUndoShift =>
      'Geri alınamaz: vardiya kapalı veya kasada para az';

  @override
  String aiLogUndoPartial(int done, int total) {
    return '$total içinden $done geri alındı; kalanı YZ\'den sonra değişti veya olmadı';
  }

  @override
  String get aiLogEmpty => 'YZ bu telefonda henüz bir şey yapmadı';

  @override
  String get aiLogEmptyHint =>
      'Nur Danışman\'ı arayıp ne yapılacağını söyleyin — her kayıt «Geri al» düğmesiyle burada görünür';

  @override
  String get aiLogCall => 'Danışmanı ara';

  @override
  String get aiLogMineOnly => 'Yalnızca kendi işlemleriniz görünür';

  @override
  String get aiLogFooter =>
      'Telefonda saklanır, en fazla 2000 kayıt. YZ anahtarı, ses ve müşteri telefonu içermez.';

  @override
  String get aiGroupNav => 'Ekranlar';

  @override
  String get aiGroupCart => 'Fiş ve siparişler';

  @override
  String get aiGroupMoney => 'Para';

  @override
  String get aiGroupProduct => 'Ürünler';

  @override
  String get aiGroupTask => 'Görevler';

  @override
  String get aiGroupSalary => 'Maaş';

  @override
  String get auditAi => 'YZ';

  @override
  String get stfTasksTitle => 'Görevler';

  @override
  String stfTasksSub(int n, String late) {
    return 'Görev: $n · gecikmiş: $late';
  }

  @override
  String get stfMyTasksTitle => 'Görevlerim';

  @override
  String stfMySub(String name, String today, String late) {
    return '$name · bugün: $today · gecikmiş: $late';
  }

  @override
  String get stfFilterOverdue => 'Gecikmiş';

  @override
  String get stfFilterDone => 'Tamamlanan';

  @override
  String get stfStNew => 'yeni';

  @override
  String get stfStWork => 'devam ediyor';

  @override
  String get stfStDone => 'tamamlandı';

  @override
  String get stfOverdue => 'gecikti';

  @override
  String get stfNoDue => 'süresiz';

  @override
  String get stfDue => 'Son tarih';

  @override
  String get stfRemind => 'Hatırlat';

  @override
  String get stfUrgent => 'Acil görev';

  @override
  String get stfNewTask => 'Yeni görev';

  @override
  String get stfTaskField => 'Ne yapılacak';

  @override
  String get stfTaskHint => 'Örneğin: su rafını yeniden sayın';

  @override
  String get stfAssignee => 'Sorumlu';

  @override
  String get stfAssigneeHint => 'Çalışan seçin';

  @override
  String get stfCreate => 'Görev ver';

  @override
  String get stfNeedTitle => 'Ne yapılması gerektiğini yazın';

  @override
  String get stfNeedAssignee => 'Sorumluyu seçin';

  @override
  String get stfTaskCreated => 'Görev verildi';

  @override
  String get stfToWork => 'Başla';

  @override
  String get stfMarkDone => 'Tamamlandı';

  @override
  String get stfReopen => 'Yeniden aç';

  @override
  String get stfEditDue => 'Son tarihi değiştir';

  @override
  String get stfEditAssignee => 'Başkasına ver';

  @override
  String get stfDelete => 'Sil';

  @override
  String stfDeleteAsk(String title) {
    return '\"$title\" görevi silinsin mi?';
  }

  @override
  String get stfNoTasks => 'Görev yok';

  @override
  String get stfLoadFail => 'Görevler yüklenemedi';

  @override
  String get stfPriorityHint =>
      'Aciliyet ve hatırlatma şimdilik yalnızca uygulamada görünür; sunucu güncellenene kadar sitede görevde servis notu çıkabilir';

  @override
  String get stfNoBackground =>
      'Arka plan bildirimi yok — hatırlatma uygulama açıldığında görünür';

  @override
  String stfOverduePlate(int n, String title) {
    return 'Gecikmiş: $n — \"$title\"';
  }

  @override
  String stfRemindPlate(String title) {
    return 'Hatırlatma: \"$title\"';
  }

  @override
  String stfTodayPlate(String today, String late) {
    return 'Bugünkü görev: $today · gecikmiş: $late';
  }

  @override
  String get stfSalaryTitle => 'Maaş';

  @override
  String stfSalarySub(int n) {
    return 'çalışan: $n';
  }

  @override
  String get stfPeriodMonth => 'Bu ay';

  @override
  String get stfPeriodLast => 'Geçen ay';

  @override
  String get stfPeriodWeek => '7 gün';

  @override
  String get stfAccrued => 'Tahakkuk';

  @override
  String get stfPaid => 'Ödenen';

  @override
  String get stfLeft => 'Kalan';

  @override
  String get stfColEmployee => 'Çalışan';

  @override
  String get stfChecking => 'Ödemeler kontrol ediliyor…';

  @override
  String get stfPartialPlate =>
      'Kısmen kontrol edildi — ödeme tutarı kendiliğinden doldurulmaz.';

  @override
  String get stfTrustTimeout =>
      'Geçmiş ödemelerin kontrolü zamanında bitmedi — ödemeden önce sitede kontrol edin.';

  @override
  String get stfTrustJournal =>
      'Telefondaki ödeme günlüğü okunamıyor — ödemeler kapalı.';

  @override
  String get stfTrustNotChecked =>
      'Geçmiş ödemeler kontrol edilemedi — ödemeden önce sitede kontrol edin.';

  @override
  String stfTrustUnassigned(String sum, int n) {
    return 'Çalışana bağlanmamış \"Maaş\" giderleri var: $sum som ($n) — sitede kontrol edin.';
  }

  @override
  String get stfTrustPartial =>
      '\"Maaş\" kategorisi olmayan ödemeler veya tüm giderler görünmüyor — ödemeden önce sitede kontrol edin.';

  @override
  String get stfTrustPartialNotes =>
      'Bazı ödemeler döneme yalnızca kısmen giriyor — düşülmedi, kontrol edin.';

  @override
  String get stfTrustByName =>
      'Bazı ödemeler yalnızca gider adındaki isimle bulundu — ödemeden önce sitede kontrol edin.';

  @override
  String stfPartialNote(String sum, String period) {
    return '$period dönemi için $sum som ödeme bu döneme yalnızca kısmen giriyor — düşülmedi';
  }

  @override
  String get stfSalaryEmpty =>
      'Bu dönem için tahakkuk yok: satış yok veya kimsede ödeme şeması ayarlı değil.';

  @override
  String get stfSalaryDenied =>
      'Maaşlara erişim yok: bu hesabın sitede personel analizi yetkisi yok.';

  @override
  String get stfSalaryFail => 'Maaş yüklenemedi';

  @override
  String get stfSalaryHint =>
      'Tahakkuk, bilgisayardaki ve sitedeki gibi sunucu hesabıdır. \"Ödenen\", bu dönemin \"Maaş\" giderleridir.';

  @override
  String get stfLockedTag => 'yanıtsız ödeme';

  @override
  String get stfPayBtn => 'Öde';

  @override
  String stfPayTitle(String name) {
    return 'Ödeme: $name';
  }

  @override
  String get stfKindSalary => 'Maaş';

  @override
  String get stfKindAdvance => 'Avans';

  @override
  String get stfPayAmount => 'Tutar';

  @override
  String get stfPayEnterAmount => 'Tutarı kendiniz girin';

  @override
  String get stfPayBox => 'Kasa';

  @override
  String get stfPayComment => 'Yorum (isteğe bağlı)';

  @override
  String get stfPayNeedAmount => 'Ödeme tutarını girin';

  @override
  String get stfPayNoCash =>
      'Ödeme için şirket kasası bulunamadı — sitede veya sahip programında ödeyin.';

  @override
  String get stfSalesBoxWarn =>
      'Bu şubenin satış kasası — gider bakiyesini azaltır.';

  @override
  String stfPayConfirm(String sum, String name, String box) {
    return '$name çalışanına \"$box\" kasasından $sum som ödensin mi?';
  }

  @override
  String stfPayDone(String sum, String name) {
    return '$sum som ödendi: $name';
  }

  @override
  String get stfPayFailed => 'Ödeme yapılamadı.';

  @override
  String stfPayUnknown(String sum, String box) {
    return 'Sunucudan yanıt gelmedi — $sum som ödeme (\"$box\" kasası) yapılmış olabilir. Tekrarlamayın: çalışanı açıp \"Sunucuda kontrol et\"e dokunun.';
  }

  @override
  String stfPayLock(String sum, String when, String box) {
    return 'Önceki $sum som ödeme ($when, \"$box\" kasası) sunucudan yanıt almadı. Siz kontrol edene kadar bu çalışana yeni ödeme kapalı.';
  }

  @override
  String get stfPayLockShort =>
      'Bu çalışana önceki ödeme sunucudan yanıt almadı — siz kontrol edene kadar yenisi kapalı.';

  @override
  String get stfPayDup => 'Aynı ödeme az önce yapıldı — tekrarlanmaz.';

  @override
  String get stfPayJournal =>
      'Telefondaki ödeme günlüğü okunamıyor — onsuz çift ödeme koruması yok, ödeme gönderilmedi.';

  @override
  String get stfLockCheck => 'Sunucuda kontrol et';

  @override
  String get stfLockCheckShort => 'Kontrol et';

  @override
  String get stfLockYes => 'Ödeme sitede VAR';

  @override
  String get stfLockNo => 'Ödeme sitede YOK';

  @override
  String get stfLockYesAsk => 'Ödeme sitede var mı?';

  @override
  String get stfLockNoAsk => 'Ödeme sitede yok mu?';

  @override
  String get stfLockResolveHint =>
      'NurCRM sitesindeki \"Maaş\" giderini kontrol edin. Yanlış seçerseniz ödeme yanlış sayılır veya iki kez yapılır.';

  @override
  String get stfLockFound => 'Ödeme sunucuda bulundu ve sayıldı.';

  @override
  String get stfLockNotFound =>
      'Sunucuda ödeme bulunamadı — kilit kalır, siteyi kontrol ettikten sonra kendiniz karar verin.';

  @override
  String get stfConfirm => 'Onayla';

  @override
  String get stfRecentPayouts => 'Bu telefondan son ödemeler';

  @override
  String get stfCancelBtn => 'İptal iste';

  @override
  String stfCancelAsk(String sum) {
    return '$sum som ödemenin iptali istensin mi?';
  }

  @override
  String get stfCancelHint =>
      'Ödemeyi yalnızca sahip veya muhasebeci NurCRM sitesinde iptal eder — telefondan talep gönderilir.';

  @override
  String get stfCancelSend => 'Talebi gönder';

  @override
  String get stfCancelSent => 'İptal talebi sahibe gönderildi.';

  @override
  String get stfSchemeBtn => 'Ödeme şeması';

  @override
  String stfSchemeTitle(String name) {
    return 'Ödeme şeması: $name';
  }

  @override
  String get stfSchemeSaved => 'Ödeme şeması kaydedildi';

  @override
  String get stfSchemeSalary => 'Sabit maaş';

  @override
  String get stfSchemePercent => 'Satış yüzdesi';

  @override
  String get stfSchemeSalaryPercent => 'Sabit maaş + satış yüzdesi';

  @override
  String get stfSchemePerItem => 'Satılan ürün başına';

  @override
  String get stfSchemeSalaryItem => 'Sabit maaş + ürün başına';

  @override
  String get stfSchemePercentItem => 'Yüzde + ürün başına';

  @override
  String get stfNoScheme => 'şema ayarlanmamış';

  @override
  String get stfMonthly => 'Aylık maaş';

  @override
  String get stfPercent => 'Satış yüzdesi';

  @override
  String get stfPerItem => 'Satılan ürün başına';

  @override
  String get stfBonus => 'Satışlar için tahakkuk';

  @override
  String get gkOpen => 'Gemini anahtarları (birden çok hesap)';

  @override
  String get gkTitle => 'Gemini anahtarları';

  @override
  String get gkHint =>
      'Anahtarlar sırayla kullanılır: ilk çalışan. Bir anahtarın limiti bitince yapay zekâ kendisi sonrakini alır. Liste kasadaki ve sahip uygulamasındaki ile aynıdır.';

  @override
  String get gkWarn =>
      'Google kuralları limitleri birden çok hesap veya projeyle aşmayı yasaklayabilir — anahtarlar engellenebilir. Google\'ın ücretsiz katmanı istekleri ürünlerini geliştirmek için kullanabilir. Karar sizin.';

  @override
  String get gkViewOnly =>
      'Anahtar listesini sahip ve yönetici değiştirir. Size anahtarlar tam gösterilmez — yapay zekâ bu listeyle çalışır.';

  @override
  String gkWorkingCount(int a, int b) {
    return 'Çalışan anahtar: $a / $b';
  }

  @override
  String get gkEmpty =>
      'Henüz anahtar yok. İlkini ekleyin — Google AI Studio verir.';

  @override
  String get gkAdd => 'Anahtar ekle';

  @override
  String get gkAddBtn => 'Ekle';

  @override
  String get gkPasteKey => 'Google AI Studio anahtarını yapıştırın';

  @override
  String get gkLabelHint => 'Etiket (isteğe bağlı)';

  @override
  String gkLabelDefault(int n) {
    return 'Hesap $n';
  }

  @override
  String get gkMax => 'En fazla 10 anahtar.';

  @override
  String get gkDuplicate => 'Bu anahtar listede zaten var.';

  @override
  String get gkShow => 'Göster';

  @override
  String get gkHide => 'Gizle';

  @override
  String get gkEnabled => 'Açık';

  @override
  String get gkMoveUp => 'Yukarı';

  @override
  String get gkMoveDown => 'Aşağı';

  @override
  String get gkDelete => 'Sil';

  @override
  String gkDeleteAsk(String name, String tail) {
    return '“$name” anahtarı (…$tail) silinsin mi?';
  }

  @override
  String get gkStateWorking => 'çalışıyor';

  @override
  String gkStateExhausted(String time) {
    return '$time saatine kadar tükendi';
  }

  @override
  String get gkStateInvalid => 'geçersiz';

  @override
  String get gkStateDisabled => 'kapalı';

  @override
  String get gkStateUnchecked => 'kontrol edilmedi';

  @override
  String get gkCheckOk => 'Anahtar çalışıyor ✓';

  @override
  String gkCheckFail(String err) {
    return 'Kontrol edilemedi: $err';
  }

  @override
  String get aiKeysSavedPhoneOnly =>
      'Telefonda kaydedildi, ancak buluta gitmedi — kasa ve sahip uygulaması henüz görmez. Sonra tekrar deneyin.';

  @override
  String get klTitle => 'Kasa bağlantısı';

  @override
  String get klProfileOff => 'Bağlı değil';

  @override
  String klKassaName(String name) {
    return '“$name” kasası';
  }

  @override
  String get klScanQr => 'Kasadaki QR\'ı tara';

  @override
  String get klScanQrHint =>
      'Kasa bilgisayarında «Telefonu bağla» penceresini açın ve kamerayı QR koduna doğrultun. Telefon ve kasa aynı Wi-Fi ağında olmalı, kasa çalışıyor olmalı.';

  @override
  String get klScanQrTitle => 'Kamerayı kasa ekranındaki QR koduna doğrultun';

  @override
  String get klNotKassaQr => 'Bu bir NurCRM kasa QR kodu değil';

  @override
  String get klBadQr =>
      'QR kodu okunamadı. Kasada «Telefonu bağla» penceresini açıp yeniden tarayın.';

  @override
  String get klQrVersion =>
      'Bu kasa uygulamadan daha yeni. Telefonda NurCRM\'i güncelleyin.';

  @override
  String get klManual => 'Bağlantıyı elle gir';

  @override
  String get klManualHint => 'QR kodunun metnini yapıştırın (nurmarket-link:…)';

  @override
  String get klConnect => 'Bağla';

  @override
  String klConnected(String name) {
    return '“$name” kasası bağlandı';
  }

  @override
  String get klConnectedPlain => 'Kasa bağlandı';

  @override
  String get klStUnpaired => 'Kasa bağlı değil';

  @override
  String get klStUnknown => 'Bağlantı kontrol edilmedi';

  @override
  String get klStOnline => 'Bağlı';

  @override
  String get klStNotFound => 'Kasa bu ağda bulunamadı';

  @override
  String get klStRevoked => 'Telefon kasada devre dışı bırakıldı';

  @override
  String get klStBadTime => 'Telefondaki saati kontrol edin';

  @override
  String get klStDisabled => 'Kasada telefonlardan kabul kapalı';

  @override
  String get klStRePair => 'Bağlantı eskidi — kasadaki QR\'ı yeniden tarayın';

  @override
  String get klChecking => 'Bağlantı kontrol ediliyor…';

  @override
  String get klShiftOpen => 'Kasadaki vardiya: açık';

  @override
  String get klShiftClosed => 'Kasadaki vardiya: kapalı';

  @override
  String get klCheckNow => 'Bağlantıyı kontrol et';

  @override
  String get klDisconnect => 'Bağlantıyı kes';

  @override
  String klDisconnectAsk(String name) {
    return 'Telefon “$name” kasasından ayrılsın mı? QR kodla yeniden bağlanabilirsiniz. Kasanın kendisinde telefon listede kalır — onu orada da kaldırın.';
  }

  @override
  String get klDisconnected => 'Telefon kasadan ayrıldı';

  @override
  String get klScannerMode => 'Kasa için tarayıcı';

  @override
  String get klScannerHint =>
      'Barkoda doğrultun — ürün doğrudan kasadaki fişe eklenir';

  @override
  String get klSetupAsk => 'Kasa bağlantısı ayarlanmamış';

  @override
  String get klSetup => 'Ayarla';

  @override
  String get klScSending => 'Gönderiliyor…';

  @override
  String get klScAdded => 'Eklendi';

  @override
  String get klScNotFound => 'Bulunamadı';

  @override
  String get klScTillInactive => 'Kasa penceresi açık değil';

  @override
  String get klScQueued => 'Bağlantı yok — sırada';

  @override
  String get klScQueueFull => 'Sıra dolu — kod kabul edilmedi';

  @override
  String get klScExpired => 'Gönderilmedi: kasa yanıt vermedi';

  @override
  String get klScFailed => 'Kasa kodu kabul etmedi';

  @override
  String get klLastCode => 'Son kod';

  @override
  String klCounter(int n) {
    return 'Fişe eklenen: $n';
  }

  @override
  String klQueueLeft(int n) {
    return 'Sırada: $n';
  }

  @override
  String get globalSource => 'NurCRM kataloğundan';

  @override
  String globalFoundAsk(String name) {
    return 'NurCRM kataloğunda var: $name';
  }

  @override
  String get globalCatalogTitle => 'Ürün kataloğu';

  @override
  String globalCatalogStatus(String count, String date, String added) {
    return 'Katalog: $count ürün, güncelleme $date, eklenen: $added';
  }

  @override
  String get globalCatalogOff => 'Katalog kullanılamıyor';

  @override
  String globalBulkFilled(int n) {
    return 'NurCRM kataloğundan doldurulan adlar: $n';
  }

  @override
  String advisorQuota(String time) {
    return 'YZ limiti $time saatine kadar doldu (kasa ve botla ortak). Başka bir Google hesabından ikinci bir anahtar ekleyebilirsiniz.';
  }

  @override
  String get advisorQuotaLater =>
      'YZ limiti doldu (kasa ve botla ortak). Daha sonra deneyin veya başka bir Google hesabından ikinci bir anahtar ekleyin.';

  @override
  String advisorKeyRejected(String time) {
    return 'Google anahtarı reddetti, $time sonrasında tekrar denenecek. Anahtarı “Yapay zekâ ayarları” → “Gemini anahtarları” bölümünde kontrol edin.';
  }

  @override
  String get advisorTimeout =>
      'YZ uzun süredir yanıt vermiyor. İnterneti kontrol edip “Tekrar dene”ye dokunun.';

  @override
  String gkLastError(String text) {
    return 'Son hata: $text';
  }

  @override
  String get aiAccOwnerNote =>
      'Listede değilsiniz, ancak sahibi ve yönetici YZ\'yi her zaman kullanabilir.';

  @override
  String get pePriceCheckTitle => 'Fiyatı kontrol edin';

  @override
  String pePriceUpAsk(String now, String was, String times) {
    return 'Fiyat $was yerine $now — kaydedilsin mi?\nEski fiyatın $times katı.';
  }

  @override
  String pePriceDownAsk(String now, String was, String times) {
    return 'Fiyat $was yerine $now — kaydedilsin mi?\nEski fiyatın $times kat altında.';
  }

  @override
  String peBelowCostAsk(String now, String cost) {
    return 'Fiyat $now, alış fiyatı $cost altında — zararına satış. Kaydedilsin mi?';
  }

  @override
  String peMarkupAsk(String now, String cost, String pct) {
    return 'Fiyat $now, alış $cost: kâr $pct %. Rakamlarda hata var mı? Kaydedilsin mi?';
  }

  @override
  String get peFixPrice => 'Düzelt';

  @override
  String get peSaveAsIs => 'Olduğu gibi kaydet';

  @override
  String get klSearching => 'Kasa Wi-Fi ağında aranıyor…';

  @override
  String get klHelpNotFound =>
      'Kasa yanıt vermiyor. Kontrol edin: 1) kasa çalışıyor mu; 2) kasa ayarlarında “Telefonlardan taramaları kabul et” açık mı (varsayılan olarak kapalıdır); 3) telefon, kasa bilgisayarıyla aynı Wi-Fi ağında mı, mobil veride değil.';

  @override
  String get klHelpDisabled =>
      'Kasada telefonlardan kabul kapalı. Kasa ayarlarında “Telefonlardan taramaları kabul et”i açıp “Bağlantıyı kontrol et”e dokunun.';

  @override
  String get klHelpRePair =>
      'Kasa bu telefonu tanımıyor (bağlantısı kesildi veya QR eskidi). “QR\'ı yeniden tara”ya dokunup kamerayı kasadaki “Telefonu bağla” penceresindeki QR\'a doğrultun.';

  @override
  String get klHelpBadTime =>
      'Telefon ile kasa saati arasında 10 dakikadan fazla fark var. Telefonda otomatik tarih ve saati açın (kasadaki saati de kontrol edin), sonra “Bağlantıyı kontrol et”e dokunun.';

  @override
  String get klRescanQr => 'QR\'ı yeniden tara';

  @override
  String get klScRefused =>
      'Kod gönderilmedi — önce kasayla bağlantıyı düzeltin';

  @override
  String get aiAccDraftNote =>
      'Liste henüz kaydedilmedi: şu anda YZ tüm çalışanlara açık. En fazla 2 kişiyi işaretleyip “Kaydet”e dokunun — diğerleri için YZ kapanır. Sahibi ve yönetici YZ\'yi her zaman kullanabilir.';

  @override
  String get aiAccAlways =>
      'Sahibi ve yönetici, listeden bağımsız olarak YZ\'yi her zaman kullanabilir.';

  @override
  String get invTitle => 'Fatura yükle';

  @override
  String get invSub => 'Tedarikçiden Excel, CSV veya XML';

  @override
  String get invHint =>
      'Tedarikçinin fatura dosyasını seçin: Excel (.xlsx), CSV veya XML (e-fatura). Satırlar girişe eklenir; miktar ve fiyatları kontrol edip her zamanki gibi işlersiniz.';

  @override
  String get invPick => 'Fatura dosyası seç';

  @override
  String get invPhotoHint =>
      'PDF ve fatura fotoğraflarını «Akıllı kamera» okur (yapay zekâ anahtarı gerekir)';

  @override
  String get invPhotoBtn => 'Fotoğraftan fatura';

  @override
  String get invReading => 'Fatura okunuyor…';

  @override
  String invFileName(String name) {
    return 'Dosya: $name';
  }

  @override
  String get invOtherFile => 'Başka dosya';

  @override
  String invDocLine(String num, String date) {
    return '$date tarihli fatura no. $num';
  }

  @override
  String invDocNum(String num) {
    return 'Fatura no. $num';
  }

  @override
  String invDocDate(String date) {
    return '$date tarihli fatura';
  }

  @override
  String get invDocNone => 'Dosyada numara ve tarih bulunamadı';

  @override
  String invSupplierFile(String name) {
    return 'Dosyada: $name';
  }

  @override
  String invSupplierFileInn(String name, String inn) {
    return 'Dosyada: $name, VKN $inn';
  }

  @override
  String invSupplierInnOnly(String inn) {
    return 'Dosyadaki VKN: $inn';
  }

  @override
  String get invSupplierNoneInFile => 'Dosyada tedarikçi belirtilmemiş';

  @override
  String get invSupByInn => 'VKN ile bulundu';

  @override
  String get invSupByName => 'Ada göre bulundu';

  @override
  String get invSupNotFound =>
      'Böyle bir tedarikçi yok — listeden seçin veya oluşturun';

  @override
  String get invSupCreate => 'Tedarikçi oluştur';

  @override
  String invSupCreated(String name) {
    return '«$name» tedarikçisi oluşturuldu';
  }

  @override
  String invSupFail(String text) {
    return 'Tedarikçi oluşturulamadı: $text';
  }

  @override
  String get invSupOffline => 'Bağlantı yok: tedarikçi listesi yüklenmedi';

  @override
  String get invSupKept => 'Giriş önceki tedarikçide kaldı';

  @override
  String get invDupPosted => 'Bu fatura daha önce yüklendi ve işlendi';

  @override
  String get invDupPending => 'Bu fatura henüz işlenmemiş bir girişe eklendi';

  @override
  String get invDupAnyway => 'Yine de ekle';

  @override
  String invTotalLines(String sum) {
    return 'Satırlara göre: $sum';
  }

  @override
  String invTotalFile(String sum) {
    return 'Dosyada: $sum';
  }

  @override
  String get invTotalOk => 'Toplamlar uyuşuyor';

  @override
  String invTotalBad(String diff) {
    return 'Toplamlar $diff farklı. Miktar ve fiyatları kontrol edin.';
  }

  @override
  String get invTotalNone => 'Dosyada toplam bulunamadı';

  @override
  String get invTotalVatHint =>
      'KDV dahil toplamlar uyuşuyor — «KDV dahil alış»ı açın';

  @override
  String get invVat => 'KDV dahil alış';

  @override
  String get invVatSub => 'Varsayılan olarak alış KDV\'siz alınır';

  @override
  String invCurrency(String cur) {
    return 'Fatura para birimi: $cur. Som ile çalışıyorsunuz — fiyatları kontrol edin: uygulama çevirmez.';
  }

  @override
  String get invGenCodes => 'Barkodsuz yeni ürünlere kendi kodumuzu ver';

  @override
  String get invGenCodesSub => 'Aksi halde barkodsuz kalırlar';

  @override
  String invSummary(int n, String stock, String fresh, String bad) {
    return 'Satır: $n · depoda: $stock · yeni: $fresh · tanınmayan: $bad';
  }

  @override
  String get invStBarcode => 'Depoda · barkodla';

  @override
  String get invStArticle => 'Depoda · ürün koduyla';

  @override
  String get invStName => 'Depoda · adla';

  @override
  String invStFuzzy(String name) {
    return 'Benziyor: $name';
  }

  @override
  String get invStCatalog => 'Yeni · NurCRM kataloğunda var';

  @override
  String get invStManual => 'Yeni · elle doldurun';

  @override
  String get invStBad => 'Tanınmadı';

  @override
  String get invBadNoName => 'Ad, barkod ve ürün kodu yok';

  @override
  String get invBadNoQty => 'Miktar yok';

  @override
  String invUseCandidate(String name) {
    return 'Bu «$name»';
  }

  @override
  String get invAsNew => 'Yeni ürün';

  @override
  String invSrcRow(int n) {
    return 'Dosya satırı: $n';
  }

  @override
  String invArticle(String code) {
    return 'Ürün kodu: $code';
  }

  @override
  String get invCostMissing => 'Alış fiyatını girin';

  @override
  String get invPriceMissing => 'Satış fiyatını girin';

  @override
  String get invAutoMarkup => 'Alışa otomatik kâr payı';

  @override
  String get invAutoMarkupSub =>
      'Kapalı: satış fiyatı kendiliğinden atanmaz. Açık: fiyat = alış + %30 (5 som\'a yukarı yuvarlanır), göndermeden önce satırda görünür';

  @override
  String invNoPriceTitle(int n) {
    return '$n satırda satış fiyatı yok';
  }

  @override
  String get invNoPriceBody =>
      'Fiyat veya kâr payı girin. \"Fiyatsız bırak\" — mevcut ürünlerin fiyatı değişmez, yeni ürünler fiyatsız oluşturulur.';

  @override
  String get invNoPriceEnter => 'Fiyat gir';

  @override
  String invNoPriceMarkup(int pct) {
    return 'Kâr payı +%$pct';
  }

  @override
  String get invNoPriceLeave => 'Fiyatsız bırak';

  @override
  String invAutoConfirmTitle(int n) {
    return 'Kâr payına göre fiyat: $n satır';
  }

  @override
  String get invAutoConfirmBody =>
      'Bu ürünlerin satış fiyatı kâr payına göre atanacak — satırda görünüyor. Onaylıyor musunuz?';

  @override
  String get invAutoConfirmYes => 'Onayla';

  @override
  String get invRemoveRow => 'Satırı kaldır';

  @override
  String invAdd(int n) {
    return 'Girişe ekle · $n';
  }

  @override
  String get invAddFix => 'İşaretli satırları düzeltin';

  @override
  String get invAdding => 'Satırlar hazırlanıyor…';

  @override
  String invMerged(int n) {
    return 'Faturadaki tekrarlanan ürünler birleştirildi: $n';
  }

  @override
  String get invErrTooBig => 'Dosya 10 MB\'tan büyük — açılamaz';

  @override
  String get invErrEmpty => 'Dosya boş';

  @override
  String get invErrPdf =>
      'Bu bir PDF veya fotoğraf. Bunları «Akıllı kamera» okur (aşağıdaki düğme)';

  @override
  String get invErrXls =>
      'Eski Excel biçimi (.xls) okunamaz — dosyayı .xlsx veya .csv olarak kaydedin';

  @override
  String get invErrBroken => 'Dosya bozuk veya fatura değil';

  @override
  String get invErrNoTable =>
      'Ürün tablosu bulunamadı: «Ad», «Miktar» ve «Fiyat» sütunları gerekir';

  @override
  String get invErrUnsafe =>
      'XML bir DTD veya harici varlık içeriyor — güvenlik nedeniyle açılmaz';

  @override
  String get invErrTooMany => 'Çok fazla satır (5000\'den fazla)';

  @override
  String get invErrFormat =>
      'Desteklenmeyen dosya: .xlsx, .csv veya .xml gerekir';

  @override
  String get tsTitle => 'Test modu';

  @override
  String tsBuildLine(String version, String build) {
    return 'Sürüm $version (derleme $build)';
  }

  @override
  String get tsTestBuild => 'test sürümü';

  @override
  String get tsDevice => 'Cihaz';

  @override
  String tsDeviceId(String id) {
    return 'Cihaz kimliği: $id';
  }

  @override
  String get tsDeviceNameTitle => 'Cihaz adı';

  @override
  String get tsDeviceNameHint => 'örn. kasiyerin telefonu';

  @override
  String get tsRename => 'Cihaza ad ver';

  @override
  String tsScreenLine(String w, String h, String scale, String lang) {
    return 'Ekran $w×$h dp, yazı ×$scale, dil $lang';
  }

  @override
  String tsSummary(String done, String total, String issues) {
    return 'Kontrol edilen $done / $total, sorun: $issues';
  }

  @override
  String get tsVersionFilter => 'Sürüm';

  @override
  String tsVersionCurrent(String v) {
    return '$v (mevcut)';
  }

  @override
  String tsAreaProgress(String done, String total) {
    return '$done / $total';
  }

  @override
  String get tsChanged => 'Ne değişti';

  @override
  String get tsHowTo => 'Nasıl kontrol edilir';

  @override
  String get tsSevMoney => 'Para';

  @override
  String get tsSevImportant => 'Önemli';

  @override
  String get tsSevNormal => 'Normal';

  @override
  String get tsMarkOk => 'Kontrol edildi';

  @override
  String get tsMarkIssue => 'Sorun var';

  @override
  String get tsNotChecked => 'Kontrol edilmedi';

  @override
  String tsCheckedAt(String when) {
    return 'Kontrol edildi $when';
  }

  @override
  String tsIssueAt(String when) {
    return 'Sorun $when';
  }

  @override
  String get tsNoComment => 'Yorumsuz';

  @override
  String get tsUndoHint => 'İşareti kaldırmak için tekrar dokunun';

  @override
  String get tsCountNone => 'Henüz hiçbir cihazda kontrol edilmedi';

  @override
  String get tsCountLocalOk => 'Kontrol edildi: 1 cihaz (bu)';

  @override
  String get tsCountLocalIssue => 'Sorun: 1 cihaz (bu)';

  @override
  String tsCountShared(String ok, String issue) {
    return 'Kontrol edilen cihaz: $ok · sorunlu cihaz: $issue';
  }

  @override
  String get tsSyncOff =>
      'Ortak sayaç kullanılamıyor (yetki veya sunucu gerekli)';

  @override
  String get tsRefresh => 'Sayaçları yenile';

  @override
  String get tsCopyReport => 'Raporu kopyala';

  @override
  String get tsShareReport => 'Raporu gönder';

  @override
  String get tsCopied => 'Rapor kopyalandı; mesaja yapıştırın';

  @override
  String get tsIssueTitle => 'Sorun nedir?';

  @override
  String get tsIssueHint => 'Sorunu anlatın';

  @override
  String get tsAttachShot => 'Ekran görüntüsü ekle';

  @override
  String get tsShotAttached => 'Ekran görüntüsü eklendi';

  @override
  String get tsShotRemove => 'Ekran görüntüsünü kaldır';

  @override
  String get tsEditComment => 'Yorumu düzenle';

  @override
  String get tsEmpty => 'Bu sürüm için madde yok';

  @override
  String get tsCodeTitle => 'Test kullanıcı kodu';

  @override
  String get tsCodeHint => 'Kodu girin';

  @override
  String get tsCodeOn => 'Test modu açıldı: logoya 5 kez dokunun';

  @override
  String get tsCodeBad => 'Kod geçerli değil';

  @override
  String tsTapMore(int n) {
    return 'Test modu: kalan dokunuş — $n';
  }

  @override
  String get pdNoRights =>
      'Ürünleri yalnızca «Depo» yetkisi olan çalışan veya yönetici silebilir.';

  @override
  String get pdGone => 'Ürün sunucuda zaten yok; telefondan da kaldırdım.';

  @override
  String pdRefused(String msg) {
    return 'Sunucu ürünün silinmesine izin vermedi: $msg. Ürün satışlarda veya belgelerde varsa silmek yerine stoğu düşün.';
  }

  @override
  String get pdOffline =>
      'Sunucuyla bağlantı yok; ürün SİLİNMEDİ. Ağ gelince tekrar deneyin.';

  @override
  String pdFailed(String msg) {
    return 'Ürün silinmedi: $msg';
  }

  @override
  String pdQueueBlock(int n) {
    return 'Bu ürünle ilgili gönderilmemiş işlem var: $n. Gönderilmesini bekleyip tekrar deneyin.';
  }

  @override
  String get pdAuditFail => 'Silinmedi';

  @override
  String pdAsk(String name) {
    return '«$name» silinsin mi? Ürün NurCRM kataloğundan, kasadan ve uygulamadan kaybolur. Bu işlem geri alınamaz.';
  }

  @override
  String pdStockWarn(String qty, String unit) {
    return 'Depoda $qty $unit var. Stok ürünle birlikte silinir. Ürün gerekmiyorsa önce stoğu düşün.';
  }

  @override
  String get pdTypeName => 'Onaylamak için ürün adını yazın:';

  @override
  String get pdTypeHint => 'Büyük/küçük harf fark etmez';

  @override
  String get ctTitle => 'Akıllı kamera';

  @override
  String get ctAngleFront => 'önden';

  @override
  String get ctAngleBack => 'arkadan';

  @override
  String get ctAngleSide => 'yandan';

  @override
  String ctCount(int n, int a) {
    return 'Örnek: $n / $a';
  }

  @override
  String get ctNone => 'Eğitilmedi: ürün fotoğraftan henüz kesin tanınmıyor';

  @override
  String get ctTrained => 'Eğitildi: satışta ürün bu fotoğraflardan tanınır';

  @override
  String get ctTrain => 'Kamerayı eğit';

  @override
  String get ctReset => 'Örnekleri temizle';

  @override
  String get ctResetAsk =>
      'Bu ürünün tüm örnek fotoğrafları telefondan kaldırılsın mı? NurCRM\'deki fotoğraflar kalır.';

  @override
  String get ctSaved => 'Örnek kaydedildi';

  @override
  String get ctRemoved => 'Örnek kaldırıldı';

  @override
  String ctShotHint(String angle) {
    return 'Ürün çerçevede tam görünsün, $angle';
  }

  @override
  String get ctBarcodeNone => 'Barkod yok; tarayın';

  @override
  String ctBarcodeOk(String code) {
    return 'Barkod: $code';
  }

  @override
  String get ctNote =>
      'Fotoğraflar bu telefonda saklanır. «Kamerayı eğit» 5 fotoğrafa kadar ve barkoddan oluşan tam kurstur; ayrıca ürün fotoğrafını NurCRM\'e ekler.';

  @override
  String ctSlot(int n) {
    return 'Fotoğraf $n';
  }

  @override
  String ctSlotAdd(int n, String angle) {
    return 'Fotoğraf $n: $angle çek';
  }

  @override
  String ctSlotRetake(int n) {
    return 'Fotoğraf $n: yeniden çek';
  }

  @override
  String get ctRemove => 'Kaldır';

  @override
  String get camPickTitle => 'Şuna benziyor — buysa seçin';

  @override
  String get camFromGallery => 'Galeriden';

  @override
  String get camFromFile => 'Dosyadan';

  @override
  String get camInvoiceSrcHint =>
      'Faturayı fotoğraflayabilir veya galeriden ya da dosyadan seçebilirsiniz: fotoğraf, PDF, Excel, CSV, XML.';

  @override
  String camPageOf(int n, int a) {
    return 'Fotoğraf $n / $a';
  }

  @override
  String get camFileNoProcure =>
      'Fatura dosyası yüklemek için «Satın alma» yetkisi gerekir. Faturayı fotoğraflayın — satırlar burada görünür.';

  @override
  String get camFileTooBig =>
      'Dosya 8 MB\'tan büyük — daha küçüğünü seçin veya faturayı fotoğraflayın.';

  @override
  String get camFileBadType =>
      'Bu dosya türü desteklenmiyor. Excel (xlsx), CSV, XML, TXT, PDF veya fotoğraf kullanın.';

  @override
  String get camFileReadFail => 'Dosya okunamadı.';

  @override
  String recvFoundGlobal(String name) {
    return 'NurCRM rehberinde bulundu: «$name»';
  }

  @override
  String get recvAddProduct => 'Ürün ekle';

  @override
  String recvLooksLike(String name) {
    return '«$name» ürününüze benziyor';
  }

  @override
  String get recvBindCode => 'Barkodu bağla';

  @override
  String recvTypo(String name, String stored, String code) {
    return '«$name» kartındaki barkodda yazım hatası: kayıtlı $stored, doğrusu $code';
  }

  @override
  String get recvFixCode => 'Düzelt';

  @override
  String recvBound(String name) {
    return 'Barkod «$name» ile bağlandı';
  }

  @override
  String get recvFixed => 'Barkod düzeltildi';

  @override
  String get recvOffline => 'Sunucu yanıt vermedi';

  @override
  String recvOfflineHint(String code) {
    return '$code · kontrol edilemedi: sunucuyla bağlantı yok. Bu ürünün olmadığı anlamına gelmez — ağ gelince tekrar kontrol edin';
  }

  @override
  String get recvRetry => 'Tekrar kontrol et';

  @override
  String get recvNoRight =>
      'Eklemek, bağlamak veya düzeltmek için «Depo» yetkisi gerekir.';

  @override
  String recvSearching(String code) {
    return '$code sunucuda ve rehberde aranıyor…';
  }

  @override
  String get pkTitle => 'Paketler / adet satışı';

  @override
  String get pkSwitch => 'Paketten adet adet sat';

  @override
  String get pkSwitchHint =>
      'Örneğin sigara paketi veya 6\'lı su paketi: paket olarak da adet olarak da satılabilir. Stok paket olarak tutulur.';

  @override
  String get pkName => 'Paket adı';

  @override
  String get pkNameHint => 'Paket, blok, kutu';

  @override
  String get pkQty => 'Paketteki adet';

  @override
  String pkPackPrice(String price) {
    return 'Paket fiyatı: $price som (yukarıdaki satış fiyatı)';
  }

  @override
  String get pkPiecePrice => 'Adet fiyatı';

  @override
  String get pkAuto => 'Oto';

  @override
  String get pkAutoTip => 'Yeniden hesapla: paket fiyatı ÷ adet';

  @override
  String pkMarkup(int n) {
    return 'Adet kârı: $n %';
  }

  @override
  String pkBelowCost(String cost) {
    return 'Adet alış fiyatından ucuz ($cost som)';
  }

  @override
  String get pkQtyBad => 'Paketteki adet en az 2 olan tam sayı olmalı';

  @override
  String get pkPieceBad => 'Adet fiyatını girin';

  @override
  String pkMismatch(String qty, String piece, String sum, String pack) {
    return '$qty adet × $piece som = $sum som, ama paket $pack som — fark %5\'ten fazla. Böyle kaydedilsin mi?';
  }

  @override
  String get pkMismatchTitle => 'Adet ve paket fiyatları uyuşmuyor';

  @override
  String get pkWeightBlocked =>
      'Tartılan ürün (kg) paketten adet olarak satılamaz.';

  @override
  String get pkMulti =>
      'Ürünün birden çok paketi var — web sitesinden veya kasadan düzenleyin.';

  @override
  String get pkQuick => 'Hızlı';

  @override
  String get pkWordPack => 'Paket';

  @override
  String get pkWordPackage => 'Ambalaj';

  @override
  String get pkWordCrate => 'Kasa';

  @override
  String get pkWordBlock => 'Blok';

  @override
  String get pkWordBox => 'Kutu';

  @override
  String get pkPcs => 'adet';

  @override
  String get pkChoiceTitle => 'Nasıl satılsın?';

  @override
  String get pkChoicePiece => 'Adet';

  @override
  String pkChoiceStock(String stock) {
    return 'Stok: $stock';
  }

  @override
  String pkLinePiece(String name) {
    return '«$name» içinden adet';
  }

  @override
  String get pkQtyInPacks =>
      'Miktar paket olarak girilir: 12, 12 paket demektir; adetler bunlardan satılır.';

  @override
  String get pkPackShort => 'paket';

  @override
  String get pkNoPackId =>
      'Paket henüz sunucuda kayıtlı değil — önce kataloğu yenileyin.';

  @override
  String get camNotThis => 'Bu ürün değil';

  @override
  String get camNotThisDone => 'Hatırlanan ad silindi — ürünü yeniden seçin.';

  @override
  String get camAliasesTitle => 'Hatırlanan adlar:';

  @override
  String get camAliasForget => 'Adı unut';

  @override
  String get invDupPostedNow =>
      'Bu fatura daha önce işlendi (bu telefonda veya kasada). Girişi tekrar işlerseniz stok ve tedarikçi borcu iki katına çıkar.';

  @override
  String get invSupOtherDoc =>
      'Bu girişte zaten başka bir tedarikçinin faturası var. Önce onu işleyin, sonra bunu yükleyin.';

  @override
  String get invSupConflictTitle => 'Bu giriş kimin?';

  @override
  String invSupConflictBody(String doc, String keep) {
    return 'Fatura: $doc. Girişte seçili: $keep. Giriş ve borç tek tedarikçiye yazılır — seçin.';
  }

  @override
  String invSupConflictKeep(String name) {
    return 'Kalsın: $name';
  }

  @override
  String invSupConflictDoc(String name) {
    return 'Faturadan: $name';
  }

  @override
  String recvCostAvg(int n) {
    return 'Alış fiyatı miktara göre ortalama olarak yeniden hesaplandı, kalem: $n';
  }

  @override
  String invPackWarn(String unit, String name, String pu) {
    return 'Faturada «$unit» bir pakettir, ürün «$name» ise «$pu» ile sayılır. Nasıl kabul edileceğini seçin: aksi halde paketler stoğa paket fiyatıyla adet olarak girer.';
  }

  @override
  String get invPackSize => 'Paketteki adet';

  @override
  String get invPackToPieces => 'Adede çevir';

  @override
  String get invPackAsIs => 'Olduğu gibi kabul et';

  @override
  String get invPackBad =>
      'Pakette kaç adet olduğunu yazın: 2 veya daha büyük tam sayı.';

  @override
  String invPackDonePieces(int n, String qty, String cost) {
    return '1 paket = $n adet → $qty adet, $cost som';
  }

  @override
  String invPackDoneAsIs(String qty, String unit, String cost) {
    return 'Olduğu gibi kabul edildi: stok $qty $unit artar, alış $cost som / $unit';
  }

  @override
  String get invPackChange => 'Değiştir';

  @override
  String get pieceSaleMode => 'Paketten adet sat';

  @override
  String get pieceSaleModeSub =>
      'Sunucu adet yerine tüm paketleri düşüyorsa kapatın. O zaman bu ürün yalnızca paket olarak satılır.';

  @override
  String get pieceSaleTesterWarn =>
      'Test: paketten adet satışı henüz sunucu tarafından doğrulanmadı. Ödemeden sonra ürün stoğunu kontrol edin.';

  @override
  String pieceStockMismatch(String list) {
    return 'Adet satışından sonra sunucudaki stok tutmadı: $list. Ürün stoğunu kontrol edip yöneticiye bildirin.';
  }

  @override
  String get klScStale => 'Kodun süresi doldu — tekrar tarayın';

  @override
  String get klScBusy => 'Ödeme sürüyor — bittikten sonra tarayın';

  @override
  String invCurrencyOk(String cur) {
    return 'Fiyatlar $cur cinsinden, giriş ise som ile tutulur. Olduğu gibi ekle (1 $cur = 1 som) — tutarları kontrol ettim';
  }

  @override
  String get invGrossOnly =>
      'Dosyada yalnızca KDV\'li fiyatlar var. Alış fiyatı satırın oranına göre KDV\'siz hesaplandı (oran yoksa KDV\'li fiyat alındı). Kontrol edin.';

  @override
  String invUnitCheck(String inv, String item) {
    return 'Kontrol edin · birim: faturada «$inv», üründe «$item»';
  }

  @override
  String get empAdd => 'Yeni çalışan';

  @override
  String get empCard => 'Çalışan kartı';

  @override
  String get empSectionData => 'Çalışan bilgileri';

  @override
  String get empSectionRights => 'Erişim hakları';

  @override
  String get empFirstName => 'Ad';

  @override
  String get empLastName => 'Soyad';

  @override
  String get empMiddleName => 'Baba adı';

  @override
  String get empEmail => 'E-posta (giriş adı)';

  @override
  String get empPhone => 'Telefon';

  @override
  String get empTrack => 'Çalışan numarası';

  @override
  String get empRole => 'Görev';

  @override
  String get empBirth => 'Doğum tarihi';

  @override
  String get empHire => 'İşe giriş tarihi';

  @override
  String get empAddress => 'Adres';

  @override
  String get empComment => 'Yorum';

  @override
  String get empClearDate => 'Tarihi temizle';

  @override
  String get empRequired => 'Bu alanı doldurun';

  @override
  String get empEmailBad => 'E-postayı tam girin, örn. aibek@mail.kg';

  @override
  String get empPhoneBad => 'Telefon: 9 ila 15 rakam, başında + olabilir';

  @override
  String get empSaved => 'Çalışan kaydedildi.';

  @override
  String get empCreated => 'Çalışan eklendi.';

  @override
  String get empNothingChanged => 'Hiçbir şey değişmedi.';

  @override
  String get empSearch => 'Ara: ad, e-posta, telefon';

  @override
  String get empFilterActive => 'Çalışıyor';

  @override
  String get empFilterDismissed => 'Ayrıldı';

  @override
  String get empDismissedTag => 'ayrıldı';

  @override
  String empCount(int n) {
    return 'Çalışan sayısı: $n';
  }

  @override
  String get empNothingFound => 'Kimse bulunamadı.';

  @override
  String get empDismiss => 'İşten çıkar';

  @override
  String get empRestore => 'Geri al';

  @override
  String empDismissAsk(String name) {
    return '$name işten çıkarılsın mı? Artık giriş yapamaz. Satışlar ve vardiyalar saklanır.';
  }

  @override
  String empRestoreAsk(String name) {
    return '$name geri alınsın mı? Tekrar giriş yapabilir.';
  }

  @override
  String get empDismissedDone => 'Çalışan işten çıkarıldı.';

  @override
  String get empRestoredDone => 'Çalışan geri alındı.';

  @override
  String get empDismissStill =>
      'Sunucu isteği kabul etti ama çalışan listede kaldı. app.nurcrm.kg sitesinden silin.';

  @override
  String get empResetPwd => 'Şifreyi sıfırla';

  @override
  String empResetAsk(String name) {
    return '$name şifresi sıfırlansın mı? Eski şifre çalışmaz, yenisi bir kez gösterilir.';
  }

  @override
  String get empPasswordTitle => 'Çalışan şifresi';

  @override
  String empPasswordNote(String email) {
    return 'Giriş adı: $email. Şifre yalnızca bir kez gösterilir; şimdi çalışana verin.';
  }

  @override
  String get empCopy => 'Şifreyi kopyala';

  @override
  String get empCopied => 'Kopyalandı.';

  @override
  String get empFeatureMissing => 'Sunucu bu işlemi henüz desteklemiyor.';

  @override
  String get empListDenied =>
      '«Çalışanlar» yetkisi yok; liste kullanılamıyor. Sahibine başvurun.';

  @override
  String get empErrBad =>
      'Sunucu verileri kabul etmedi. Alanları kontrol edin.';

  @override
  String get empErrEmail => 'Bu e-posta kullanımda veya geçersiz.';

  @override
  String get empErr403 => 'Bu işlem için yetkiniz yok. Sahibine başvurun.';

  @override
  String get empErr404 => 'Çalışan sunucuda bulunamadı; listeyi yenileyin.';

  @override
  String get empErr409 =>
      'Bu çalışan zaten var veya veriler değişti. Listeyi yenileyin.';

  @override
  String get empErr429 =>
      'Çok fazla istek. Bir dakika bekleyip tekrar deneyin.';

  @override
  String get empErr5xx =>
      'Sunucu hatası. Hiçbir şey değişmedi; daha sonra deneyin.';

  @override
  String get rightUsePos => 'Kasada çalışma';

  @override
  String get rightSalaryView => 'Maaş: görüntüleme';

  @override
  String get rightSalaryEdit => 'Maaş: ödeme';

  @override
  String get rightEmployeesView => 'Çalışanlar: görüntüleme';

  @override
  String get rightEmployeesEdit => 'Çalışanlar: düzenleme';

  @override
  String get rightsReadOnly =>
      'Haklar yalnızca görüntülenir; sahibi veya «Ayarlar» yetkisi olan düzenler.';

  @override
  String get unitNamePcs => 'Adet';

  @override
  String get unitNameKg => 'Kilogram';

  @override
  String get unitNameG => 'Gram';

  @override
  String get unitNameL => 'Litre';

  @override
  String get unitNameMl => 'Mililitre';

  @override
  String get unitNameM => 'Metre';

  @override
  String get unitNamePack => 'Paket';

  @override
  String get unitNamePair => 'Çift';

  @override
  String get unitNameSet => 'Takım';

  @override
  String get unitCustom => 'Özel';

  @override
  String get unitCustomTitle => 'Özel birim';

  @override
  String get unitCustomHint => 'ör. rulo, şişe';

  @override
  String unitHintFrac(String name) {
    return '$name: ondalıklı miktar olabilir, ör. 0,5';
  }

  @override
  String unitHintWhole(String name) {
    return '$name: yalnızca tam sayı';
  }

  @override
  String get unitHintCustom => 'Özel birim: miktar ondalıklı olabilir';

  @override
  String nuQtyWhole(String unit, String qty) {
    return '«$unit» için miktar tam sayı olmalı (şu an $qty). kg, l, m… seçin veya tam sayı yazın.';
  }

  @override
  String get nuQtyNegative => 'Miktar sıfırdan küçük olamaz.';

  @override
  String get nuPriceNeed => 'Satış fiyatını girin';

  @override
  String get bkHintUnits =>
      'Birim: шт, кг, г, л, мл, м, упак, пара, компл (adet, litre, pcs, kg, l, dona… da anlaşılır). Fiyat ve miktar ondalıklı olabilir: 12,75; 0,5.';

  @override
  String get bkErrName => 'ad yok';

  @override
  String get bkErrPrice => 'satış fiyatını girin';

  @override
  String bkErrUnit(String unit) {
    return '«$unit» birimi tanınmadı — шт, кг, л… seçin';
  }

  @override
  String bkErrQtyWhole(String qty, String unit) {
    return '«$unit» için $qty miktarı tam sayı olmalı';
  }

  @override
  String get bkErrQtyNeg => 'miktar sıfırdan küçük';

  @override
  String get bkWarnQty => 'miktar yok — stok 0 olacak';

  @override
  String get bkSetUnit => 'Birim ayarla';

  @override
  String get bkSetPrice => 'Fiyat ayarla';

  @override
  String get bkSetQty => 'Miktar ayarla';

  @override
  String get bkSelectAll => 'Tümünü seç';

  @override
  String get bkSelectBad => 'Hatalılar';

  @override
  String get bkSelectNone => 'Seçimi kaldır';

  @override
  String bkSelectedN(int n) {
    return 'Seçilen satır: $n';
  }

  @override
  String get bkSelectFirst =>
      'Birçok satıra birden uygulamak için satırları işaretleyin.';

  @override
  String bkApplyTo(int n) {
    return '$n satıra uygula';
  }

  @override
  String get bkEditRow => 'Ürün satırı';

  @override
  String bkResult(int a, int b) {
    return 'Tamam $a, hatalı $b';
  }

  @override
  String get barcodeDigitsHint => 'Yalnızca rakam, 4 ile 14 arası';

  @override
  String get barcodeBadLen => 'Barkod 4 ile 14 rakam olmalı, harf olmaz';

  @override
  String get infK => 'bin';

  @override
  String get infM => 'Mn';

  @override
  String get infB => 'Mr';

  @override
  String get infNoData => 'Bu dönem için veri yok';

  @override
  String get infNoDataHint => 'Başka bir dönem seçin veya satış yapın';

  @override
  String infUpdatedAt(String time) {
    return 'Güncellendi $time';
  }

  @override
  String get infCompare => 'Önceki dönemle karşılaştır';

  @override
  String get infPeriodCustom => 'Özel';

  @override
  String get infVsYesterday => 'düne göre';

  @override
  String get infVsPrevWeek => 'geçen haftaya göre';

  @override
  String get infVsPrevMonth => 'geçen aya göre';

  @override
  String get infVsPrevPeriod => 'önceki döneme göre';

  @override
  String infDeltaUpSem(String pct, String vs) {
    return '%$pct yüksek, $vs';
  }

  @override
  String infDeltaDownSem(String pct, String vs) {
    return '%$pct düşük, $vs';
  }

  @override
  String infDeltaSameSem(String vs) {
    return 'Değişiklik yok, $vs';
  }

  @override
  String get infDeltaNew => 'yeni';

  @override
  String get infOther => 'Diğer';

  @override
  String get infShare => 'Pay';

  @override
  String infDescEmpty(String name) {
    return '$name: veri yok';
  }

  @override
  String infDescOne(String name, String label, String value, String unit) {
    return '$name: $label — $value $unit';
  }

  @override
  String infDescBars(
    String name,
    String max,
    String unit,
    String maxLabel,
    String min,
    String minLabel,
    String total,
  ) {
    return '$name: en yüksek $max $unit ($maxLabel), en düşük $min $unit ($minLabel), toplam $total $unit';
  }

  @override
  String get infHowCalc => 'Nasıl hesaplandı';

  @override
  String get infHowRevenue =>
      'Ciro, dönemdeki «ödendi» ve «kısmi iade» durumundaki fişlerin toplamıdır; bilgisayardaki program ve sitedeki gibi. Veresiye ve iptal edilen fişler dahil değildir.';

  @override
  String get infHowChecks =>
      'Fişler — dönemdeki ödenmiş fiş sayısı (kısmi iade olanlar da).';

  @override
  String get infHowAvg => 'Ortalama fiş = ciro ÷ dönemdeki fiş sayısı.';

  @override
  String get infHowProfit =>
      'Kâr = ciro − satılan ürünlerin alış maliyeti (sunucunun brüt kârı). Mağaza giderleri dahil değildir.';

  @override
  String get infHowShiftCash =>
      'Kasada olması gereken = açılış nakdi + nakit satışlar + nakit borç ödemeleri + girişler − nakit iadeler − çıkışlar. Rakamı sunucu verir.';

  @override
  String get infHowDebts =>
      'Borçlar — müşterilerin şu anda mağazaya borçlu olduğu tutar (sunucudaki borçlu listesi).';

  @override
  String get infHowLow =>
      'Azalıyor — stoğu 10\'un altında veya ürün için belirlenen asgari stoğu aşmayan ürünler (hizmetler hariç).';

  @override
  String get infHowPayments =>
      'Ödeme yöntemleri — cironun ne kadarı nakit, kart, havale ve veresiye geldi; yüzdeler tüm yöntemlerin toplamına göredir.';

  @override
  String get infHowTop =>
      'En çok satanlar — dönemde en yüksek ciro getiren ürünler; çubuk, en iyi ürüne oranıdır.';

  @override
  String get scanModeLabel => 'Mod';

  @override
  String get scanModeTitle => 'Tarayıcı modu';

  @override
  String scanModeA11y(String mode) {
    return 'Tarayıcı modu: $mode. Değiştirmek için dokunun';
  }

  @override
  String get scanModeSaleSub => 'Tarayın — ürün doğrudan fişe girer';

  @override
  String get scanModeLookSub => 'Barkodsuz, fotoğraftan ürünü tanıma';

  @override
  String get scanModeWeighSub => 'Tartılan ürün: ağırlık tartı ekranından';

  @override
  String get scanModeReceiveSub => 'Malı depoya kabul et';

  @override
  String get scanModeKassaSub => 'Barkodlar Wi-Fi ile kasaya gider';

  @override
  String get infNoDelta => '— yok';

  @override
  String get infNoCompare => '— karşılaştırma yok';

  @override
  String get infCompareShort => 'Karşılaştır';

  @override
  String get infLoadFailedTitle => 'Yüklenemedi';

  @override
  String infLoadFailedAt(String time) {
    return 'Sunucuyla bağlantı yok. $time tarihli veriler gösteriliyor.';
  }

  @override
  String get infLoadFailedNoData => 'Sunucuyla bağlantı yok.';

  @override
  String get infTapHint => 'Ayrıntı için çubuğa dokunun';

  @override
  String get infTapRingHint => 'Ayrıntı için dilime dokunun';

  @override
  String get infPrevBar => 'Önceki dönem';

  @override
  String infOfPeriod(String pct) {
    return 'dönemin %$pct\'i';
  }

  @override
  String get infHoursNote =>
      'Saatlik ciro: sunucu henüz saatlik dökümü vermiyor — bölüm daha sonra eklenecek.';

  @override
  String get infExpensesNote =>
      'Mağaza giderleri sunucu raporunda yok — ciro, maliyet ve kâr gösteriliyor.';

  @override
  String get infCost => 'Maliyet';

  @override
  String infMargin(String pct) {
    return 'Kâr marjı %$pct';
  }

  @override
  String get infRevenueCostProfit => 'Ciro, maliyet ve kâr';

  @override
  String get infDebtConcTitle => 'En çok borcu olanlar';

  @override
  String infDebtConcLine(String pct) {
    return 'En büyük üç borçlu toplamın %$pct\'ini oluşturuyor';
  }

  @override
  String get infDebtAgeNote =>
      'Borç yaşı: sunucu borç tarihlerini göndermiyor — borçlulara göre yoğunlaşma gösteriliyor.';

  @override
  String get infStockTitle => 'Stok durumu';

  @override
  String get infStockOut => 'Stokta yok';

  @override
  String get infStockLow => 'Azalıyor';

  @override
  String get infStockOk => 'Yeterli';

  @override
  String get infPaidWith => 'Ödeme şekli';

  @override
  String get infTotalWord => 'Toplam';

  @override
  String get infShiftNoSales => 'Vardiyada henüz satış yok';

  @override
  String get infHowTitle => 'Bu nasıl hesaplandı';

  @override
  String get infRangePick => 'Tarih seç';

  @override
  String get apiSaleAlreadyPosted =>
      'Sunucu bu fişi zaten işledi (anahtar aynı) — “Fişler” bölümünden kontrol edin.';

  @override
  String get apiAuditStale =>
      'Sayım zamanında işlenmedi — stok değişmiş olabilir. Yeniden sayın (belge taslak olarak kaldı).';

  @override
  String get priceChangedTitle => 'Fiyat değişti';

  @override
  String priceChangedLine(String name, String oldPrice, String newPrice) {
    return '$name: $oldPrice → $newPrice som';
  }

  @override
  String get priceChangedNote =>
      'Satış KAYDEDİLMEDİ. Fişteki fiyatlar güncellendi — yeni tutarı kontrol edip “Öde”ye tekrar basın.';

  @override
  String get priceMaybeStale =>
      'Bağlantı yok — fişteki fiyat güncel olmayabilir.';

  @override
  String get apiWifiPortal =>
      'Wi-Fi giriş sayfasını açın (mağaza ağı giriş istiyor) ve tekrar deneyin.';

  @override
  String get apiBadResponse =>
      'Sunucu beklenmedik bir yanıt verdi. Daha sonra tekrar deneyin.';

  @override
  String get linkOffline => 'Sunucuyla bağlantı yok';

  @override
  String linkOfflineSince(String time) {
    return 'Bağlantı yok · veriler $time itibarıyla';
  }

  @override
  String dataAsOf(String time) {
    return 'Veriler $time itibarıyla';
  }

  @override
  String get noDataOffline => 'Veri yok — sunucuyla bağlantı yok';

  @override
  String unsentOnPhone(int n) {
    return 'Telefondan gönderilmeyen: $n';
  }

  @override
  String listCachedAt(String time) {
    return '$time tarihli kayıtlı liste gösteriliyor.';
  }

  @override
  String get auditError => 'Hata';

  @override
  String stockAsOf(String time) {
    return 'Stok $time itibarıyla';
  }

  @override
  String accountLoading(int done, int total) {
    return 'Hesap verileri yükleniyor… $done/$total';
  }

  @override
  String get accountLoadFailed =>
      'Hesap verileri tam yüklenemedi (bağlantı yok veya sunucu yanıt vermedi).';

  @override
  String get accountDataNotLoaded => 'Bu hesabın verileri henüz yüklenmedi';

  @override
  String get logoutSendNow => 'Şimdi gönder';

  @override
  String guardUnsent(int n, String sum) {
    return 'Gönderilmemiş satışlar ve işlemler var: $n, $sum som. Gönderilene kadar çıkış yapılamaz.';
  }

  @override
  String get guardSending => 'Gönderiliyor…';

  @override
  String get guardWaitConnection =>
      'Sunucuyla bağlantı yok. Bağlantıyı bekleyip «Şimdi gönder»e tekrar dokunun veya satışları dosyaya aktarın.';

  @override
  String guardSendLeft(int n, String error) {
    return 'Hepsi gönderilemedi: $n kaldı. $error';
  }

  @override
  String get guardExport => 'Dosyaya aktar ve çık';

  @override
  String get guardExportWarn =>
      'Dosya fiş verilerini (ürünler, tutarlar) içerecek. Güvenli bir yerde saklayın. Çıkıştan sonra telefonda bu dosya dışında hiçbir şey kalmaz.';

  @override
  String guardExported(String path) {
    return 'Dosya kaydedildi: $path. Satışları geri yüklemek için sahibine veya yöneticiye gönderin.';
  }

  @override
  String guardExportFailed(String error) {
    return 'Dosya kaydedilemedi: $error. Çıkış iptal edildi, satışlar yerinde.';
  }

  @override
  String get guardDiscard => 'Göndermeden ÇIK';

  @override
  String get guardDiscardWord => 'SİL';

  @override
  String guardDiscardWarn(String word) {
    return 'Gönderilmeyen satışlar GERİ ALINAMAYACAK şekilde KAYBOLUR. Onaylamak için «$word» sözcüğünü yazın.';
  }

  @override
  String get guardDiscardField => 'Onay sözcüğü';

  @override
  String guardForeign(String account, int n, String sum) {
    return 'Telefonda başka bir hesabın ($account) gönderilmemiş satışları kaldı: $n, $sum som. Başka hesapla girmek için bunları dosyaya aktarmanız veya silmeniz gerekir. Ya da önceki hesapla girip gönderin.';
  }

  @override
  String get close => 'Kapat';

  @override
  String revCostLine(String cost) {
    return 'Alış: $cost';
  }

  @override
  String get revNoCost => 'Alış fiyatı yok';

  @override
  String revDiffAmount(String amount) {
    return 'Fark tutarı: $amount';
  }

  @override
  String get revStarNote =>
      '* — ürünün alış fiyatı yok, tutar satış fiyatıyla hesaplandı.';

  @override
  String revShortageLine(String qty, String cost, String sale) {
    return 'Eksik: $qty adet · −$cost som (alış fiyatıyla) · −$sale som (satış fiyatıyla)';
  }

  @override
  String revSurplusLine(String qty, String cost, String sale) {
    return 'Fazla: $qty adet · +$cost som (alış fiyatıyla) · +$sale som (satış fiyatıyla)';
  }

  @override
  String revNetLine(String amount) {
    return 'Net sonuç: $amount som (alış fiyatıyla)';
  }

  @override
  String revNoCostWarn(int n) {
    return '⚠ Alış fiyatı olmayan ürün: $n';
  }

  @override
  String revNoCostTip(String short, String surplus) {
    return 'Bu ürünlerin alış fiyatı yok: «alış fiyatıyla» toplamlara dahil değil. Satış fiyatıyla farkları: eksik −$short som, fazla +$surplus som. Listede tutarları «*» ile işaretli.';
  }

  @override
  String revTopShortages(int n) {
    return 'En büyük $n eksik';
  }

  @override
  String revAllDiffs(int n) {
    return 'Tüm farklar: $n';
  }

  @override
  String get pbTitle => 'Girişler ve partiler';

  @override
  String get pbTotalReceived => 'Toplam alınan';

  @override
  String get pbAvgCost => 'Ortalama alış';

  @override
  String get pbLastCost => 'Son alış';

  @override
  String get pbLastSupplier => 'Son tedarikçi';

  @override
  String pbCount(int n) {
    return 'Giriş sayısı: $n';
  }

  @override
  String get pbPartial =>
      'Toplamlar yalnızca yüklenen girişleri kapsar. Kalanını yüklemek için aşağı kaydırın.';

  @override
  String get pbSearchHint => 'Tedarikçi veya giriş no';

  @override
  String get pbSearchHintNo => 'Giriş no';

  @override
  String get pbWeek => 'Hafta';

  @override
  String get pbMonth => 'Ay';

  @override
  String get pbYear => 'Yıl';

  @override
  String get pbAllTime => 'Tüm zaman';

  @override
  String get pbInvoice => 'İrsaliye';

  @override
  String pbNumber(String no) {
    return 'No $no';
  }

  @override
  String pbCostLine(String cost) {
    return 'Alış: $cost som';
  }

  @override
  String pbSumLine(String sum) {
    return 'Tutar: $sum som';
  }

  @override
  String pbReceivedBy(String name) {
    return 'Teslim alan: $name';
  }

  @override
  String pbPayLine(String method) {
    return 'Ödeme: $method';
  }

  @override
  String get pbPayCash => 'Nakit';

  @override
  String get pbPayDebt => 'Borç';

  @override
  String get pbPayPrepay => 'Ön ödeme';

  @override
  String pbRemainLine(String qty, String unit) {
    return 'Partide kalan ≈ $qty $unit (tahmini)';
  }

  @override
  String pbRemainTip(String stock, String unit) {
    return 'FIFO kuralına (ilk giren ilk çıkar) göre tahmindir: ürünün mevcut stoku ($stock $unit) en yeni girişlerden başlayarak dağıtılır. Sunucu her partinin kalanını saklamaz, bu yüzden rakam yaklaşıktır.';
  }

  @override
  String pbReturned(String qty, String unit) {
    return 'Tedarikçiye iade: $qty $unit';
  }

  @override
  String get pbEmpty => 'Bu ürünün girişi bulunamadı';

  @override
  String get pbEmptySearch => 'Aramada sonuç yok';

  @override
  String pbDataFrom(String time) {
    return 'Bağlantı yok. Veriler $time itibarıyla';
  }

  @override
  String get pbLoadingMore => 'Daha fazla yükleniyor…';

  @override
  String get pbEnd => 'Başka giriş yok';

  @override
  String get pbToTop => 'Başa dön';

  @override
  String pbLoadError(String error) {
    return 'Yüklenemedi: $error';
  }

  @override
  String get pbDocTitle => 'Giriş irsaliyesi';

  @override
  String get pbDocLines => 'Giriş kalemleri';

  @override
  String pbDocTotal(String sum) {
    return 'Toplam: $sum som';
  }

  @override
  String get pbThisProduct => 'bu ürün';

  @override
  String get pbOpenFile => 'Dosyayı aç';

  @override
  String get pbNoFile => 'Orijinal dosya kaydedilmemiş';

  @override
  String get pbFileError => 'Dosya açılamadı';

  @override
  String get pbSupplier => 'Tedarikçi';

  @override
  String get pbCall => 'Ara';

  @override
  String get pbWhatsApp => 'WhatsApp';

  @override
  String get pbNoPhone => 'Telefon belirtilmemiş';

  @override
  String get shopModeTitle => 'Mağaza modu';

  @override
  String get shopModeSub =>
      'Kasadaki «Mağaza türü» gibi. Satış ve katalog görünümü moda göre değişir';

  @override
  String get shopModeGrocery => 'Market (gıda)';

  @override
  String get shopModeGrocerySub => 'Teraziler ve tartılı ürünler, hızlı satış';

  @override
  String get shopModeClothing => 'Giyim ve ayakkabı';

  @override
  String get shopModeClothingSub =>
      'Satışta beden ve renk, beden barkodu, beden başına stok';

  @override
  String get shopModeServices => 'Hizmetler';

  @override
  String get shopModeServicesSub => 'Salon, tamir, kiralama: stoksuz hizmetler';

  @override
  String get shopModeHardware => 'Hırdavat ve yapı malzemeleri';

  @override
  String get shopModeHardwareSub => 'Metre, kilogram, torba ve kutu';

  @override
  String shopModeOn(String name) {
    return '«$name» modu açık';
  }

  @override
  String get shopModeSavedAll =>
      'Tüm şirket için kaydedildi: kasalar ve telefonlar bir sonraki girişte değişir.';

  @override
  String get shopModePhoneOnly =>
      'Yalnızca bu telefonda: tüm şirket için modu sahibi değiştirir.';

  @override
  String get clothingHintTitle => 'Katalogda beden ve renkli ürünler var';

  @override
  String get clothingHintAsk =>
      '«Giyim» modu açılsın mı? Bedenler karolarda ve taramada görünür.';

  @override
  String get clothingHintYes => 'Aç';

  @override
  String get clothingHintNo => 'Gerek yok';

  @override
  String variantsTile(int n) {
    return '$n beden/renk';
  }

  @override
  String variantPickLeft(String qty) {
    return 'kalan $qty';
  }

  @override
  String variantPickInCheck(String qty) {
    return 'Fişte: $qty';
  }

  @override
  String get variantPickNone => 'Stokta yok';

  @override
  String get variantPickAllOut => 'Bu ürünün tüm bedenleri tükendi.';

  @override
  String get variantPickUpdating => 'Stok güncelleniyor…';

  @override
  String get variantPickStale => 'Stok telefondan — bağlantı yok';

  @override
  String variantNoMore(String qty) {
    return 'Daha yok: bu bedenin stoku $qty';
  }

  @override
  String get variantLoadFailed =>
      'Ürün bedenleri yüklenemedi — bağlantı yok. İnternet gelince tekrar deneyin.';

  @override
  String variantScanOut(String label) {
    return '$label: stokta yok';
  }

  @override
  String variantScanInactive(String label) {
    return '$label: beden kapalı';
  }

  @override
  String get variantInactiveHidden => 'Kapalı bedenler gösterilmez.';

  @override
  String catalogLoadingProgress(int done, int total) {
    return 'Katalog yükleniyor… $done / $total';
  }

  @override
  String catalogLoadingNoTotal(int done) {
    return 'Katalog yükleniyor… $done';
  }

  @override
  String catalogIncomplete(int done, int total) {
    return '$total üründen $done yüklendi — kataloğun bir kısmı henüz telefonda değil. Yükleme kendiliğinden devam eder; “Kataloğu yenile”ye dokunabilirsiniz.';
  }

  @override
  String get catalogIncompleteNoTotal =>
      'Katalog tam yüklenmedi. Yükleme kendiliğinden devam eder; “Kataloğu yenile”ye dokunabilirsiniz.';

  @override
  String get catalogRefresh => 'Kataloğu yenile';

  @override
  String catalogRefreshed(int n) {
    return 'Katalog güncellendi: $n ürün';
  }

  @override
  String get stockScanBtn => 'Barkod tarayıcı';

  @override
  String get stockPhotoBtn => 'Fotoğrafla ara';

  @override
  String get stockScanHint =>
      'Ürünün barkoduna veya QR koduna doğrultun — aramaya yazılır';

  @override
  String stockScanFound(String code, String name) {
    return '$code koduyla bulundu: $name';
  }

  @override
  String get stockPhotoTitle => 'Depodaki benzer ürünler';

  @override
  String get stockPhotoHint => 'Bir ürün seçin — depo listesinde görünür';

  @override
  String get stockPhotoNone =>
      'Fotoğrafa benzer bir ürün depoda bulunamadı. Daha yakından çekin veya ürünü adıyla arayın.';

  @override
  String get stockPhotoOffline =>
      'Bağlantı yok — fotoğrafla arama internet gerektirir. Ürünü adı veya barkoduyla arayın.';

  @override
  String stockCountShown(int shown, int total) {
    return '$total üründen $shown gösteriliyor';
  }

  @override
  String stockCountAll(int total) {
    return 'Ürünler: $total';
  }

  @override
  String get shopModeNotChosen => 'Seçilmedi';

  @override
  String get shopModeChoose => 'Mağaza modunu seç';

  @override
  String get shopSearchGrocery => 'Ad, barkod, PLU';

  @override
  String get shopSearchClothing => 'Ad, beden kodu';

  @override
  String get shopSearchServices => 'Hizmet adı';

  @override
  String get shopSearchHardware => 'Ad, makale';

  @override
  String get shopEmptyGrocery =>
      'Bulunamadı. Tartılı ürünler adı veya terazi kodu (PLU) ile aranır.';

  @override
  String get shopEmptyClothing =>
      'Bulunamadı. Bedenler ve renkler ürünü açınca veya beden barkodunu okutunca görünür.';

  @override
  String get shopEmptyServices =>
      'Hizmet bulunamadı. Hizmetler sitede veya kasada oluşturulur.';

  @override
  String get shopEmptyHardware =>
      'Bulunamadı. Ad, makale veya barkodla arayın; birimler m, m², paket.';

  @override
  String get tileSizes => 'Bedenler ve renkler';

  @override
  String get tileSizesSub => 'Beden başına stok';

  @override
  String get tileWeighed => 'Tartılı ürünler';

  @override
  String get tileWeighedSub => 'Kg fiyatı, terazi ağırlığı';

  @override
  String get tileExpiry => 'Son kullanma tarihleri';

  @override
  String get tileExpirySub => 'Yakında bozulacaklar';

  @override
  String get tileUnits => 'Metre ve paketler';

  @override
  String get tileUnitsSub => 'Birimler ve setler';

  @override
  String get tileReceive => 'Mal kabul';

  @override
  String get tileReceiveSub => 'Mal kabul et';

  @override
  String get tileStockSub => 'Depo ve stok';

  @override
  String get tileRentalsSub => 'Verme ve iade';

  @override
  String get tileDebtsSub => 'Kim borçlu';

  @override
  String get stockFilterSizes => 'Yalnızca bedenliler';

  @override
  String get stockFilterWeight => 'Yalnızca tartılılar';

  @override
  String get stockFilterExpiry => 'Son kullanma yakın';

  @override
  String get stockFilterUnits => 'Adet değil: m, m², paket';

  @override
  String get stockFilterClear => 'Temizle';

  @override
  String expiryBadge(String date) {
    return '$date tarihine kadar';
  }

  @override
  String expirySoonToast(String name, String date) {
    return '$name: son kullanma $date';
  }

  @override
  String get sizesScreenTitle => 'Bedenler ve renkler';

  @override
  String get sizesEmpty =>
      'Henüz bedenli ürün yok. Satışta ürünü açın veya beden barkodunu okutun — bedenler yüklenir.';

  @override
  String sizesTotal(String qty) {
    return 'Toplam: $qty';
  }

  @override
  String get cardSizesTitle => 'Bedenler ve renkler';

  @override
  String get cardSizesNone => 'Bu ürünün bedenleri henüz yüklenmedi veya yok.';

  @override
  String get cardWeightTitle => 'Tartılı ürün';

  @override
  String cardWeightInfo(String unit, String plu) {
    return '$unit fiyatı. Terazi kodu (PLU): $plu';
  }

  @override
  String get cardNoPlu => 'ayarlı değil';

  @override
  String get cardExpiryTitle => 'Son kullanma tarihi';

  @override
  String get cardExpiryNone => 'Belirtilmemiş (kasada veya sitede girilir)';

  @override
  String get cardUnitTitle => 'Ölçü birimi';

  @override
  String cardUnitInfo(String unit) {
    return 'Satış birimi: $unit';
  }

  @override
  String get recvModeClothing =>
      'Giyim: beden başına stok kasada veya sitede girilir; bedenli ürünlerde burada sayısı görünür.';

  @override
  String get recvModeGrocery =>
      'Gıda: partinin son kullanma tarihini kontrol edin — tarih kasada veya sitede girilir. Tartılı ürün kg ile kabul edilir.';

  @override
  String get recvModeHardware =>
      'Hırdavat: miktar ürünün biriminde (m, m², paket); birim her satırda gösterilir.';

  @override
  String updAvailable(String version) {
    return '$version sürümü mevcut';
  }

  @override
  String get updUpdate => 'Güncelle';

  @override
  String get updLater => 'Sonra';

  @override
  String get updWhatsNew => 'Yenilikler';

  @override
  String get updNoNotes => 'Açıklama yok.';

  @override
  String get updVersionTitle => 'Uygulama sürümü';

  @override
  String updVersionIs(String version) {
    return 'Yüklü: $version';
  }

  @override
  String get updCheck => 'Güncellemeleri kontrol et';

  @override
  String get updChecking => 'Kontrol ediliyor…';

  @override
  String get updUpToDate => 'En son sürüm yüklü';

  @override
  String get updCheckFailed =>
      'Güncellemeler kontrol edilemedi. İnternet bağlantınızı kontrol edin.';

  @override
  String updDownloading(int percent) {
    return 'Güncelleme indiriliyor… $percent%';
  }

  @override
  String get updDownloadFailed =>
      'Güncelleme indirilemedi. İnternet bağlantınızı kontrol edip tekrar deneyin.';

  @override
  String get updCancel => 'İptal';

  @override
  String get updPermTitle => 'Yüklemeye izin verin';

  @override
  String get updPermBody =>
      'NurCRM\'i güncellemek için uygulamanın güncelleme yüklemesine izin verin: açılan ekrandaki anahtarı açın, buraya dönün ve «Güncelle»ye tekrar dokunun.';

  @override
  String get updOpenSettings => 'Ayarları aç';

  @override
  String get prnStalled =>
      'Yazıcı bağlantısı koptu. Fişin basılıp basılmadığını kontrol edin, sonra yeniden yazdırın.';

  @override
  String scaleNoPlu(String plu) {
    return 'Terazi etiketi: PLU $plu olan ürün bulunamadı';
  }

  @override
  String get scaleBindPlu => 'Ürün seçip bu PLU\'yu ata';

  @override
  String scaleBindAsk(String plu, String name) {
    return '\"$name\" ürününe PLU $plu atansın mı?';
  }

  @override
  String get scaleLabelAgain => 'Bu etiket zaten fişte. Tekrar eklensin mi?';

  @override
  String scaleNotWeighed(String name) {
    return 'Bu bir terazi etiketi, ama \"$name\" adetle satılıyor. Eklensin mi?';
  }

  @override
  String get scaleLayoutPick => 'Etiket iki şekilde okunabilir — ürünü seçin';

  @override
  String get aiSlow => 'Yapay zekâ her zamankinden uzun düşünüyor…';

  @override
  String aiElapsed(int s) {
    return '$s sn geçti';
  }

  @override
  String get aiAskOwner => 'Yapay zekâ ayarlanmamış — sahibine sorun';

  @override
  String get prnNotPrinted => 'Fiş yazdırılmadı';

  @override
  String get prnPrintAgain => 'Tekrar yazdır';

  @override
  String prnChecked(int n, int total) {
    return '$total içinden $n kontrol edildi';
  }

  @override
  String get prnLocationOff =>
      'Bu Android\'de Bluetooth yazıcıyı bulmak için Konum\'u açın.';

  @override
  String get clearCheckAsk => 'Geçerli fiş temizlensin mi?';

  @override
  String get qtyReduced => 'Miktar azaltıldı';

  @override
  String heldDeleteAsk(String sum) {
    return '$sum som tutarındaki bekleyen fiş silinsin mi?';
  }

  @override
  String qtySure(String qty) {
    return 'Gerçekten $qty? Bu çok fazla.';
  }

  @override
  String get phoneClockWrong =>
      'Telefonun saati yanlış — ayarlardan tarih ve saati düzeltin. Satışlar sunucu saatiyle yapılır.';

  @override
  String get payWaiting => 'Ödeme işleniyor…';

  @override
  String payShortfall(String total, String rest) {
    return 'Sunucu $total som hesapladı — $rest som daha alın';
  }

  @override
  String closeShiftCartAsk(int n) {
    return 'Fişte $n kalem kaldı. Ne yapılsın?';
  }

  @override
  String syncServerDown(String time, int n) {
    return 'Sunucu $time saatinden beri yanıt vermiyor. Bekleyen satış: $n. Telefon kendisi gönderecek.';
  }

  @override
  String get prnSunmi => 'Dahili Sunmi yazıcı';

  @override
  String get prnSunmiHint =>
      'Fiş Sunmi tarafından yazdırılır, tüm harfler (ң ө ү ş ğ) doğru çıkar. Bluetooth, ağ ve USB kullanılmaz.';

  @override
  String scaleBindOverwrite(String name, String old, String plu) {
    return '«$name» ürününün PLU\'su $old, $plu olacak. PLU $old ile programlanmış teraziler onu bulamaz. Kaydedilsin mi?';
  }

  @override
  String get apiSaleDuplicateLine =>
      'Aynı ürün fişte farklı fiyat veya birimle var: sunucu satırları birleştiremez. Tek fiyat bırakın veya fazla satırı kaldırın.';

  @override
  String get payLinesMerged =>
      'Fişteki aynı satırlar tek satırda birleştirildi.';

  @override
  String get returnMaybeDoneTitle => 'İade zaten yapılmış olabilir';

  @override
  String returnMaybeDoneBody(String time, String sum) {
    return 'Bu fişte önceki denemeden sonra saat $time\'de $sum som tutarında bir iade zaten var. Para iki kez verilmesin diye yeni iade GÖNDERİLMEDİ. «Fişler»de fişin iadelerini kontrol edin; bir iade daha gerekiyorsa fişi yeniden açın.';
  }

  @override
  String payDuplicatePrice(String name) {
    return '«$name» fişte iki fiyatla (perakende ve toptan) yer alıyor. Tek fiyat bırakın veya fazla satırı kaldırın.';
  }

  @override
  String get logoutCartTitle => 'Tamamlanmamış fişle çıkış yapılsın mı?';

  @override
  String logoutCartAsk(int lines, int held) {
    return 'Fişteki kalem: $lines, bekletilen fiş: $held. Çıkışta silinecekler; her satır «Fişten silindi» günlüğüne yazılır.';
  }

  @override
  String get apiForbidden => 'Bu işlem için yetkiniz yok. Sahibine başvurun.';

  @override
  String get apiNotFound =>
      'Bulunamadı — kayıt silinmiş olabilir. Listeyi yenileyin.';

  @override
  String get apiThrottled =>
      'Çok fazla istek. Bir dakika bekleyip tekrar deneyin.';

  @override
  String get apiFieldRequired => 'Zorunlu alanı doldurun.';

  @override
  String get apiNumberInvalid => 'Bir sayı girin.';

  @override
  String get apiAlreadyExists => 'Bu kayıt zaten var.';

  @override
  String get receiptOfflineNote =>
      'Fiş çevrimdışı kaydedildi — sunucuya otomatik gönderilecek';

  @override
  String get recStageCompress => 'Fotoğraf sıkıştırılıyor…';

  @override
  String get recStageReadInvoice => 'İrsaliye okunuyor…';

  @override
  String get recStageMatch => 'Ürünler katalogda aranıyor…';

  @override
  String recStepOf(int n, int total) {
    return 'Adım $n / $total';
  }

  @override
  String get recSlowAsk => 'Uzun sürüyor. Bekleyin veya bir işlem seçin:';

  @override
  String get recManual => 'Elle gir';

  @override
  String get recRetakeCloser => 'Daha yakından çek';

  @override
  String get bindRowTitle => 'Ürünün barkodunu tarayın';

  @override
  String bindRowOf(int n, int total) {
    return 'Ürün $n / $total';
  }

  @override
  String bindTakenDraft(String code, String name) {
    return '$code barkodu bu irsaliyedeki «$name» satırında zaten var.';
  }

  @override
  String bindTakenAskRow(String code, String name) {
    return '$code barkodu katalogda zaten «$name» ürününe ait.\n«Seç» — bu satır «$name» ürünü olur.\n«Bırak» — kod «$name» üründe kalır, bu satır barkodsuz kalır.';
  }

  @override
  String bindUseOwner(String name) {
    return '«$name» seç';
  }

  @override
  String get camNoCode => 'Barkod yok';

  @override
  String get camBindBtn => 'Barkodu tara';

  @override
  String camCodeBound(String code) {
    return 'Barkod $code';
  }

  @override
  String camBindQueueBanner(int n) {
    return 'Barkodsuz: $n';
  }

  @override
  String get camBindQueueBtn => 'Sırayla bağla';

  @override
  String camBindAsk(int n) {
    return 'Barkodsuz kalemler: $n. Sırayla taransın mı?';
  }

  @override
  String get camBindLater => 'Sonra';

  @override
  String get camBindStart => 'Tara';

  @override
  String camBindDone(int n) {
    return 'Barkodlar bağlandı: $n';
  }

  @override
  String get camBindQueuedNote =>
      'Barkod telefona kaydedildi — bağlantı olunca sunucuya gider';

  @override
  String get kindBarcode => 'Ürün barkodu';

  @override
  String get camGroupToggle => 'Tat ve varyantları tek ürüne birleştir';

  @override
  String get camAiCommand => 'Kendi yapay zeka komutunuz';

  @override
  String get camAiCommandHint =>
      'Örneğin: tatları birleştir; birleştirme; marka — Asu';

  @override
  String get camAiSheetTitle => 'İrsaliye için yapay zeka komutu';

  @override
  String get camAiReset => 'Sıfırla';

  @override
  String get camAiNote => 'Komut bu telefonda hesabınız için hatırlanır.';

  @override
  String get camVariantPlain => 'Sade';

  @override
  String get camSplit => 'Ayır';

  @override
  String get camMergeWith => 'Şununla birleştir…';

  @override
  String get camMergePick => 'Hangi ürünle birleştirilsin?';

  @override
  String camMergeAsk(String name, String prices) {
    return '«$name»: varyantların fiyatı farklı ($prices som). Tek ürüne birleştirilsin mi?';
  }

  @override
  String get camMergeYes => 'Birleştir';

  @override
  String get camMergeNo => 'Birleştirme';

  @override
  String camGroupSummary(int n, int m) {
    return 'Ürün: $n, varyant (ek kod): $m';
  }

  @override
  String get camMerged => 'Tek ürüne birleştirildi';

  @override
  String get camSplitDone => 'Ayrıldı';

  @override
  String camVariantsTitle(int n) {
    return 'Varyantlar: $n';
  }

  @override
  String bindTakenServer(String code, String name) {
    return '$code barkodu zaten «$name» ürününde';
  }

  @override
  String get shopModeBazaar => 'Pazar';

  @override
  String get shopModeBazaarSub =>
      'Pazar, konteyner, pavyon: perakende ve toptan';

  @override
  String get shopSearchBazaar => 'Ad, barkod';

  @override
  String get shopEmptyBazaar => 'Bulunamadı. Ad veya barkodla arayın.';

  @override
  String get shopModeAutoparts => 'Oto yedek parça ve aksesuar';

  @override
  String get shopModeAutopartsSub =>
      'Yedek parça, yağ, oto kimya; katalog numarasıyla arama';

  @override
  String get shopSearchAutoparts => 'Ad, katalog numarası, OEM';

  @override
  String get shopEmptyAutoparts =>
      'Bulunamadı. Ad, katalog numarası (OEM, çapraz numara) veya barkodla arayın.';

  @override
  String get recvModeBazaar =>
      'Pazar: ad ve barkodla giriş; miktar adet veya ağırlık.';

  @override
  String get recvModeAutoparts =>
      'Oto yedek parça: ürünü katalog numarasıyla bulun; miktar adet, takım ve çift.';

  @override
  String get loginDeviceKeyRequired =>
      'Bu cihaz tanımlanamadı. NurCRM uygulamasını güncelleyin ve tekrar giriş yapın.';

  @override
  String get deviceSlotTitle => 'Başka bir cihazda zaten giriş var';

  @override
  String get deviceSlotBody =>
      'Başka bir cihazda zaten giriş yapmıştınız. Orada çıkış yapıp burada giriş yapılsın mı?\n\nO cihazdaki oturum kapatılacak.';

  @override
  String get deviceSlotConfirm => 'Orada çık, burada giriş yap';

  @override
  String get pinTitle => 'Sahip veya yönetici PIN\'i';

  @override
  String get pinReturnInfo =>
      'Bu fişin iadesi için sunucu onay istiyor: sahibin veya yöneticinin PIN\'ini girin (giriş şifresi değil).';

  @override
  String get pinFieldLabel => 'PIN';

  @override
  String get pinConfirm => 'Onayla';

  @override
  String get pinInvalid => 'PIN yanlış.';

  @override
  String pinInvalidLeft(int n) {
    return 'PIN yanlış. Kalan deneme: $n.';
  }

  @override
  String get pinLocked =>
      'PIN yanlış denemelerden sonra kilitlendi. Daha sonra tekrar deneyin.';

  @override
  String get pinNotSet =>
      'PIN belirlenmemiş — Ayarlar → Çalışanlar bölümünde belirleyin.';

  @override
  String get pinRequiredText =>
      'Bu işlem sahibin veya yöneticinin PIN\'i ile onaylanmalı. Tekrar deneyin ve PIN\'i girin.';

  @override
  String get klWhyNoWifi =>
      'Telefon Wi-Fi\'ye bağlı değil. Wi-Fi\'yi açın ve kasa bilgisayarıyla aynı ağa bağlanın (mobil veri olmaz).';

  @override
  String klWhyOtherNet(String phone, String kassa) {
    return 'Telefon başka bir Wi-Fi ağında ($phone), kasa ise $kassa adresinde. Telefonu kasayla aynı modemin Wi-Fi\'sine bağlayıp QR\'ı yeniden tarayın.';
  }

  @override
  String get klWhyNoAnswer =>
      'Telefon aynı ağda olmasına rağmen kasa yanıt vermiyor. Çoğu zaman sebep Windows Güvenlik Duvarı\'dır: kasadaki «Telefonu bağla» penceresinde kırmızı bir ipucu çıkar — ağı «Özel» yapın veya NurCRM\'e izin verin. Kasada «Telefonu bağla» penceresi açık olmalı.';

  @override
  String get klWhyRefused =>
      'Kasa bilgisayarı bulundu, ancak telefondan giriş kapalı. Kasada: Ayarlar → «Telefonlardan taramaları kabul et» seçeneğini açın, sonra «Telefonu bağla».';

  @override
  String get klWhyCodeExpired =>
      'Kasa yanıt veriyor, ancak kod uymadı: 5 dakika geçerlidir ve «Yeni kod» ile değişir. Kasada «Yeni kod» düğmesine basıp QR\'ı yeniden tarayın.';

  @override
  String get klQrCloser =>
      'Okunmuyor mu? Telefonu yaklaştırın (15–25 cm), QR kareyi neredeyse doldursun, parlamayı önleyin. Ya da QR\'ın fotoğrafını çekin.';

  @override
  String get klPhotoQr => 'QR\'ın fotoğrafını çek';

  @override
  String get klPhotoQrNone =>
      'Fotoğrafta kasa QR kodu bulunamadı. Daha yakından ve düz çekin.';

  @override
  String get saTitle => 'Depo analizi';

  @override
  String get saDesc =>
      'Depoda kaç ürün var, değeri ne kadar, nelerin bittiği ve nerede fiyat ya da barkod eksik.';

  @override
  String get saPositions => 'Ürünler (kalem)';

  @override
  String get saUnits => 'Depodaki adet';

  @override
  String get saRetail => 'Satış fiyatıyla değer';

  @override
  String get saPurchase => 'Alış fiyatıyla değer';

  @override
  String get saMarkup => 'Stok üzerindeki kâr payı';

  @override
  String get saZero => 'Stokta yok';

  @override
  String get saLow => 'Azalıyor';

  @override
  String get saMinus => 'Eksi stok';

  @override
  String get saNoPrice => 'Fiyatsız';

  @override
  String get saNoCode => 'Barkodsuz';

  @override
  String get saAttention => 'Nelere dikkat etmeli';

  @override
  String get saAttentionHint =>
      'Bir kutuya dokunun — depo listesi bu filtreyle açılır.';

  @override
  String get saBySale => 'satış fiyatıyla';

  @override
  String get saByCategory => 'Kategoriye göre depo';

  @override
  String get saNoCategory => 'Kategorisiz';

  @override
  String get saTop => 'Stok değerine göre ilk 10 ürün';

  @override
  String get saRecent => 'Son girişler';

  @override
  String get saRecentNone => 'Tedarikçi girişi bulunamadı';

  @override
  String get saRecentNoLink => 'Girişler bağlantı gelince yüklenecek';

  @override
  String saPurchaseMissing(int n) {
    return '$n üründe alış fiyatı yok — alış değerine dahil edilmedi.';
  }

  @override
  String get saEmpty => 'Depoda henüz ürün yok';

  @override
  String get saEmptyHint => 'Kataloğu yükleyin: «Depo» → «Kataloğu yenile».';

  @override
  String get saHow =>
      'Telefona yüklenen ürünler üzerinden hesaplanır (hizmetler hariç). Adet, tartılan ürünleri içermez. Değer = stok × fiyat; eksi stoklu ürünler değere katılmaz. Alış fiyatını yalnızca sahip ve yönetici görür.';

  @override
  String get apTitle => 'Oto yedek parça';

  @override
  String get apPartNo => 'Parça numarası (kod / OEM)';

  @override
  String get apPartNoHint => 'Örn. CZ-031 veya 0986-452-041';

  @override
  String get apPartNoNeed =>
      'Parça numarasını girin: parça onunla bulunur ve satılır.';

  @override
  String get apCross => 'Çapraz numaralar ve muadiller (isteğe bağlı)';

  @override
  String get apCrossHint => 'Virgülle: Mann W 811/80, Knecht OC 983';

  @override
  String get apCond => 'Durum';

  @override
  String get apCondNew => 'Yeni';

  @override
  String get apCondUsed => 'İkinci el';

  @override
  String get apCondRefurb => 'Yenilenmiş';

  @override
  String get apCell => 'Göz (örn. A-3-2)';

  @override
  String get apFits => 'Uyumlu (araç markası, modeli)';

  @override
  String get apFitsHint => 'Toyota Camry 2012-2017; her araç yeni satırda';

  @override
  String apPartLine(String no) {
    return 'Kod $no';
  }

  @override
  String apCellShort(String cell) {
    return 'göz $cell';
  }

  @override
  String apNotFoundAsk(String code) {
    return '“$code” numarası veya kodu katalogda bulunamadı. Bu parça numarasıyla yeni ürün eklensin mi?';
  }

  @override
  String get apOem => 'OEM numaraları (orijinal)';

  @override
  String apFound(String info) {
    return 'Bulundu: $info';
  }

  @override
  String get apFill => 'Doldur';

  @override
  String get apOpen => 'Aç / mal girişi';

  @override
  String get apExists =>
      'Bu parça katalogda zaten var. Kopya oluşturmamak için açıp mal girişi yapın. Verileri yeni bir karta da aktarabilirsiniz (örn. ikinci el).';

  @override
  String get apSearching => 'Numara katalogda aranıyor…';

  @override
  String get ocrPhotoNumber => 'Numara fotoğrafı';

  @override
  String get ocrReading => 'Fotoğraftan numara okunuyor…';

  @override
  String get ocrPickTitle => 'Parça numarasını seçin';

  @override
  String get ocrNone =>
      'Fotoğrafta parça numarası bulunamadı. Daha yakından ve düz çekin ya da numarayı elle yazın.';

  @override
  String get ocrMore => 'Daha iyi tanı (YZ)';

  @override
  String get ocrAiReading => 'YZ parça numarasını arıyor…';

  @override
  String get ocrCameraDenied =>
      'Kamera erişimi yok. Telefon ayarlarından NurCRM için kameraya izin verin.';

  @override
  String get ocrOffline =>
      'İnternet yok — YZ ile tanıma şu an yapılamaz. Telefon numarayı çevrimdışı da okur.';

  @override
  String ocrFailed(String error) {
    return 'Fotoğraf tanınamadı: $error';
  }

  @override
  String ocrAiInfo(String info) {
    return 'YZ: $info';
  }

  @override
  String get apSrcCatalog => 'Parça kataloğu';

  @override
  String apSrcSupplier(String supplier) {
    return 'Fiyat listesi: $supplier';
  }

  @override
  String get apSrcOwn => 'Daha önce kullandınız';

  @override
  String apRefPrice(String price) {
    return 'Alış: $price';
  }

  @override
  String get recvPartAdd => 'Girişe ekle';

  @override
  String get recvPartNew => 'Yeni parça';

  @override
  String recvPartNumberLine(String number) {
    return 'Parça numarası: $number';
  }

  @override
  String get recvPartNothing => 'Bu numarayla bir şey bulunamadı';

  @override
  String get checkScanQr => 'Fiş QR kodunu tara';

  @override
  String get checkNumberHint => 'Fiş numarası veya ürün';

  @override
  String checkSearchingNumber(String number) {
    return '$number numaralı fiş aranıyor…';
  }

  @override
  String get checkFoundServer => 'Sunucuda bulundu';

  @override
  String checkNotFoundNumber(String number) {
    return '$number numaralı fiş bulunamadı';
  }

  @override
  String checkOfflineNumber(String number) {
    return 'Bağlantı yok — $number numaralı fiş yalnızca yüklenenler arasında aranır';
  }

  @override
  String get checkQrUnknown => 'Bu bir NurCRM fiş QR kodu değil';

  @override
  String get checkQrNotFound =>
      'Bu QR için son satışlarda fiş bulunamadı. Kâğıttaki fiş numarasını yazın.';

  @override
  String get suppliersCached => 'Kayıtlı kopyadan veriler (bağlantı yok)';

  @override
  String get lpTitle => 'Dil paketi bağlı değil';

  @override
  String get lpBody =>
      'İngilizce, Türkçe ve Özbekçe «Dil» paketine dahildir. Şirket sahibi bunu sahip uygulamasında bağlar: Pazar yeri (Eklentiler) → «Dil». Bağladıktan sonra «Tekrar kontrol et»e dokunun — dil yeniden başlatmadan hemen açılır.';

  @override
  String get lpCheck => 'Tekrar kontrol et';

  @override
  String get lpStillOff => '«Dil» paketi şirkette henüz bağlı değil';

  @override
  String get lpNoServer => 'Kontrol edilemedi: sunucuyla bağlantı yok';

  @override
  String retBonusBack(String n) {
    return 'Müşteriye yaklaşık $n puan iade edilecek';
  }

  @override
  String retBonusRevert(String n) {
    return 'Kazanılan yaklaşık $n puan geri alınacak';
  }

  @override
  String get phoneReqDone => 'Tamamlandı';

  @override
  String get phoneReqSaved => 'Telefon numarası kaydedildi.';

  @override
  String phoneReqSaveFailed(String reason) {
    return 'Numara kaydedilmedi. $reason';
  }

  @override
  String phoneReqRemoveFailed(String reason) {
    return 'Uyarı kaldırılamadı. $reason';
  }

  @override
  String phoneReqSavedNotRemoved(String reason) {
    return 'Numara kaydedildi ama uyarı kaldırılamadı — daha sonra “Çıkar” düğmesine basın. $reason';
  }

  @override
  String shiftAlreadyClosedAuto(String time) {
    return 'Vardiya sunucu tarafından saat $time itibarıyla zaten kapatıldı (otomatik kapanış). Yeni satışlar için yeni vardiya açın.';
  }

  @override
  String shiftAlreadyClosedAt(String time) {
    return 'Vardiya saat $time itibarıyla zaten kapatılmıştı.';
  }

  @override
  String get shiftAlreadyClosed => 'Vardiya zaten kapalı.';

  @override
  String get shiftClosedByServerTitle => 'Vardiya sunucu tarafından kapatıldı';

  @override
  String get shiftClosedByServerBody =>
      'Ödeme yapılmadı: sunucu vardiyanızı zaten kapattı (örneğin gece yarısı). Fiş saklandı — yeni vardiya açıp tekrar «Öde»ye dokunun.';

  @override
  String get shiftClosedPayRefreshed =>
      'Vardiya sunucudan güncellendi. Tekrar «Öde»ye dokunun.';

  @override
  String get apiSaleShiftClosedWait =>
      'Vardiya sunucu tarafından kapatıldı — fiş vardiya açılana kadar bekler ve kendiliğinden gönderilir. Para ve fiş kaybolmadı.';

  @override
  String couponLine(String mask, String sum) {
    return 'Kupon $mask: −$sum som';
  }

  @override
  String couponLineLeft(String mask, String sum, int n) {
    return 'Kupon $mask: −$sum som · kalan kullanım: $n';
  }

  @override
  String get couponMenu => 'Kupon';

  @override
  String get couponEnterTitle => 'İndirim kuponu';

  @override
  String get couponEnterHint => 'Kupon kodu (NMC…)';

  @override
  String get couponApply => 'Uygula';

  @override
  String get couponRemove => 'Kuponu kaldır';

  @override
  String get couponCartEmpty => 'Önce fişe ürün ekleyin, sonra kuponu okutun.';

  @override
  String get couponNoLink =>
      'Sunucuyla bağlantı yok: indirim kuponunu yalnızca sunucu doğrular. Kupon uygulanmadı — kuponsuz satın veya bağlantı gelince tekrar deneyin.';

  @override
  String get couponNotFound =>
      'Kupon bulunamadı: sistemde böyle bir kod yok. İndirim uygulanmadı.';

  @override
  String get couponBlocked => 'Kupon engellenmiş. İndirim uygulanmadı.';

  @override
  String get couponExpired => 'Kuponun süresi dolmuş. İndirim uygulanmadı.';

  @override
  String get couponExhausted =>
      'Kupon tamamen kullanılmış: hak kalmadı. İndirim uygulanmadı.';

  @override
  String get couponNotStarted =>
      'Kuponun geçerlilik süresi henüz başlamadı. İndirim uygulanmadı.';

  @override
  String get couponWrongClient =>
      'Bu başka bir müşterinin kişisel kuponu. İndirim uygulanmadı.';

  @override
  String get couponMinReceipt =>
      'Fiş tutarı bu kuponun minimumundan az. Ürün ekleyip kuponu yeniden uygulayın.';

  @override
  String get couponTooMany =>
      'Art arda çok fazla yanlış kod. Bir dakika bekleyip tekrar deneyin.';

  @override
  String get couponUnknown =>
      'Kupon sunucu tarafından kabul edilmedi. İndirim uygulanmadı.';

  @override
  String get couponPayRefused => 'Kupon fişten kaldırıldı, ödeme yapılmadı.';

  @override
  String get couponReplacedDiscount => 'Kupon fiş indiriminin yerini aldı.';

  @override
  String get couponNoBonus => 'Puanlar kuponla birlikte kullanılamaz.';

  @override
  String get couponHint =>
      'Kupon indirimini sunucu hesaplar — fiş toplamı ödemeden sonra kesinleşir.';

  @override
  String modUpdateApp(String v) {
    return 'Uygulamayı $v sürümüne güncelleyin';
  }

  @override
  String get debtPrepayHow => 'Ön ödeme nasıl yapıldı';

  @override
  String get checkPickOne => 'Soldaki listeden bir fiş seçin';

  @override
  String get shiftWaitReleaseTitle => 'Fişler mevcut vardiyaya gönderilsin mi?';

  @override
  String shiftWaitReleaseBody(int n) {
    return 'Sunucunun kapalı vardiya için kabul etmediği fişler: $n. Para alındı, fişler kaybolmadı. Şimdi gönderirseniz sunucu bunları satış zamanına göre veya açık vardiyaya yerleştirir; nakit bugünkü Z raporuna girebilir. Veresiye satışlar beklemeye devam eder.';
  }

  @override
  String get shiftWaitReleaseOk => 'Mevcut vardiyaya gönder';

  @override
  String shiftWaitDebtHeld(int n) {
    return 'Ayrı karar bekleyen veresiye satışlar: $n. Bannerdaki “Karar ver” düğmesine dokunun.';
  }

  @override
  String shiftWaitDebtBar(int n) {
    return 'Kararınızı bekleyen veresiye satışlar: $n. Sunucu vardiyalarını kapattı, müşterinin borcu henüz yazılmadı. Vardiyanın kapatılmasını engellemezler.';
  }

  @override
  String get shiftWaitDebtDecide => 'Karar ver';

  @override
  String get shiftWaitDebtTitle => 'Veresiye satışlar karar bekliyor';

  @override
  String shiftWaitDebtBody(int n) {
    return 'Sunucunun kapalı vardiyaya kabul etmediği veresiye satışlar: $n. Mal verildi, müşterinin borcu henüz yazılmadı. “Geçerli vardiyaya gönder” — sunucu bunları açık vardiyaya veya satış saatine göre yazar. “Kaldır” — fiş kuyruktan çıkar, müşterinin borcu YAZILMAZ, telefondaki stok geri gelir. Kendiliğinden hiçbir şey gönderilmez.';
  }

  @override
  String get shiftWaitDebtSend => 'Geçerli vardiyaya gönder';

  @override
  String get shiftWaitDebtDrop => 'Kaldır';

  @override
  String shiftWaitDebtDropAsk(int n) {
    return 'Veresiye satışlar kaldırılsın mı: $n? Müşterinin borcu YAZILMAZ, fişler kuyruktan silinir. Bu geri alınamaz.';
  }

  @override
  String get shiftWaitDebtDropOk => 'Fişleri kaldır';

  @override
  String get shiftWaitDebtSending => 'Gönderiliyor… Sonucu bekleyin.';

  @override
  String get shiftWaitDebtSendDone => 'Veresiye satışlar gönderildi.';

  @override
  String shiftWaitDebtSendStill(int n) {
    return 'Hepsi gönderilmedi, hâlâ bekleyen: $n. Bağlantıyı ve vardiyayı kontrol edin — fişler kaybolmadı.';
  }

  @override
  String get shiftWaitDebtNeedShift =>
      'Önce vardiya açın: veresiye satışlar açık vardiyaya gider.';

  @override
  String shiftWaitDebtDropPrepay(String sum) {
    return 'Alınan ön ödeme ($sum som) çekmecede kalır — ayrıca işleyin.';
  }

  @override
  String payDebtMixedUnknown(String cash, String non) {
    return 'Nakit kısım ($cash som) alındı. Nakitsiz kısım ($non som): sonuç bilinmiyor — bağlantı koptu. Müşterinin kalan borcunu kontrol edin; yalnızca aynı tutar tekrarlanabilir (tekrar güvenlidir).';
  }

  @override
  String payDebtSameRecent(String sum, String time) {
    return 'Bu müşteriden aynı $sum som ödeme saat $time\'te zaten alındı. Yanlışlıkla tekrar bastıysanız — iptal edin.';
  }

  @override
  String shiftWaitBar(int n) {
    return 'Vardiya bekleyen fişler: $n. Sunucu vardiyalarını kapattı — fişler ve para kaybolmadı, kararınızdan sonra gönderilecek.';
  }

  @override
  String closeShiftWaitClosedBody(int n) {
    return 'Sunucu vardiyayı kendisi kapattı (örneğin gece yarısı). Yeni vardiyayı bekleyen fişler: $n. Kaybolmadılar. Vardiyayı açın ve bu fişlerin nereye gideceğine karar verin.';
  }

  @override
  String get closeShiftNoShiftBody =>
      'Kapatılacak bir şey yok: açık vardiya yok. Satışa devam etmek için yeni vardiya açın.';

  @override
  String get subTitle => 'Abonelik';

  @override
  String subValidUntil(String date) {
    return 'Abonelik: $date tarihine kadar';
  }

  @override
  String get subPlan => 'Tarife';

  @override
  String get subTerm => 'Süre';

  @override
  String subMonths(int n) {
    return '$n ay';
  }

  @override
  String subDiscountBadge(String p) {
    return '%$p indirim';
  }

  @override
  String subGiftBadge(int n) {
    return '+$n ay hediye';
  }

  @override
  String subFeeNote(String price, String fee, String total) {
    return 'Ödenecek: $price + banka komisyonu $fee (müşteri öder, fatura başına bir kez) = $total. Kesin toplamı sunucu sonraki adımda gösterir.';
  }

  @override
  String subFeeNoteShort(String fee) {
    return 'Ödenecek: seçilen süre için tarife fiyatı artı $fee banka komisyonu. Kesin toplamı sunucu sonraki adımda gösterir.';
  }

  @override
  String get subPayElqr => 'ELQR ile öde';

  @override
  String subToPay(String amount) {
    return 'Ödenecek: $amount';
  }

  @override
  String subExtend(int total, int months, int gift) {
    return 'Abonelik $total ay uzatılır ($months + $gift hediye)';
  }

  @override
  String get subWaiting => 'Ödeme bekleniyor…';

  @override
  String get subProcessing => 'Banka ödemeyi kontrol ediyor…';

  @override
  String subTimeLeft(String t) {
    return 'Kalan süre: $t';
  }

  @override
  String get subOpenBank => 'Bankayı aç';

  @override
  String get subCopyLink => 'Bağlantıyı kopyala';

  @override
  String get subLinkCopied => 'Bağlantı kopyalandı';

  @override
  String get subCancelInvoice => 'Faturayı iptal et';

  @override
  String get subPaid => 'Ödendi';

  @override
  String subPaidUntil(String date) {
    return 'Abonelik $date tarihine kadar uzatıldı';
  }

  @override
  String get subReceipt => 'Makbuz e-postayla gönderildi';

  @override
  String get subDone => 'Tamam';

  @override
  String get subNewQr => 'Yeni QR';

  @override
  String get subTryAgain => 'Tekrar dene';

  @override
  String get subExpired => 'Ödeme süresi doldu';

  @override
  String get subCancelled => 'Fatura iptal edildi';

  @override
  String get subFailed => 'Ödeme başarısız. Para çekilmedi';

  @override
  String get subNewQrHint =>
      'Eski QR yeniden kullanılamaz — yeni fatura oluşturun.';

  @override
  String get subRetryHint =>
      '«ELQR ile öde» düğmesine tekrar basabilirsiniz — fatura tekrarlanmaz.';

  @override
  String get subPayMenu => 'Aboneliği öde';

  @override
  String get subPayMenuHint =>
      '1, 3, 6 veya 12 ay süre indirimiyle yenileme — ELQR faturası, herhangi bir banka uygulamasından ödeme.';

  @override
  String get subNoRights => 'Aboneliği şirket sahibi veya yönetici öder.';

  @override
  String get modFreeOnPlan => 'Tarifinize dahil';

  @override
  String get modUpdateBtn => 'Uygulamayı güncelle';

  @override
  String get srvErrPriceBelowCost =>
      'Satış fiyatı alış fiyatının altında. Sunucu «maliyetin altında satış» yetkisi olmadan kabul etmez — fiyatı yükseltin veya sahibine başvurun.';

  @override
  String get srvErrPriceZero => 'Fiyat 0: sunucu onay olmadan kabul etmez.';

  @override
  String get srvErrBarcodeChecksum =>
      'Barkod kontrol hanesi doğrulamasından geçmiyor — doğru girildiğini kontrol edin.';

  @override
  String get srvErrReceiptDuplicate =>
      'Bu tedarikçiden bu numaralı irsaliye zaten var. Numarayı kontrol edin veya girişi tekrar işlemeyin.';

  @override
  String get srvErrQuantityBelowMin =>
      'Miktar bu ürün için minimumun altında. Artırın.';

  @override
  String get srvErrQuantityStep =>
      'Miktar bu ürünün adımına uymuyor. Adımın katı olan bir miktar seçin.';

  @override
  String get srvErrSaleUnit =>
      'Satış birimi (paket) yanlış veya üründe yok. Ürünü yenileyip birimi tekrar seçin.';

  @override
  String get srvErrObjectNotFound =>
      'Nesne (şantiye, sipariş) bulunamadı. Listeyi yenileyip tekrar seçin.';

  @override
  String get srvErrCreditLimit =>
      'Müşterinin borç limiti aşıldı. Ödeme alın veya sahibine başvurun.';

  @override
  String get srvErrNegativeStock =>
      'Giriş silinemez: içindeki malların bir kısmı satıldı veya silindi — stok eksiye düşerdi.';

  @override
  String get srvErrHasReturns =>
      'Giriş silinemez: bunun için tedarikçiye iade zaten yapıldı.';

  @override
  String get srvErrDebtPaid =>
      'Giriş silinemez: borcu için tedarikçiye zaten ödeme yapıldı.';

  @override
  String get srvErrVersionRequired =>
      'Veriler sunucuda değişti. Ekranı yenileyip tekrar deneyin.';

  @override
  String get srvErrReadOnly =>
      'Ürünleri değiştirme yetkiniz yok («salt okunur» modu). Sahibine başvurun.';

  @override
  String get srvErrPinInvalid => 'PIN yanlış.';

  @override
  String get srvErrPinLocked =>
      'PIN yanlış denemelerden sonra kilitlendi. Daha sonra tekrar deneyin.';

  @override
  String get srvErrPinNotSet =>
      'PIN ayarlanmamış — çalışan ayarlarında belirleyin.';

  @override
  String get srvErrSerialSold =>
      'Bu seri numarası zaten satıldı. Numarayı kontrol edin.';

  @override
  String get srvErrSerialCount =>
      'Seri numarası sayısı satırdaki miktarla eşleşmiyor. Her birim için bir numara girin.';

  @override
  String get srvErrSerialDup =>
      'Seri numarası aynı fiş satırında tekrarlanıyor. Tekrarı kaldırın.';

  @override
  String get srvErrSerialLong =>
      'Seri numarası çok uzun. Numarayı kontrol edin.';

  @override
  String get srvErrNotEnoughStock =>
      'Depoda yeterli ürün yok. Miktarı azaltın veya giriş yapın.';

  @override
  String get srvErrClientOutdated =>
      'Uygulamanın bu sürümü eski, sunucu kabul etmiyor. Uygulamayı güncelleyin — kuyruk saklandı, güncellemeden sonra gönderilecek.';

  @override
  String get srvErrBillingUnavailable =>
      'Uygulama üzerinden abonelik ödemesi şirketiniz için henüz bağlanmadı.';

  @override
  String get srvErrBillingInvalid =>
      'Abonelik süresi geçersiz — 1, 3, 6 veya 12 ay seçin.';

  @override
  String get srvErrPlanUnknown =>
      'Sunucu seçilen tarifeyi tanımıyor — ekranı yenileyip tekrar seçin.';

  @override
  String get srvErrTooManyInvoices =>
      'Çok fazla fatura — biraz bekleyip tekrar deneyin.';

  @override
  String get srvErrBankUnavailable =>
      'Banka şu an yanıt vermiyor. Para çekilmedi — faturayı tekrar oluşturmayı deneyin.';

  @override
  String get srvErrInvoiceFinal =>
      'Bu fatura zaten kapatıldı — yenisini oluşturun.';

  @override
  String get pcDefaultName => 'PC';

  @override
  String get pcSavedTitle => 'Ürün PC\'ye kaydedildi';

  @override
  String pcSavedBanner(String pc) {
    return 'İnternet yok — ürün «$pc» PC\'sine kaydedildi. PC\'nin interneti gelince sunucuya gönderilecek.';
  }

  @override
  String get pcStQueued => 'Durum: sunucuya gönderilmeyi bekliyor';

  @override
  String get pcStSent => 'Durum: sunucuya gönderildi';

  @override
  String pcStFailed(String error) {
    return 'Durum: sunucu kabul etmedi — $error. PC\'de «Gönderilmeyenler» içinde düzeltin veya kaldırın.';
  }

  @override
  String get pcStUnknown =>
      'Durum: PC bu ürünü bilmiyor — «Gönderilmeyenler»den kaldırılmış';

  @override
  String get pcStNoLink => 'PC ile bağlantı yok — durum kontrol edilmedi';

  @override
  String get pcCheckStatus => 'Durumu kontrol et';

  @override
  String get pcDone => 'Tamam';

  @override
  String get pcPhotosSkipped =>
      'Fotoğraflar PC üzerinden gönderilmez — daha sonra ürün kartına ekleyin.';

  @override
  String get pcSectionTitle => 'PC üzerinden ürünler';

  @override
  String get pcSectionHint =>
      'İnternetsiz PC üzerinden eklenen ürünler. PC çevrimiçi olunca durum güncellenir.';

  @override
  String get pcRemoveOp => 'Listeden kaldır';

  @override
  String get pcQtyHint =>
      'Stoku, internet geldiğinde giriş (mal kabul) ile eklersiniz.';
}
