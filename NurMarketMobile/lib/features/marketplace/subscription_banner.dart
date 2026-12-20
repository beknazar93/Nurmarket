import 'dart:async' show unawaited;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/modules/subscription_end.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/ui.dart';
import 'subscription_screen.dart';

/// 2026-12-19 (аудит тарифов 19.12, п. 1): «Подписка до ДД.ММ.ГГГГ» и напоминание за 7 / 3 / 1 день на главной и в «Управлении» — как в кассе
/// (`BillingAccess.ReminderStep`, плашка в программе владельца). Только владельцу и администратору (кассиру — ничего). Нажатие открывает оплату
/// ([SubscriptionScreen]). Дальше 7 дней — тонкая строка с датой; 7 / 3 / 1 день — карточка с кнопкой «Оплатить» (закрывается крестиком до следующего
/// запуска); просрочена — карточка без крестика. Продажу и оплату не перекрывает. Состояние — в [SubscriptionEnd] (ValueNotifier), без setState.
String subscriptionLineText(BuildContext c, DateTime end) {
  final d = SubscriptionEnd.format(end);
  return c.t5('Подписка до $d', 'Жазылуу $d чейин', 'Obuna $d gacha', 'Subscription until $d', 'Abonelik: $d tarihine kadar');
}

/// «Заканчивается через N дн.» / «завтра» / «сегодня» / «Подписка истекла» (как `BillingAccess.ReminderText` кассы).
String subscriptionReminderText(BuildContext c, int days) {
  if (days < 0) return c.t5('Подписка истекла', 'Жазылуу мөөнөтү бүттү', 'Obuna muddati tugadi', 'Subscription expired', 'Abonelik sona erdi');
  if (days == 0) return c.t5('Подписка заканчивается сегодня', 'Жазылуу бүгүн бүтөт', 'Obuna bugun tugaydi', 'Subscription ends today', 'Abonelik bugün bitiyor');
  if (days == 1) return c.t5('Подписка заканчивается завтра', 'Жазылуу эртең бүтөт', 'Obuna ertaga tugaydi', 'Subscription ends tomorrow', 'Abonelik yarın bitiyor');
  return c.t5('Подписка заканчивается через $days дн.', 'Жазылуу $days күндөн кийин бүтөт', 'Obuna $days kundan keyin tugaydi', 'Subscription ends in $days days', 'Abonelik $days gün içinde bitiyor');
}

/// 2026-12-19 (льгота 3 дня, как `BillingAccess.GraceText` кассы): «Подписка закончилась 19.12 — оплатите, осталось 2 дн.»
String subscriptionGraceText(BuildContext c, DateTime end, int left) {
  final d = SubscriptionEnd.formatShort(end);
  return c.t5(
    'Подписка закончилась $d — оплатите, осталось $left дн.',
    'Жазылуу $d бүттү — төлөңүз, $left күн калды.',
    'Obuna $d sanasida tugadi — to‘lang, $left kun qoldi.',
    'Subscription ended on $d — please pay, $left days left.',
    'Abonelik $d tarihinde bitti — lütfen ödeyin, $left gün kaldı.',
  );
}

String subscriptionPayLabel(BuildContext c) => c.t5('Оплатить', 'Төлөө', 'To‘lash', 'Pay', 'Öde');

/// Пункт меню «Оплата тарифа» (и заголовок экрана оплаты в меню владельца).
String subscriptionMenuTitle(BuildContext c) => c.t5('Оплата тарифа', 'Тариф төлөмү', 'Tarif to‘lovi', 'Plan payment', 'Tarife ödeme');

/// Условный адрес пункта меню «Оплата тарифа»: в роутере его нет (счёт маршрутов в тестах не меняем), меню открывает экран напрямую.
/// Доступ — как у Маркетплейса: владелец и администратор (см. `Session.canRoute`).
const subscriptionRoute = '/admin/subscription';

void openSubscription(BuildContext context) => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const SubscriptionScreen()));

class SubscriptionBanner extends ConsumerStatefulWidget {
  final EdgeInsetsGeometry margin;
  const SubscriptionBanner({super.key, this.margin = EdgeInsets.zero});
  @override
  ConsumerState<SubscriptionBanner> createState() => _SubscriptionBannerState();
}

class _SubscriptionBannerState extends ConsumerState<SubscriptionBanner> {
  late final ApiClient _api;
  late final AppDatabase _db;
  late final AppLifecycleListener _lifecycle;

  @override
  void initState() {
    super.initState();
    _api = ref.read(apiProvider);
    _db = ref.read(databaseProvider);
    _lifecycle = AppLifecycleListener(onResume: _refresh); // вернулись в приложение — срок могли продлить на сайте
    WidgetsBinding.instance.addPostFrameCallback((_) => _refresh());
  }

  @override
  void dispose() {
    _lifecycle.dispose();
    super.dispose();
  }

  void _refresh() {
    if (!mounted) return;
    final s = ref.read(sessionProvider);
    if (s == null || !s.isOwnerOrAdminRole) return;
    unawaited(SubscriptionEnd.ensure(_api, _db, OutboxMeta.ownerOf(s)));
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(sessionProvider.select((s) => s == null || !s.isOwnerOrAdminRole ? '' : OutboxMeta.ownerOf(s)), (_, who) {
      if (who.isNotEmpty) _refresh(); // другой аккаунт или роль — спросить заново
    });
    final s = ref.watch(sessionProvider);
    if (s == null || !s.isOwnerOrAdminRole) return const SizedBox.shrink();
    final owner = OutboxMeta.ownerOf(s);
    return ListenableBuilder(
      listenable: Listenable.merge([SubscriptionEnd.state, SubscriptionEnd.hiddenStep]),
      builder: (c, _) {
        final end = SubscriptionEnd.endFor(owner);
        if (end == null) return const SizedBox.shrink();
        final now = SubscriptionEnd.now(); // 2026-12-19: не меньше последнего серверного времени (часы телефона назад срок не продлевают)
        final days = SubscriptionEnd.daysLeft(end, now);
        final phase = SubscriptionEnd.phase(end, now);
        // 2026-12-19: срок вышел — «льгота» (3 дня) и «вышла» не закрываются крестиком; до конца срока — ступени 7/3/1
        final step = phase == SubscriptionPhase.active ? SubscriptionEnd.reminderStep(days) : -1;
        final card = step != 0 && step != SubscriptionEnd.hiddenStep.value;
        return Padding(padding: widget.margin, child: card ? _card(c, end, days, step, phase, SubscriptionEnd.graceDaysLeft(end, now)) : _line(c, end));
      },
    );
  }

  Widget _line(BuildContext c, DateTime end) {
    final p = c.pal;
    return Material(
      color: Colors.transparent,
      child: InkWell(
        key: const Key('subBannerLine'),
        borderRadius: BorderRadius.circular(12),
        onTap: () => openSubscription(c),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 44),
          child: Row(
            children: [
              Icon(Icons.event_available_rounded, size: 18, color: p.textSoft),
              const SizedBox(width: 8),
              Expanded(child: Text(subscriptionLineText(c, end), style: TextStyle(fontSize: 12.5, color: p.textSoft), maxLines: 2, overflow: TextOverflow.ellipsis)),
              Icon(Icons.chevron_right_rounded, size: 20, color: p.textSoft),
            ],
          ),
        ),
      ),
    );
  }

  Widget _card(BuildContext c, DateTime end, int days, int step, SubscriptionPhase phase, int graceLeft) {
    final p = c.pal;
    final expired = step < 0; // льгота и «вышла» — красная карточка без крестика
    final accent = expired ? p.danger : p.warn;
    return Container(
      key: const Key('subBanner'),
      width: double.infinity,
      padding: const EdgeInsets.fromLTRB(14, 12, 6, 12),
      decoration: BoxDecoration(color: expired ? p.dangerSoft : p.warnSoft, borderRadius: BorderRadius.circular(16)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Padding(padding: const EdgeInsets.only(top: 2), child: Icon(Icons.event_busy_rounded, size: 20, color: accent)),
              const SizedBox(width: 8),
              Expanded(
                child: Padding(
                  padding: const EdgeInsets.only(top: 2),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(phase == SubscriptionPhase.grace ? subscriptionGraceText(c, end, graceLeft) : subscriptionReminderText(c, days), key: const Key('subBannerText'), style: const TextStyle(fontSize: 14.5, fontWeight: FontWeight.w800)),
                      const SizedBox(height: 2),
                      Text(subscriptionLineText(c, end), style: const TextStyle(fontSize: 13)),
                    ],
                  ),
                ),
              ),
              if (!expired)
                IconButton(
                  key: const Key('subBannerClose'),
                  tooltip: c.t5('Скрыть', 'Жашыруу', 'Yashirish', 'Hide', 'Gizle'),
                  constraints: const BoxConstraints(minWidth: 44, minHeight: 44),
                  icon: const Icon(Icons.close_rounded, size: 20),
                  onPressed: () => SubscriptionEnd.hiddenStep.value = step,
                ),
            ],
          ),
          const SizedBox(height: 8),
          Padding(
            padding: const EdgeInsets.only(right: 8),
            child: FilledButton(
              key: const Key('subBannerPay'),
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)),
              onPressed: () => openSubscription(c),
              child: Text(subscriptionPayLabel(c), textAlign: TextAlign.center),
            ),
          ),
        ],
      ),
    );
  }
}
