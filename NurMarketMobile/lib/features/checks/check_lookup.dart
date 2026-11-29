import '../../core/api/api_client.dart';
import 'checks_screen.dart' show CheckRow;

// 2026-11-28 (П1 разбора «Мобилка — продажа по номеру…», решение владельца «делай как рекомендуешь»): чек по НОМЕРУ и по QR чека.
// Номер — как у кассы (NurCrmReportsApi.ParseSaleNumber / FindSaleByNumberAsync): «1115», «№1115», «#001115» → GET api/main/pos/sales/?number=1115,
// номер в ответе сверяется ещё раз (старый сервер параметр проигнорировал бы и отдал первую страницу всех продаж).
// QR чека кассы и мобилки — ссылка на красивый чек share_url = https://app.nurcrm.kg/r/{токен} (ReceiptShareLink кассы, receipt_qr.dart мобилки).
// Поиска продажи по токену на сервере нет (вопрос Умару, п. 2 разбора): ищем share_url среди последних продаж (до [tokenPages] страниц списка);
// не нашли — просим ввести номер с бумаги. QR, в котором записан просто номер чека, тоже понимается.

/// Что записано в QR чека.
class ReceiptQr {
  /// Токен ссылки /r/{токен}; null — в QR номер.
  final String? token;
  final int? number;
  const ReceiptQr({this.token, this.number});
}

class CheckLookup {
  static const tokenPages = 3;

  /// Номер чека из ввода; null — это не номер.
  static int? parseNumber(String? text) {
    var t = (text ?? '').trim();
    while (t.startsWith('№') || t.startsWith('#')) {
      t = t.substring(1).trim();
    }
    if (t.isEmpty || t.length > 12 || !RegExp(r'^\d+$').hasMatch(t)) return null;
    final n = int.tryParse(t);
    return n != null && n > 0 ? n : null;
  }

  /// Хост ссылок на красивый чек.
  static bool _ourHost(String host) => host == 'app.nurcrm.kg' || host.endsWith('.nurcrm.kg') || host == 'nurcrm.kg';

  /// QR чека: ссылка https://app.nurcrm.kg/r/{токен} или номер чека. Чужая ссылка, штрихкод товара и прочее — null.
  static ReceiptQr? parseQr(String raw) {
    final s = raw.trim();
    final uri = Uri.tryParse(s);
    if (uri != null && (uri.scheme == 'https' || uri.scheme == 'http') && _ourHost(uri.host.toLowerCase())) {
      final seg = uri.pathSegments.where((x) => x.isNotEmpty).toList();
      final i = seg.indexOf('r');
      if (i >= 0 && i + 1 < seg.length && RegExp(r'^[A-Za-z0-9_\-]{6,128}$').hasMatch(seg[i + 1])) return ReceiptQr(token: seg[i + 1]);
      return null;
    }
    // просто номер чека («№001744») — короче штрихкода товара (EAN 8/12/13/14 цифр сюда не попадают)
    if (s.startsWith('№') || s.startsWith('#') || (RegExp(r'^\d{1,7}$').hasMatch(s))) {
      final n = parseNumber(s);
      if (n != null) return ReceiptQr(number: n);
    }
    return null;
  }

  static int? _rowNumber(Map<String, dynamic> m) => int.tryParse((str(m, 'number') ?? str(m, 'receipt_number') ?? '').trim());

  /// Продажа по номеру на сервере; null — не найдена. Сбой связи — ApiException (экран пишет «нет связи»).
  static Future<CheckRow?> byNumber(ApiClient api, int number, {Duration timeout = const Duration(seconds: 6)}) async {
    final data = await api.get('api/main/pos/sales/', query: {'number': number}, timeout: timeout);
    for (final m in asList(data)) {
      if (_rowNumber(m) == number) return CheckRow.fromServer(m);
    }
    return null;
  }

  /// Ссылка share_url продажи кончается этим токеном.
  static bool sameToken(String? url, String token) {
    if (url == null || url.isEmpty) return false;
    final u = Uri.tryParse(url.trim());
    final seg = u?.pathSegments.where((x) => x.isNotEmpty).toList() ?? const [];
    return seg.isNotEmpty && seg.last == token;
  }

  /// Продажа по токену ссылки — среди последних продаж (share_url в строке списка). null — не нашлась.
  static Future<CheckRow?> byToken(ApiClient api, String token, {int pages = tokenPages, Duration timeout = const Duration(seconds: 6)}) async {
    for (var page = 1; page <= pages; page++) {
      final data = await api.get('api/main/pos/sales/', query: {'page': page}, timeout: timeout);
      for (final m in asList(data)) {
        if (sameToken(str(m, 'share_url'), token)) return CheckRow.fromServer(m);
      }
      if (data is! Map || data['next'] == null) break;
    }
    return null;
  }

  /// QR → продажа: номер — по номеру, токен — по ссылке. null — не нашлась.
  static Future<CheckRow?> byQr(ApiClient api, ReceiptQr qr) async {
    if (qr.number != null) return byNumber(api, qr.number!);
    if (qr.token != null) return byToken(api, qr.token!);
    return null;
  }
}
