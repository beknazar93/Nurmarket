import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:uuid/uuid.dart';

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';
import 'admin_receive.dart' show AdminReceiveRepository, SuppliersCachedBar, adminReceiveRepoProvider;

// 2026-12-16 (аудит 16.12, склад 07.12): «Быстрая приёмка» в мобилке — приход одной суммой, без строк товара, как в кассе (QuickReceiptApi / QuickReceiptPlan).
// Остаток товаров НЕ меняется: сервер записывает один документ прихода и деньги (POST api/main/suppliers/{id}/receipt/, kind = "quick", items = []).
// Оплата: cash — сразу из кассы компании, debt — в долг поставщику, prepayment — часть сразу (paid_amount), остаток в долг. Нужна связь: без неё
// приход не записывается (офлайн-очереди у этого документа нет, как и в кассе, где деньги и долг идут одним запросом). Ключ повтора один на документ —
// повтор после обрыва второго прихода не создаёт. Сумма и цены — только то, что ввёл человек; своих цен у экрана нет.

/// Способ оплаты прихода (как PayKind кассы): наличными сразу, в долг, часть сразу.
enum QuickPay {
  cash('cash'),
  debt('debt'),
  partial('prepayment');

  /// Значение `payment_type` для сервера.
  final String serverType;
  const QuickPay(this.serverType);
}

/// Что не так с вводом (none — всё хорошо).
enum QuickProblem { none, noSupplier, emptyTotal, badTotal, totalAmbiguous, tooManyDecimals, totalNotPositive, tooBigTotal, paidNotPositive, paidNotBelowTotal, badTerm, cashNotAllowed }

/// Разобранная сумма: либо число, либо причина.
class QuickAmount {
  final double? value;
  final QuickProblem problem;
  const QuickAmount(this.value, this.problem);

  /// Сумма из поля: пробелы допустимы, запятая или точка — десятичный знак (до 2 знаков). «1,000» и «12.500» — неоднозначно (тысяча или единица?) — не угадываем,
  /// человек пишет без разделителя (как QuickReceiptPlan.TryParse кассы).
  static QuickAmount parse(String? text) {
    final t = (text ?? '').replaceAll(RegExp('[    ]'), '');
    if (t.isEmpty) return const QuickAmount(null, QuickProblem.emptyTotal);
    if (!RegExp(r'^\d+([.,]\d+)?$').hasMatch(t)) return const QuickAmount(null, QuickProblem.badTotal);
    if (RegExp(r'^[1-9]\d{0,2}[.,]\d{3}$').hasMatch(t)) return const QuickAmount(null, QuickProblem.totalAmbiguous);
    final frac = t.contains(RegExp('[.,]')) ? t.split(RegExp('[.,]')).last : '';
    if (frac.length > 2) return const QuickAmount(null, QuickProblem.tooManyDecimals);
    final v = parseNum(t);
    if (v == null || v.isNaN || v.isInfinite) return const QuickAmount(null, QuickProblem.badTotal);
    if (v > 1e12) return const QuickAmount(null, QuickProblem.tooBigTotal);
    return QuickAmount(double.parse(v.toStringAsFixed(2)), QuickProblem.none);
  }
}

/// Разбиение суммы: сколько оплачено сразу, сколько в долг (как QuickReceiptPlan.Build кассы). Чистые правила — без экрана и сети.
class QuickReceiptPlan {
  final QuickProblem problem;
  final double paid;
  final double debt;
  const QuickReceiptPlan(this.problem, this.paid, this.debt);
  bool get ok => problem == QuickProblem.none;

  /// Сумма от этого значения требует отдельного подтверждения (лишний нуль — деньги уходят из кассы или в долг).
  static const largeAmount = 10000000.0;
  static bool isLarge(double total) => total >= largeAmount - 0.004;

  static double _r2(double v) => double.parse(v.toStringAsFixed(2));

  /// [canPayFromCash] — платить из кассы компании может только владелец и администратор (как QuickReceiptAccess кассы); остальные — только в долг.
  static QuickReceiptPlan build({
    required QuickPay pay,
    required double total,
    required double paidNow,
    required int dueDays,
    required bool hasSupplier,
    required bool canPayFromCash,
  }) {
    if (!hasSupplier) return const QuickReceiptPlan(QuickProblem.noSupplier, 0, 0);
    final t = _r2(total);
    if (!(t > 0) || t.isNaN || t.isInfinite) return const QuickReceiptPlan(QuickProblem.totalNotPositive, 0, 0);
    if (pay != QuickPay.debt && !canPayFromCash) return const QuickReceiptPlan(QuickProblem.cashNotAllowed, 0, 0);
    if (pay != QuickPay.cash && (dueDays < 1 || dueDays > 3650)) return const QuickReceiptPlan(QuickProblem.badTerm, 0, 0);
    switch (pay) {
      case QuickPay.debt:
        return QuickReceiptPlan(QuickProblem.none, 0, t);
      case QuickPay.partial:
        final p = _r2(paidNow);
        if (!(p > 0)) return const QuickReceiptPlan(QuickProblem.paidNotPositive, 0, 0);
        if (p >= t) return const QuickReceiptPlan(QuickProblem.paidNotBelowTotal, 0, 0);
        return QuickReceiptPlan(QuickProblem.none, p, _r2(t - p));
      case QuickPay.cash:
        return QuickReceiptPlan(QuickProblem.none, t, 0);
    }
  }
}

/// Короткая метка документа в комментарии прихода — по ней после обрыва находят уже принятый сервером приход (как QuickReceiptApi.Tag кассы).
String quickReceiptTag(String docId) {
  final id = docId.replaceAll('-', '').trim();
  return 'quick:${id.length > 12 ? id.substring(0, 12) : id}';
}

String _money2(double v) => v.toStringAsFixed(2);

String _ymd(DateTime d) => '${d.year.toString().padLeft(4, '0')}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';

/// Тело запроса (как QuickReceiptApi.Body кассы). [key] — ключ повтора документа. Деньги уходят сейчас (cash / prepayment) — из кассы расходов, как у обычной приёмки телефона.
Map<String, Object?> quickReceiptBody({
  required QuickPay pay,
  required double total,
  required double paid,
  required String key,
  required DateTime today,
  required int dueDays,
  String docNumber = '',
  String comment = '',
}) {
  final text = [comment.trim(), quickReceiptTag(key)].where((x) => x.isNotEmpty).join(' · ');
  return {
    'kind': 'quick',
    'items': const <Object>[],
    'total_amount': _money2(total),
    'payment_type': pay.serverType,
    'create_deal': true,
    'comment': text.length > 2000 ? text.substring(0, 2000) : text,
    'document_date': _ymd(today),
    'idempotency_key': 'quick-$key',
    if (docNumber.trim().isNotEmpty) 'document_number': docNumber.trim(),
    if (pay == QuickPay.partial) 'paid_amount': _money2(paid),
    if (pay != QuickPay.cash) 'first_due_date': _ymd(DateTime(today.year, today.month, today.day).add(Duration(days: dueDays))),
    if (pay != QuickPay.debt) 'cashbox_role': 'expense_variable',
  };
}

/// Понятный текст отказа сервера по быстрому приходу (коды как в кассе); null — не из этого списка.
String? quickReceiptRefusal(BuildContext c, String? code) => switch (code) {
  'total_amount_invalid' => c.t5('Сервер не принял сумму прихода — проверьте её.', 'Сервер кирүүнүн суммасын кабыл алган жок — текшериңиз.', 'Server kirim summasini qabul qilmadi — tekshiring.', 'The server did not accept the delivery amount — check it.', 'Sunucu giriş tutarını kabul etmedi — kontrol edin.'),
  'paid_amount_exceeds_total' => c.t5('Оплачено сразу больше суммы прихода.', 'Дароо төлөнгөн сумма кирүүнүн суммасынан чоң.', 'Darhol to‘langan summa kirim summasidan katta.', 'The amount paid now is greater than the delivery total.', 'Hemen ödenen, giriş tutarından büyük.'),
  'payment_type_invalid' => c.t5('Сервер не принял способ оплаты.', 'Сервер төлөм ыкмасын кабыл алган жок.', 'Server to‘lov usulini qabul qilmadi.', 'The server did not accept the payment method.', 'Sunucu ödeme yöntemini kabul etmedi.'),
  _ => null,
};

/// Текст про ввод, который не прошёл проверку.
String quickProblemText(BuildContext c, QuickProblem p) => switch (p) {
  QuickProblem.none => '',
  QuickProblem.noSupplier => c.t5('Выберите поставщика.', 'Жеткирүүчүнү тандаңыз.', 'Yetkazib beruvchini tanlang.', 'Choose a supplier.', 'Tedarikçiyi seçin.'),
  QuickProblem.emptyTotal || QuickProblem.totalNotPositive => c.t5('Введите сумму прихода — больше нуля.', 'Кирүүнүн суммасын киргизиңиз — нөлдөн чоң.', 'Kirim summasini kiriting — noldan katta.', 'Enter the delivery amount — more than zero.', 'Giriş tutarını girin — sıfırdan büyük.'),
  QuickProblem.badTotal => c.t5('Сумма — только цифры.', 'Сумма — цифралар гана.', 'Summa — faqat raqamlar.', 'The amount must be digits only.', 'Tutar yalnızca rakam olmalı.'),
  QuickProblem.totalAmbiguous => c.t5('Напишите сумму без разделителя тысяч: «1000», а не «1,000».', 'Сумманы миңдик бөлгүчсүз жазыңыз: «1000», «1,000» эмес.', 'Summani ming ajratgichsiz yozing: «1000», «1,000» emas.', 'Write the amount without a thousands separator: “1000”, not “1,000”.', 'Tutarı binlik ayırıcısız yazın: «1000», «1,000» değil.'),
  QuickProblem.tooManyDecimals => c.t5('После запятой — не больше двух знаков.', 'Үтүрдөн кийин — эки белгиден көп эмес.', 'Verguldan keyin — ikki belgidan ko‘p emas.', 'No more than two digits after the decimal point.', 'Virgülden sonra en fazla iki basamak.'),
  QuickProblem.tooBigTotal => c.t5('Слишком большая сумма.', 'Өтө чоң сумма.', 'Juda katta summa.', 'The amount is too large.', 'Tutar çok büyük.'),
  QuickProblem.paidNotPositive => c.t5('Укажите, сколько оплачено сразу.', 'Дароо канча төлөнгөнүн жазыңыз.', 'Darhol qancha to‘langanini yozing.', 'Enter how much is paid now.', 'Hemen ne kadar ödendiğini yazın.'),
  QuickProblem.paidNotBelowTotal => c.t5('Оплачено сразу должно быть меньше суммы прихода — иначе выберите «Наличными».', 'Дароо төлөнгөн сумма кирүүнүн суммасынан аз болушу керек — болбосо «Накталай» тандаңыз.', 'Darhol to‘langan summa kirim summasidan kam bo‘lishi kerak — aks holda «Naqd» tanlang.', 'The amount paid now must be below the total — otherwise choose “Cash”.', 'Hemen ödenen tutar toplamdan az olmalı — yoksa «Nakit» seçin.'),
  QuickProblem.badTerm => c.t5('Срок долга — от 1 до 3650 дней.', 'Карыздын мөөнөтү — 1ден 3650 күнгө чейин.', 'Qarz muddati — 1 dan 3650 kungacha.', 'The debt term is from 1 to 3650 days.', 'Borç süresi 1 ile 3650 gün arasında olmalı.'),
  QuickProblem.cashNotAllowed => c.t5('Платить из кассы компании может владелец или администратор. Запишите приход в долг.', 'Компаниянын кассасынан ээси же администратор төлөй алат. Кирүүнү карызга жазыңыз.', 'Kompaniya kassasidan faqat egasi yoki administrator to‘lay oladi. Kirimni qarzga yozing.', 'Only the owner or an administrator can pay from the company till. Record the delivery on credit.', 'Şirket kasasından yalnızca sahip veya yönetici ödeme yapabilir. Girişi veresiye kaydedin.'),
};

/// Репозиторий быстрого прихода: один запрос, ключ повтора живёт 24 часа (как ключ обычной приёмки), пока исход неизвестен.
class QuickReceiptRepository {
  final ApiClient api;
  final AppDatabase db;
  QuickReceiptRepository(this.api, this.db);

  static const pendingKeySetting = 'quickreceipt.pendingKey';

  /// Ключ документа: пока прошлая попытка с тем же составом (подпись) без ответа — тот же ключ, иначе новый.
  Future<String> keyFor(String signature) async {
    try {
      final raw = await db.getSetting(pendingKeySetting);
      if (raw != null && raw.isNotEmpty) {
        final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
        final at = DateTime.tryParse('${m['at']}');
        if (m['sig'] == signature && m['key'] is String && at != null && DateTime.now().difference(at) < const Duration(hours: 24)) return m['key'] as String;
      }
    } catch (e) {
      Audit.logThrottled('quickreceipt.key', 'быстрая приёмка: ключ повтора не прочитан: $e'); // 2026-12-16
    }
    final key = const Uuid().v4();
    try {
      await db.setSetting(pendingKeySetting, jsonEncode({'key': key, 'sig': signature, 'at': DateTime.now().toIso8601String()}));
    } catch (e) {
      Audit.logThrottled('quickreceipt.key', 'быстрая приёмка: ключ повтора не записан: $e');
    }
    return key;
  }

  Future<void> forgetKey() async {
    try {
      await db.setSetting(pendingKeySetting, '');
    } catch (e) {
      Audit.logThrottled('quickreceipt.key', 'быстрая приёмка: ключ повтора не стёрт: $e');
    }
  }

  /// Провести приход. Исключение — ApiException (сервер отказал или нет связи); [AdminReceiveRepository.outcomeUnknown] отличает «ответа нет».
  Future<void> post(String supplierId, Map<String, Object?> body, String key) async {
    await api.post('api/main/suppliers/${Uri.encodeComponent(supplierId)}/receipt/', body: body, headers: {'Idempotency-Key': 'quick-$key'}, timeout: const Duration(seconds: 40));
  }

  /// 2026-12-18 (аудит 18.12): после обрыва ответа — принял ли сервер приход. Как QuickReceiptApi.FindAsync кассы: тот же список GET suppliers/receipts/
  /// (supplier_id, limit 100) и поиск метки `quick:…` в комментарии. true — приход есть, false — нет, null — список не получен (связи всё ещё нет).
  Future<bool?> wasRecorded(String supplierId, String key) async {
    try {
      final data = await api.get('api/main/suppliers/receipts/', query: {'page': 1, 'limit': 100, 'supplier_id': supplierId}, timeout: const Duration(seconds: 20));
      final tag = quickReceiptTag(key).toLowerCase();
      return asList(data).any((r) => (str(r, 'comment') ?? '').toLowerCase().contains(tag));
    } catch (e) {
      Audit.logThrottled('quickreceipt.find', 'быстрая приёмка: проверка прихода после обрыва не удалась: $e');
      return null;
    }
  }
}

final quickReceiptRepoProvider = Provider((ref) => QuickReceiptRepository(ref.watch(apiProvider), ref.watch(databaseProvider)));

class QuickReceiptScreen extends ConsumerStatefulWidget {
  const QuickReceiptScreen({super.key});
  @override
  ConsumerState<QuickReceiptScreen> createState() => _QuickReceiptScreenState();
}

class _QuickReceiptScreenState extends ConsumerState<QuickReceiptScreen> {
  final _total = TextEditingController();
  final _paid = TextEditingController();
  final _docNumber = TextEditingController();
  final _comment = TextEditingController();
  String? _supplierId;
  String _supplierName = '';
  QuickPay _pay = QuickPay.debt;
  int _days = 30;
  bool _busy = false;
  bool _done = false;
  String? _error;

  /// 2026-12-18: ключ последней отправки и ключ, исход которого неизвестен (обрыв) — повтор с ним сначала ищет приход по метке.
  String? _attemptKey;
  String? _unknownKey;

  /// 2026-12-16: перерисовка экрана без setState (храповик кода не растёт): поля меняются, затем [_ping]; тело строится в ListenableBuilder.
  final _r = _Ping();
  void _ping() => _r.ping();
  void _setError(String? e) {
    _error = e;
    _ping();
  }

  static const _terms = [7, 14, 30, 60];

  @override
  void dispose() {
    _total.dispose();
    _paid.dispose();
    _docNumber.dispose();
    _comment.dispose();
    _r.dispose();
    super.dispose();
  }

  bool get _isAdmin => ref.read(sessionProvider)?.isAdmin ?? false;

  /// Что сейчас введено: разбиение или причина отказа.
  QuickReceiptPlan _plan() {
    final total = QuickAmount.parse(_total.text);
    if (total.value == null) return QuickReceiptPlan(_supplierId == null ? QuickProblem.noSupplier : total.problem, 0, 0);
    final paid = _pay == QuickPay.partial ? QuickAmount.parse(_paid.text) : const QuickAmount(0, QuickProblem.none);
    if (_pay == QuickPay.partial && paid.value == null) return QuickReceiptPlan(paid.problem == QuickProblem.emptyTotal ? QuickProblem.paidNotPositive : paid.problem, 0, 0);
    return QuickReceiptPlan.build(pay: _pay, total: total.value!, paidNow: paid.value ?? 0, dueDays: _days, hasSupplier: _supplierId != null, canPayFromCash: _isAdmin);
  }

  Future<void> _pickSupplier() async {
    List<(String, String)> all;
    try {
      all = await ref.read(adminReceiveRepoProvider).suppliers();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
      return;
    }
    if (!mounted) return;
    var q = '';
    final picked = await showModalBottomSheet<(String, String)>(
      context: context,
      isScrollControlled: true,
      builder: (c) => StatefulBuilder(
        builder: (c, set) {
          final rows = all.where((s) => q.isEmpty || s.$2.toLowerCase().contains(q)).toList();
          return ConstrainedBox(
            constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(c).height * .8),
            child: SafeArea(
              child: Padding(
                padding: EdgeInsets.fromLTRB(16, 16, 16, MediaQuery.viewInsetsOf(c).bottom + 8),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    TextField(
                      key: const Key('qrSupplierSearch'),
                      autofocus: true,
                      decoration: InputDecoration(hintText: c.l.pickSupplier, prefixIcon: const Icon(Icons.search_rounded)),
                      onChanged: (v) => set(() => q = v.trim().toLowerCase()),
                    ),
                    const SuppliersCachedBar(),
                    Flexible(
                      child: rows.isEmpty
                          ? Padding(padding: const EdgeInsets.all(24), child: Text(c.l.nothingFound))
                          : ListView(
                              shrinkWrap: true,
                              children: [
                                for (final s in rows)
                                  ListTile(leading: const Icon(Icons.local_shipping_outlined), title: Text(s.$2), onTap: () => Navigator.pop(c, s)),
                              ],
                            ),
                    ),
                  ],
                ),
              ),
            ),
          );
        },
      ),
    );
    if (picked == null) return;
    _supplierId = picked.$1;
    _supplierName = picked.$2;
    _setError(null);
  }

  Future<void> _submit() async {
    if (_busy || _done) return;
    final plan = _plan();
    if (!plan.ok) {
      _setError(quickProblemText(context, plan.problem));
      return;
    }
    final total = QuickAmount.parse(_total.text).value!;
    if (QuickReceiptPlan.isLarge(total) &&
        !await confirmAsk(context, title: context.t5('Очень большая сумма: ${money(total)} сом. Проверьте количество нулей.', 'Өтө чоң сумма: ${money(total)} сом. Нөлдөрдүн санын текшериңиз.', 'Juda katta summa: ${money(total)} so‘m. Nollar sonini tekshiring.', 'A very large amount: ${money(total)} som. Check the number of zeros.', 'Çok büyük tutar: ${money(total)} som. Sıfır sayısını kontrol edin.'), danger: false)) {
      return;
    }
    if (!mounted) return;
    FocusManager.instance.primaryFocus?.unfocus();
    _busy = true;
    _setError(null);
    final repo = ref.read(quickReceiptRepoProvider);
    try {
      final sig = '$_supplierId|${_pay.name}|${total.toStringAsFixed(2)}|${plan.paid.toStringAsFixed(2)}|$_days|${_docNumber.text.trim()}|${_comment.text.trim()}';
      final key = await repo.keyFor(sig);
      final body = quickReceiptBody(pay: _pay, total: total, paid: plan.paid, key: key, today: DateTime.now(), dueDays: _days, docNumber: _docNumber.text, comment: _comment.text);
      // 2026-12-18 (аудит 18.12): повтор после обрыва — сначала ищем уже принятый приход по метке в комментарии (как QuickReceiptApi.FindAsync кассы).
      final adopted = _unknownKey == key && await repo.wasRecorded(_supplierId!, key) == true;
      if (!adopted) {
        _attemptKey = key;
        try {
          await repo.post(_supplierId!, body, key);
        } on ApiException catch (e) {
          // отказ по существу — следующая попытка будет новым документом; без ответа — ключ остаётся для повтора
          if (!AdminReceiveRepository.outcomeUnknown(e)) await repo.forgetKey();
          rethrow;
        }
      }
      _unknownKey = null;
      await repo.forgetKey();
      unawaited(Audit.log('receive', 'Быстрая приёмка: $_supplierName · ${_pay.serverType}', amount: total));
      if (!mounted) return;
      _done = true;
      _ping();
      toast(context, context.t5('Приход записан: ${money(total)} сом', 'Кирүү жазылды: ${money(total)} сом', 'Kirim yozildi: ${money(total)} so‘m', 'Delivery recorded: ${money(total)} som', 'Giriş kaydedildi: ${money(total)} som'));
    } on ApiException catch (e) {
      unawaited(Audit.log('error', 'Быстрая приёмка не записана: ${e.status} ${e.message}'));
      final unknown = AdminReceiveRepository.outcomeUnknown(e);
      // 2026-12-18 (аудит 18.12): ответа нет — спрашиваем сервер, записан ли приход (метка `quick:…` в комментарии), и говорим человеку прямо.
      bool? recorded;
      if (unknown && _attemptKey != null && _supplierId != null) {
        _unknownKey = _attemptKey;
        recorded = await repo.wasRecorded(_supplierId!, _attemptKey!);
        if (recorded == true) {
          _unknownKey = null;
          await repo.forgetKey();
        }
      }
      if (!mounted) return;
      if (recorded == true) {
        unawaited(Audit.log('receive', 'Быстрая приёмка (найден после обрыва): $_supplierName · ${_pay.serverType}', amount: total));
        _done = true;
        _ping();
        toast(context, context.t5('Приход записан: ${money(total)} сом', 'Кирүү жазылды: ${money(total)} сом', 'Kirim yozildi: ${money(total)} so‘m', 'Delivery recorded: ${money(total)} som', 'Giriş kaydedildi: ${money(total)} som'));
        return;
      }
      final unsupported = e.status == 404 || e.status == 405;
      _setError(
        recorded == false
            ? context.t5(
                'Не записан: сервер приход не принял. Можно повторить — документ не задвоится.',
                'Жазылган жок: сервер кирүүнү кабыл алган жок. Кайра аракет кылса болот — документ эки эсе болбойт.',
                'Yozilmadi: server kirimni qabul qilmadi. Qayta urinish mumkin — hujjat ikkilanmaydi.',
                'Not recorded: the server did not accept the delivery. You can retry — the document will not be duplicated.',
                'Kaydedilmedi: sunucu girişi kabul etmedi. Tekrar denenebilir — belge çoğalmaz.',
              )
            : unknown
            ? context.t5(
                'Нет связи или сервер не ответил. Приход мог записаться: загляните в «Журнал закупок». Повторное нажатие не задвоит документ.',
                'Байланыш жок же сервер жооп берген жок. Кирүү жазылып калышы мүмкүн: «Сатып алуу журналын» караңыз. Кайра басуу документти эки эсе кылбайт.',
                'Aloqa yo‘q yoki server javob bermadi. Kirim yozilgan bo‘lishi mumkin: «Xaridlar jurnali»ni ko‘ring. Qayta bosish hujjatni ikkilantirmaydi.',
                'No connection or the server did not answer. The delivery may have been recorded: check the purchase journal. Pressing again will not duplicate it.',
                'Bağlantı yok ya da sunucu yanıt vermedi. Giriş kaydedilmiş olabilir: alış günlüğüne bakın. Tekrar basmak belgeyi çoğaltmaz.',
              )
            : unsupported
            ? context.t5('Сервер пока не принимает приход одной суммой.', 'Сервер азырынча бир сумма менен кирүүнү кабыл албайт.', 'Server hozircha bitta summadagi kirimni qabul qilmaydi.', 'The server does not accept a one-amount delivery yet.', 'Sunucu henüz tek tutarlık girişi kabul etmiyor.')
            : (quickReceiptRefusal(context, e.code) ?? e.message),
      );
    } finally {
      if (mounted) {
        _busy = false;
        _ping();
      }
    }
  }

  Widget _payChip(String label, QuickPay p, {bool enabled = true}) => ChoiceChip(
    key: Key('qrPay_${p.name}'),
    label: Text(label),
    selected: _pay == p,
    onSelected: enabled && !_busy && !_done
        ? (_) {
            _pay = p;
            _ping();
          }
        : null,
  );

  @override
  Widget build(BuildContext context) => ListenableBuilder(listenable: Listenable.merge([_r, _total, _paid]), builder: (c, _) => _scaffold(c));

  Widget _scaffold(BuildContext context) {
    final l = context.l;
    final admin = _isAdmin;
    final plan = _plan();
    final totalOk = QuickAmount.parse(_total.text).value;
    final locked = _busy || _done;
    return Scaffold(
      appBar: ScreenTitle(context.t5('Быстрая приёмка', 'Тез кабыл алуу', 'Tezkor qabul', 'Quick receiving', 'Hızlı mal kabul')),
      body: SafeArea(
        child: Align(
          alignment: Alignment.topCenter,
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 560),
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
              children: [
                Text(
                  context.t5(
                    'Приход одной суммой, без товаров: остатки на складе не меняются, записываются приход и деньги или долг поставщику.',
                    'Бир сумма менен кирүү, товарсыз: кампадагы калдык өзгөрбөйт, кирүү жана акча же жеткирүүчүгө карыз жазылат.',
                    'Bitta summadagi kirim, tovarsiz: ombordagi qoldiq o‘zgarmaydi, kirim va pul yoki yetkazib beruvchiga qarz yoziladi.',
                    'A delivery as one amount, without goods: stock does not change; the delivery and the money or the supplier debt are recorded.',
                    'Tek tutarlık giriş, ürünsüz: stok değişmez; giriş ile para veya tedarikçi borcu kaydedilir.',
                  ),
                  style: TextStyle(fontSize: 13, color: context.pal.textSoft),
                ),
                const SizedBox(height: 12),
                OutlinedButton.icon(
                  key: const Key('qrSupplier'),
                  style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48), alignment: Alignment.centerLeft),
                  onPressed: locked ? null : _pickSupplier,
                  icon: const Icon(Icons.local_shipping_outlined),
                  label: Text(_supplierId == null ? l.pickSupplier : _supplierName, maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
                FieldLabel(context.t5('Сумма прихода', 'Кирүүнүн суммасы', 'Kirim summasi', 'Delivery amount', 'Giriş tutarı')),
                TextField(
                  key: const Key('qrTotal'),
                  controller: _total,
                  enabled: !locked,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  inputFormatters: [numberLimit(NumKind.money)],
                  decoration: InputDecoration(hintText: '0', suffixText: l.som),
                  onChanged: (_) => _setError(null),
                ),
                FieldLabel(context.t5('Оплата', 'Төлөм', 'To‘lov', 'Payment', 'Ödeme')),
                Wrap(
                  spacing: 8,
                  runSpacing: 4,
                  children: [
                    _payChip(context.t5('Наличными', 'Накталай', 'Naqd', 'Cash', 'Nakit'), QuickPay.cash, enabled: admin),
                    _payChip(context.t5('В долг', 'Карызга', 'Qarzga', 'On credit', 'Veresiye'), QuickPay.debt),
                    _payChip(context.t5('Часть сразу', 'Бир бөлүгү дароо', 'Bir qismi darhol', 'Part now', 'Bir kısmı hemen'), QuickPay.partial, enabled: admin),
                  ],
                ),
                if (!admin)
                  Padding(
                    padding: const EdgeInsets.only(top: 6),
                    child: Text(quickProblemText(context, QuickProblem.cashNotAllowed), style: TextStyle(fontSize: 12, color: context.pal.textSoft)),
                  ),
                if (_pay == QuickPay.partial) ...[
                  FieldLabel(context.t5('Оплачено сразу', 'Дароо төлөнгөн', 'Darhol to‘langan', 'Paid now', 'Hemen ödenen')),
                  TextField(
                    key: const Key('qrPaid'),
                    controller: _paid,
                    enabled: !locked,
                    keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    inputFormatters: [numberLimit(NumKind.money)],
                    decoration: InputDecoration(hintText: '0', suffixText: l.som),
                    onChanged: (_) => _setError(null),
                  ),
                ],
                if (_pay != QuickPay.cash) ...[
                  FieldLabel(context.t5('Срок долга', 'Карыздын мөөнөтү', 'Qarz muddati', 'Debt term', 'Borç süresi')),
                  Wrap(
                    spacing: 8,
                    runSpacing: 4,
                    children: [
                      for (final d in _terms)
                        ChoiceChip(
                          key: Key('qrTerm_$d'),
                          label: Text(context.t5('$d дн.', '$d күн', '$d kun', '$d d', '$d gün')),
                          selected: _days == d,
                          onSelected: locked
                              ? null
                              : (_) {
                                  _days = d;
                                  _ping();
                                },
                        ),
                    ],
                  ),
                ],
                FieldLabel(context.t5('№ накладной поставщика (необязательно)', 'Жеткирүүчүнүн накладной № (милдеттүү эмес)', 'Yetkazib beruvchining nakladnoy № (majburiy emas)', 'Supplier invoice no. (optional)', 'Tedarikçi fatura no. (isteğe bağlı)')),
                TextField(key: const Key('qrDocNumber'), controller: _docNumber, enabled: !locked, decoration: const InputDecoration()),
                FieldLabel(context.t5('Комментарий (необязательно)', 'Комментарий (милдеттүү эмес)', 'Izoh (majburiy emas)', 'Comment (optional)', 'Not (isteğe bağlı)')),
                TextField(key: const Key('qrComment'), controller: _comment, enabled: !locked, decoration: const InputDecoration(), maxLines: 2, minLines: 1),
                if (totalOk != null && plan.ok) ...[
                  const SizedBox(height: 12),
                  Panel(
                    key: const Key('qrSummary'),
                    child: Text(
                      _pay == QuickPay.cash
                          ? context.t5('Оплачивается сразу: ${money(plan.paid)} сом', 'Дароо төлөнөт: ${money(plan.paid)} сом', 'Darhol to‘lanadi: ${money(plan.paid)} so‘m', 'Paid now: ${money(plan.paid)} som', 'Hemen ödenir: ${money(plan.paid)} som')
                          : context.t5(
                              'Сразу: ${money(plan.paid)} сом · в долг: ${money(plan.debt)} сом',
                              'Дароо: ${money(plan.paid)} сом · карызга: ${money(plan.debt)} сом',
                              'Darhol: ${money(plan.paid)} so‘m · qarzga: ${money(plan.debt)} so‘m',
                              'Now: ${money(plan.paid)} som · on credit: ${money(plan.debt)} som',
                              'Hemen: ${money(plan.paid)} som · veresiye: ${money(plan.debt)} som',
                            ),
                      style: const TextStyle(fontWeight: FontWeight.w700),
                    ),
                  ),
                ],
                if (_error != null) ...[
                  const SizedBox(height: 12),
                  Container(
                    key: const Key('qrError'),
                    padding: const EdgeInsets.all(12),
                    decoration: BoxDecoration(color: context.pal.danger.withValues(alpha: .1), borderRadius: BorderRadius.circular(12)),
                    child: Text(_error!, style: TextStyle(color: context.pal.danger, fontWeight: FontWeight.w600)),
                  ),
                ],
                const SizedBox(height: 16),
                FilledButton(
                  key: const Key('qrSubmit'),
                  style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
                  onPressed: _busy ? null : (_done ? () => Navigator.of(context).maybePop(true) : _submit),
                  child: _busy
                      ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5))
                      : Text(_done ? l.done : context.t5('Принять', 'Кабыл алуу', 'Qabul qilish', 'Receive', 'Kabul et')),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Сигнал «перерисуй экран» (вместо setState).
class _Ping extends ChangeNotifier {
  void ping() => notifyListeners();
}
