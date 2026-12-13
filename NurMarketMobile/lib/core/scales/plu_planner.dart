import 'cp1251.dart';
import 'rongta_name_codec.dart';
import 'scale_price_limits.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): правила номеров PLU и проверка списка ПЕРЕД выгрузкой на весы — перенос ScalePluPlanner.cs и
/// ScalePreflight.cs кассы ПК (без окон и сети, чтобы проверять тестами).
///
/// Номера PLU общие с кассой ПК: у весов Rongta и TM-30F, которые касса ПК нумерует «из карточки», ячейка = PLU товара на сервере (поле `plu`),
/// код в штрихкоде = тот же номер. Так ПК и телефон не перезаписывают ячейки друг другу и этикетка находит товар по тому же PLU.

/// Товар для весов (из каталога телефона).
class ScaleProduct {
  final String id;
  final String name;
  final double price;

  /// Весовой (кг) — иначе штучный.
  final bool weighed;

  /// PLU из карточки товара (число), null — не задан или не число.
  final int? plu;
  const ScaleProduct({required this.id, required this.name, required this.price, required this.weighed, this.plu});
}

/// Что записано на весы при последней подтверждённой отправке товара.
class ScaleSentPlu {
  final int plu;
  final String name;

  /// Отпечаток (название, цена, единица, PLU) — по нему видно, что товар с тех пор изменился.
  final String sig;
  final int at; // миллисекунды с 1970
  const ScaleSentPlu({required this.plu, required this.name, required this.sig, required this.at});

  Map<String, dynamic> toJson() => {'plu': plu, 'name': name, 'sig': sig, 'at': at};

  static ScaleSentPlu? fromJson(Object? raw) {
    if (raw is! Map) return null;
    final plu = raw['plu'];
    if (plu is! num) return null;
    return ScaleSentPlu(plu: plu.toInt(), name: '${raw['name'] ?? ''}', sig: '${raw['sig'] ?? ''}', at: (raw['at'] is num) ? (raw['at'] as num).toInt() : 0);
  }
}

/// Товар переехал: в прошлый раз был записан в ячейку [from], сейчас — в [to].
class ScalePluMove {
  final String productId;
  final int from;
  final int to;
  const ScalePluMove(this.productId, this.from, this.to);
}

class ScalePluPlanner {
  ScalePluPlanner._();

  /// Отпечаток товара для «что на весах»: изменение названия, цены, единицы или PLU делает его «изменённым».
  static String signature(ScaleProduct p, int plu, int priceDecimals) =>
      '${p.name.trim()}|${ScalePriceLimits.units(p.price, priceDecimals.clamp(0, 3))}|${p.weighed ? 'w' : 'p'}|$plu';

  /// Номера для товаров, у которых PLU нет: каждому по порядку — наименьший свободный номер от [start] до [max] (занятые [used] не трогаются никогда).
  /// Если места нет — такие товары остаются без номера.
  static Map<String, int> assignMissing(Iterable<String> orderedIds, Set<int> used, {int start = 1, int max = 4000}) {
    final taken = {...used};
    final result = <String, int>{};
    var next = start < 1 ? 1 : start;
    for (final id in orderedIds) {
      if (result.containsKey(id)) continue;
      while (next <= max && taken.contains(next)) {
        next++;
      }
      if (next > max) break;
      result[id] = next;
      taken.add(next);
      next++;
    }
    return result;
  }

  /// Сравнивает то, что было записано на весы в прошлый раз, с тем, что пишется сейчас: у кого сменился номер ячейки.
  /// Старая ячейка переехавшего товара ОСТАЁТСЯ на весах (ничего не стирается без отдельного подтверждения).
  static List<ScalePluMove> planMoves(Map<String, ScaleSentPlu> lastSent, Map<String, int> writtenNow) {
    final moves = <ScalePluMove>[];
    writtenNow.forEach((id, now) {
      final before = lastSent[id];
      if (before != null && before.plu > 0 && before.plu != now) moves.add(ScalePluMove(id, before.plu, now));
    });
    return moves;
  }
}

// ---------------------------------------------------------------------- проверка перед отправкой

enum ScalePreflightKind {
  /// Нет PLU — «Присвоить» свободный номер.
  noPlu,

  /// Номер больше таблицы весов (4000).
  pluTooLong,

  /// Цена 0 — весы такой товар не примут.
  priceZero,

  /// Цена выше поля цены весов (6 цифр).
  priceTooHigh,

  /// Отмечено товаров больше таблицы весов.
  overLimit,

  /// Название с символами, которые весы не печатают (заменятся похожими) — предупреждение.
  nameChars,

  /// Название не укладывается в формат весов Rongta («!0V»: например «» первым знаком пары) — штучный товар ушёл бы с ПУСТЫМ именем.
  nameRejected,

  /// Один номер PLU у двух товаров.
  duplicatePlu,
}

enum ScalePreflightSeverity { warning, error }

class ScalePreflightIssue {
  final ScalePreflightKind kind;
  final ScalePreflightSeverity severity;

  /// null — замечание ко всему списку.
  final String? productId;
  final String name;
  final String detail;
  const ScalePreflightIssue(this.kind, this.severity, this.productId, this.name, [this.detail = '']);

  /// Товар с таким замечанием не отправляется.
  bool get blocks => severity == ScalePreflightSeverity.error && productId != null;

  /// У замечания есть кнопка «Присвоить свободный PLU».
  bool get canFix => kind == ScalePreflightKind.noPlu || kind == ScalePreflightKind.pluTooLong || kind == ScalePreflightKind.duplicatePlu;
}

class ScalePreflight {
  ScalePreflight._();

  /// Название есть, а весы Rongta по «!0V» получили бы пустое (штучный товар; у весового имя потом пишется карточкой UDP).
  static bool rongtaNameRejected(String name) => name.trim().isNotEmpty && RongtaNameCodec.encodeBytes(name).isEmpty;

  /// Печатают ли весы все символы названия: все марки пишут название в Windows-1251, буквы вне неё заменяются.
  static bool hasUnprintable(String? name) {
    for (final r in (name ?? '').codeUnits) {
      if (r == 0x20 || r == 0x3F || r == 0x09 || r == 0x0A || r == 0x0D || r == 0xA0) continue;
      if (cp1251Byte(r) == null) return true;
    }
    return false;
  }

  /// [maxPlu] — таблица весов (4000), [priceDecimals] — знаки цены на весах, [rongta] — проверять имя штучных под формат «!0V» Rongta.
  static List<ScalePreflightIssue> check(
    List<ScaleProduct> rows, {
    int maxPlu = 4000,
    int priceDecimals = 2,
    int maxProducts = 4000,
    bool rongta = false,
    int maxUnits = ScalePriceLimits.dahuaMaxUnits,
  }) {
    final issues = <ScalePreflightIssue>[];
    for (final r in rows) {
      if (r.plu == null || r.plu! <= 0) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.noPlu, ScalePreflightSeverity.error, r.id, r.name));
      } else if (r.plu! > maxPlu) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.pluTooLong, ScalePreflightSeverity.error, r.id, r.name, '${r.plu} > $maxPlu'));
      }
      if (r.price <= 0) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.priceZero, ScalePreflightSeverity.error, r.id, r.name));
      } else if (!ScalePriceLimits.fits(r.price, maxUnits, priceDecimals)) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.priceTooHigh, ScalePreflightSeverity.error, r.id, r.name, ScalePriceLimits.formatMax(maxUnits, priceDecimals)));
      }
      if (rongta && !r.weighed && rongtaNameRejected(r.name)) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.nameRejected, ScalePreflightSeverity.error, r.id, r.name));
      } else if (hasUnprintable(r.name)) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.nameChars, ScalePreflightSeverity.warning, r.id, r.name));
      }
    }
    final byPlu = <int, List<ScaleProduct>>{};
    for (final r in rows) {
      final p = r.plu;
      if (p != null && p > 0) byPlu.putIfAbsent(p, () => []).add(r);
    }
    for (final e in byPlu.entries) {
      if (e.value.length < 2) continue;
      for (final r in e.value) {
        issues.add(ScalePreflightIssue(ScalePreflightKind.duplicatePlu, ScalePreflightSeverity.error, r.id, r.name, '${e.key}'));
      }
    }
    if (maxProducts > 0 && rows.length > maxProducts) {
      issues.add(ScalePreflightIssue(ScalePreflightKind.overLimit, ScalePreflightSeverity.error, null, '', '${rows.length} > $maxProducts'));
    }
    return issues;
  }
}
