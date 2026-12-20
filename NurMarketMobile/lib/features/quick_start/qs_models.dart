// 2026-12-18 («ИИ-склад», этап 1: «Быстрый старт магазина», ТЗ docs/ТЗ/ТЗ-быстрый-старт-магазина-2026-12-18.md, пп. 3.1–3.3):
// данные сессии быстрого старта. Всё хранится на телефоне (см. qs_store.dart); на сервер пока НИЧЕГО не уходит — форма API не утверждена.
// Цены и суммы здесь не считаются и не хранятся: только штуки и вес.

/// Зона магазина («Зал», «Склад», «Холодильник» или своя). Закрытую зону правит только администратор.
class QsZone {
  final String id;
  final String name;
  final bool closed;
  const QsZone({required this.id, required this.name, this.closed = false});

  QsZone copyWith({String? name, bool? closed}) => QsZone(id: id, name: name ?? this.name, closed: closed ?? this.closed);

  Map<String, dynamic> toJson() => {'id': id, 'n': name, if (closed) 'c': true};
  static QsZone fromJson(Map<String, dynamic> m) => QsZone(id: '${m['id'] ?? ''}', name: '${m['n'] ?? ''}', closed: m['c'] == true);
}

/// Сессия: одна на магазин. [owner] — логин аккаунта (как у очереди продаж), чужая сессия не показывается.
class QsSession {
  final String id;
  final String owner;
  final DateTime openedAt;
  final String openedBy;
  final List<QsZone> zones;
  const QsSession({required this.id, required this.owner, required this.openedAt, required this.openedBy, required this.zones});

  QsSession withZones(List<QsZone> z) => QsSession(id: id, owner: owner, openedAt: openedAt, openedBy: openedBy, zones: z);

  QsZone? zone(String? id) {
    for (final z in zones) {
      if (z.id == id) return z;
    }
    return null;
  }

  Map<String, dynamic> toJson() => {'id': id, 'o': owner, 'at': openedAt.toIso8601String(), 'by': openedBy, 'z': [for (final z in zones) z.toJson()]};
  static QsSession? fromJson(Object? raw) {
    if (raw is! Map) return null;
    final id = '${raw['id'] ?? ''}';
    if (id.isEmpty) return null;
    return QsSession(
      id: id,
      owner: '${raw['o'] ?? ''}',
      openedAt: DateTime.tryParse('${raw['at'] ?? ''}') ?? DateTime.now(),
      openedBy: '${raw['by'] ?? ''}',
      zones: [for (final z in (raw['z'] as List? ?? const [])) if (z is Map) QsZone.fromJson(z.cast<String, dynamic>())],
    );
  }
}

/// Одна строка скана. [key] — ключ повтора (uuid): сервер по нему не примет строку второй раз, когда связь появится.
/// Товар из базы — [productId]; не найденный — черновик [draftId] (название у черновика).
class QsLine {
  final String key;
  final String zoneId;
  final String code;
  final String? productId;
  final String? draftId;
  final String name;
  final String unit;
  final double qty;
  final DateTime at;
  final String user;
  const QsLine({
    required this.key,
    required this.zoneId,
    required this.code,
    this.productId,
    this.draftId,
    required this.name,
    this.unit = '',
    required this.qty,
    required this.at,
    this.user = '',
  });

  /// Что считаем «одной позицией» в итоге: товар из базы или черновик.
  String get positionKey => productId != null ? 'p:$productId' : 'd:${draftId ?? code}';

  Map<String, dynamic> toJson() => {
    'k': key,
    'z': zoneId,
    'c': code,
    if (productId != null) 'p': productId,
    if (draftId != null) 'd': draftId,
    'n': name,
    if (unit.isNotEmpty) 'u': unit,
    'q': qty,
    'at': at.toIso8601String(),
    if (user.isNotEmpty) 'by': user,
  };
  static QsLine? fromJson(Object? raw) {
    if (raw is! Map) return null;
    final key = '${raw['k'] ?? ''}';
    final q = (raw['q'] as num?)?.toDouble();
    if (key.isEmpty || q == null) return null;
    return QsLine(
      key: key,
      zoneId: '${raw['z'] ?? ''}',
      code: '${raw['c'] ?? ''}',
      productId: raw['p'] as String?,
      draftId: raw['d'] as String?,
      name: '${raw['n'] ?? ''}',
      unit: '${raw['u'] ?? ''}',
      qty: q,
      at: DateTime.tryParse('${raw['at'] ?? ''}') ?? DateTime.now(),
      user: '${raw['by'] ?? ''}',
    );
  }
}

/// Черновик нового товара: штрихкод есть, название и категорию вводит человек, ЦЕНЫ НЕТ (ИИ цену не предлагает, ТЗ 3.2).
/// [photoPath] — фото упаковки для будущего распознавания (само распознавание ждёт сервера).
class QsDraft {
  final String id;
  final String barcode;
  final String name;
  final String category;
  final String unit;
  final String? photoPath;
  final DateTime at;
  final String user;
  const QsDraft({required this.id, required this.barcode, required this.name, this.category = '', this.unit = '', this.photoPath, required this.at, this.user = ''});

  Map<String, dynamic> toJson() => {
    'id': id,
    'b': barcode,
    'n': name,
    if (category.isNotEmpty) 'cat': category,
    if (unit.isNotEmpty) 'u': unit,
    if (photoPath != null) 'ph': photoPath,
    'at': at.toIso8601String(),
    if (user.isNotEmpty) 'by': user,
  };
  static QsDraft? fromJson(Object? raw) {
    if (raw is! Map) return null;
    final id = '${raw['id'] ?? ''}';
    if (id.isEmpty) return null;
    return QsDraft(
      id: id,
      barcode: '${raw['b'] ?? ''}',
      name: '${raw['n'] ?? ''}',
      category: '${raw['cat'] ?? ''}',
      unit: '${raw['u'] ?? ''}',
      photoPath: raw['ph'] as String?,
      at: DateTime.tryParse('${raw['at'] ?? ''}') ?? DateTime.now(),
      user: '${raw['by'] ?? ''}',
    );
  }
}

/// Строка итога: сколько разных позиций и штук (веса складываются как число, единицы у весового — кг).
class QsTotals {
  final int positions;
  final double qty;
  final int scans;
  const QsTotals({this.positions = 0, this.qty = 0, this.scans = 0});
}

/// Сводка по сессии: по зонам, по сотрудникам, всего (ТЗ 3.3). Расхождение с учётом здесь не считается: строки всех телефонов
/// сводит сервер при проведении.
class QsSummary {
  final QsTotals total;
  final Map<String, QsTotals> byZone;
  final Map<String, QsTotals> byUser;

  /// Сколько черновиков нового товара и сколько из них уже в строках («без цены»).
  final int drafts;
  const QsSummary({required this.total, required this.byZone, required this.byUser, required this.drafts});

  static QsSummary of(List<QsLine> lines, List<QsDraft> drafts) {
    QsTotals pack(Iterable<QsLine> ls) => QsTotals(positions: {for (final l in ls) l.positionKey}.length, qty: ls.fold(0.0, (s, l) => s + l.qty), scans: ls.length);
    final zones = <String, List<QsLine>>{};
    final users = <String, List<QsLine>>{};
    for (final l in lines) {
      (zones[l.zoneId] ??= []).add(l);
      (users[l.user] ??= []).add(l);
    }
    return QsSummary(
      total: pack(lines),
      byZone: {for (final e in zones.entries) e.key: pack(e.value)},
      byUser: {for (final e in users.entries) e.key: pack(e.value)},
      drafts: drafts.length,
    );
  }
}
