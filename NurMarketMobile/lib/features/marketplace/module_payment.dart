import 'dart:convert';

import '../../core/api/api_client.dart';
import '../../core/api/server_capabilities.dart';
import '../../core/api/session_store.dart';
import '../../core/db/database.dart';
import '../../core/util/audit.dart';
import 'billing.dart';

// 2026-12-13: оплата платного модуля Маркетплейса по QR ELQR. Расчёт, счёт и статус — те же вызовы billing/invoices/, что у подписки
// (BillingRepository.quoteModules / createModulesInvoice / invoice), здесь — разбор ответов и ошибок, подсказка из 402 и память о неоплаченном
// счёте (чтобы закрытие экрана или обрыв связи не вели к двойной оплате). Суммы считает только сервер.

/// Признак сервера, что оплата модулей по QR включена (billing_elqr в capabilities).
const billingElqrFlag = 'billing_elqr';

/// Подсказка из ответа 402 `payment_required` (поле `pay`): сумма, дни, текст. Имена полей не закреплены — читаем терпимо; нет `pay` — пусто.
class ModulePayHint {
  final double? amount;
  final int? days;
  final String? text;
  const ModulePayHint({this.amount, this.days, this.text});

  static const none = ModulePayHint();
  bool get isEmpty => amount == null && days == null && (text ?? '').isEmpty;

  static ModulePayHint parse(Object? pay, {String lang = 'ru'}) {
    if (pay is String) return ModulePayHint(text: pay.trim().isEmpty ? null : pay.trim());
    if (pay is! Map) return none;
    Object? first(List<String> keys) {
      for (final k in keys) {
        final v = pay[k];
        if (v != null && '$v'.trim().isNotEmpty) return v;
      }
      return null;
    }

    final a = first(const ['amount', 'sum', 'total', 'price']);
    final d = first(const ['days', 'period_days', 'term_days']);
    final t = first(const ['text', 'notice', 'message', 'detail', 'description']);
    String? text;
    if (t is Map) {
      final v = t[lang] ?? t['ru'] ?? t['en'];
      text = v == null || '$v'.trim().isEmpty ? null : '$v'.trim();
    } else if (t != null) {
      text = '$t'.trim();
    }
    return ModulePayHint(
      amount: a is num ? a.toDouble() : double.tryParse('${a ?? ''}'.replaceAll(',', '.')),
      days: d is num ? d.toInt() : int.tryParse('${d ?? ''}'),
      text: text,
    );
  }
}

/// Итог экрана оплаты для вызвавшего экрана.
enum ModulePayOutcome { paid, alreadyActive, enableDirect, closed }

/// Разбор ошибок оплаты модуля: 409 module_no_payment / module_already_active / subscription_inactive / module_unknown и общие ошибки счёта.
enum ModulePayError { noPayment, alreadyActive, subscriptionInactive, unknownModule, unavailable, noRights, tooMany, bankUnavailable, noConnection, other }

ModulePayError classifyModulePay(Object e) {
  if (e is! ApiException) return ModulePayError.noConnection;
  switch (e.code) {
    case 'module_no_payment':
      return ModulePayError.noPayment;
    case 'module_already_active':
      return ModulePayError.alreadyActive;
    case 'subscription_inactive':
      return ModulePayError.subscriptionInactive;
    case 'module_unknown':
      return ModulePayError.unknownModule;
    case 'billing_unavailable':
      return ModulePayError.unavailable;
    case 'too_many_invoices':
      return ModulePayError.tooMany;
    case 'bank_unavailable':
      return ModulePayError.bankUnavailable;
  }
  return switch (e.status) {
    null || 408 => ModulePayError.noConnection,
    403 => ModulePayError.noRights,
    429 => ModulePayError.tooMany,
    502 => ModulePayError.bankUnavailable,
    int s when s >= 500 => ModulePayError.noConnection,
    _ => ModulePayError.other,
  };
}

/// Ответ сервера определённый (не обрыв связи и не сбой сервера): следующая попытка идёт новым счётом и новым ключом.
bool isDefiniteAnswer(Object e) => e is ApiException && e.status != null && e.status! < 500 && e.status != 408 && e.status != 429;

/// Можно ли предложить оплату модуля по QR: признак billing_elqr, владелец или администратор, billing/config available.
/// Любой сбой — false: тогда всё идёт по-старому (текст сервера, поддержка).
Future<bool> canPayModules(Session? s, BillingRepository repo) async {
  if (s == null || !s.isAdmin || !ServerCapabilities.has(billingElqrFlag)) return false;
  try {
    return (await repo.config()).available;
  } catch (e) {
    Audit.log('error', 'billing: canPayModules: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
    return false;
  }
}

/// Память о неоплаченной попытке по модулю (в настройках телефона, по аккаунту): ключ повтора и номер счёта.
/// Нужна, чтобы повторное нажатие, обрыв связи, закрытие экрана и перезапуск не создавали второй счёт и не теряли оплату.
class ModulePayAttempt {
  final String key;
  final String? invoiceId;
  const ModulePayAttempt(this.key, [this.invoiceId]);
}

class ModulePayStore {
  final AppDatabase? _db;
  final String owner;
  ModulePayStore(this._db, this.owner);

  String _k(String moduleId) => 'marketplace.modpay.v1.$owner.$moduleId';

  Future<ModulePayAttempt?> load(String moduleId) async {
    try {
      final raw = await _db?.getSetting(_k(moduleId));
      if (raw == null || raw.isEmpty) return null;
      final m = jsonDecode(raw);
      if (m is! Map || '${m['key'] ?? ''}'.isEmpty) return null;
      final id = '${m['invoice_id'] ?? ''}';
      return ModulePayAttempt('${m['key']}', id.isEmpty ? null : id);
    } catch (e) {
      Audit.log('error', 'billing: ModulePayStore.load: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
      return null;
    }
  }

  Future<void> save(String moduleId, ModulePayAttempt a) async {
    try {
      await _db?.setSetting(_k(moduleId), jsonEncode({'key': a.key, 'invoice_id': a.invoiceId ?? '', 'at': DateTime.now().toIso8601String()}));
    } catch (e) {
      // память — защита от двойной оплаты; без неё работает ключ экрана
      Audit.log('error', 'billing: ModulePayStore.save: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
    }
  }

  /// Попытка закончена (оплачено, истёк, отменён): следующая начнётся новым ключом.
  Future<void> clear(String moduleId) async {
    try {
      await _db?.setSetting(_k(moduleId), '');
    } catch (e) {
      Audit.log('error', 'billing: ModulePayStore.clear: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
    }
  }
}
