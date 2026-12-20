import 'dart:convert' show jsonDecode;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/session_store.dart';
import '../../core/db/database.dart';
import '../../core/modules/func_modules.dart';
import '../../core/modules/paid_tools.dart';
import '../../core/modules/tariff_grace.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';

export '../../core/modules/paid_tools.dart' show PaidTool, PaidTools;

/// 2026-12-13 (тарифы в мобилке как в кассе): общий вид закрытого платного инструмента — замок у пункта, окно «подключается отдельно» (владельцу и
/// администратору — «Подключить» ведёт на страницу модуля в Маркетплейсе, кассиру — «Обратитесь к владельцу»), экран для прямых переходов и предупреждение
/// о конце 30-дневной льготы. Правило «закрыто или нет» — только в PaidTools; продажа и оплата сюда не входят.

String paidToolName(BuildContext c, PaidTool t) => switch (t) {
  PaidTool.whRevision => c.t5('Ревизия', 'Ревизия', 'Inventarizatsiya', 'Stock count', 'Sayım'),
  PaidTool.whBulkImport => c.t5('Массовая загрузка', 'Жалпы жүктөө', 'Ommaviy yuklash', 'Bulk import', 'Toplu yükleme'),
  PaidTool.whAnalytics => c.t5('Аналитика склада', 'Кампанын аналитикасы', 'Ombor tahlili', 'Stock analytics', 'Depo analitiği'),
  PaidTool.whExpiry => c.t5('Срок годности', 'Жарамдуулук мөөнөтү', 'Yaroqlilik muddati', 'Expiry dates', 'Son kullanma tarihi'),
  PaidTool.priceCheck => c.t5('Проверка цены', 'Бааны текшерүү', 'Narxni tekshirish', 'Price check', 'Fiyat sorgulama'),
  PaidTool.parkedReceipts => c.t5('Отложенные чеки', 'Калтырылган чектер', 'Kechiktirilgan cheklar', 'Held receipts', 'Bekletilen fişler'),
  PaidTool.menuRestock => c.t5('Заказ поставщику', 'Жеткирүүчүгө заказ', 'Yetkazib beruvchiga buyurtma', 'Supplier order', 'Tedarikçi siparişi'),
  PaidTool.menuQuickReceipt => c.t5('Быстрая приёмка', 'Тез кабыл алуу', 'Tezkor qabul', 'Quick receiving', 'Hızlı mal kabul'),
  PaidTool.menuMinOrder => c.t5('Заказ по минимуму', 'Минимум боюнча заказ', 'Minimum bo‘yicha buyurtma', 'Order to minimum', 'Asgariye göre sipariş'),
  PaidTool.menuAbc => c.t5('ABC-анализ', 'ABC-талдоо', 'ABC-tahlil', 'ABC analysis', 'ABC analizi'),
  PaidTool.menuSalary => c.t5('Зарплата и табель', 'Айлык жана табель', 'Maosh va tabel', 'Payroll and timesheet', 'Maaş ve çizelge'),
  PaidTool.employees => c.t5('Сотрудники и доступы', 'Кызматкерлер жана жеткиликтүүлүк', 'Xodimlar va ruxsatlar', 'Staff and access', 'Personel ve erişim'),
  PaidTool.menuShowcase => c.t5('Заказы с сайта', 'Сайттан заказдар', 'Saytdan buyurtmalar', 'Website orders', 'Siteden siparişler'), // 2026-12-19
  PaidTool.customerDisplay => c.t5('Экран покупателя', 'Сатып алуучунун экраны', 'Xaridor ekrani', 'Customer display', 'Müşteri ekranı'), // 2026-12-19
};

String _priceLine(BuildContext c, double? price) {
  if (price == null) {
    return c.t5('Цену покажет Маркетплейс (с сервера).', 'Баасын Маркетплейс көрсөтөт (серверден).', 'Narxni Marketpleys ko‘rsatadi (serverdan).', 'The price is shown in the Marketplace (from the server).', 'Fiyatı Marketplace gösterir (sunucudan).');
  }
  final text = price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2);
  return c.t5('Цена с сервера: $text сом в месяц.', 'Серверден баасы: айына $text сом.', 'Serverdagi narx: oyiga $text so‘m.', 'Price from the server: $text som per month.', 'Sunucudaki fiyat: ayda $text som.');
}

String paidToolBody(BuildContext c, PaidTool t, {required bool canConnect}) {
  final what = canConnect
      ? c.t5(
          'Эта функция подключается отдельно. Подключите модуль в Маркетплейсе — он откроет её сразу.',
          'Бул функция өзүнчө туташтырылат. Модулду Маркетплейстен туташтырыңыз — ал аны дароо ачат.',
          'Bu funksiya alohida ulanadi. Modulni Marketpleysda ulang — u darhol ochadi.',
          'This feature is connected separately. Connect the module in the Marketplace and it opens right away.',
          'Bu özellik ayrıca bağlanır. Modülü Marketplace’ten bağlayın, hemen açılır.',
        )
      : c.t5(
          'Эта функция подключается отдельно. Обратитесь к владельцу.',
          'Бул функция өзүнчө туташтырылат. Ээсине кайрылыңыз.',
          'Bu funksiya alohida ulanadi. Egasiga murojaat qiling.',
          'This feature is connected separately. Ask the owner.',
          'Bu özellik ayrıca bağlanır. Sahibine başvurun.',
        );
  if (t != PaidTool.employees) return what;
  return '$what ${c.t5('Добавить сотрудника (до ${PaidTools.staffFree} вместе с владельцем) можно и без модуля.', 'Кызматкер кошуу (ээси менен ${PaidTools.staffFree}ке чейин) модулсуз да мүмкүн.', 'Xodim qo‘shish (egasi bilan ${PaidTools.staffFree} tagacha) modulsiz ham mumkin.', 'Adding an employee (up to ${PaidTools.staffFree} with the owner) works without the module.', 'Çalışan eklemek (sahibiyle birlikte ${PaidTools.staffFree}’e kadar) modülsüz de çalışır.')}';
}

/// Страница модуля в Маркетплейсе; если сервер такого модуля не прислал — общий Маркетплейс.
String paidToolMarketRoute(PaidTool t) {
  final id = PaidTools.moduleOf(t);
  return FuncModules.snapshot?.item(id) != null ? '/admin/marketplace?module=$id' : '/admin/marketplace';
}

bool _canConnect(Session? s) => s?.isAdmin ?? false;

/// Окно «подключается отдельно». Владелец и администратор — «Подключить» (страница модуля), кассир — только «Обратитесь к владельцу».
Future<void> showToolLockedDialog(BuildContext context, PaidTool tool) async {
  final container = ProviderScope.containerOf(context);
  final canConnect = _canConnect(container.read(sessionProvider));
  final price = FuncModules.snapshot?.item(PaidTools.moduleOf(tool))?.price;
  final go = await showDialog<bool>(
    context: context,
    builder: (c) => AlertDialog(
      key: const Key('toolLockedDialog'),
      title: Text(paidToolName(c, tool), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
      scrollable: true,
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(paidToolBody(c, tool, canConnect: canConnect)),
          if (canConnect) ...[const SizedBox(height: 10), Text(_priceLine(c, price), style: TextStyle(color: c.pal.textSoft))],
        ],
      ),
      actions: [
        TextButton(style: TextButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(c, false), child: Text(c.l.cancel)),
        if (canConnect)
          FilledButton(
            key: const Key('toolLockedConnect'),
            style: FilledButton.styleFrom(minimumSize: const Size(64, 48)),
            onPressed: () => Navigator.pop(c, true),
            child: Text(c.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
          ),
      ],
    ),
  );
  if (go == true && context.mounted) await context.push(paidToolMarketRoute(tool));
}

/// true — инструмент открыт; иначе показывает окно «подключается отдельно» и возвращает false.
Future<bool> ensureToolOpen(BuildContext context, PaidTool tool) async {
  if (PaidTools.isOpen(tool)) return true;
  await showToolLockedDialog(context, tool);
  return false;
}

/// Перейти в раздел из меню: закрытый платный раздел вместо перехода показывает окно «подключается отдельно». «Ревизия» с незаконченным
/// черновиком пересчёта открывается (её можно завершить).
Future<void> openGated(BuildContext context, String route, {bool go = false}) async {
  final tool = PaidTools.toolForRoute(route);
  if (tool != null && PaidTools.isLocked(tool)) {
    final keep = tool == PaidTool.whRevision && await auditDraftExists(ProviderScope.containerOf(context).read(databaseProvider));
    if (!keep) {
      if (context.mounted) await showToolLockedDialog(context, tool);
      return;
    }
  }
  if (!context.mounted) return;
  if (go) {
    context.go(route);
  } else {
    await context.push(route);
  }
}

/// Есть незаконченный пересчёт (`audit.draft` с посчитанными товарами) — его можно завершить и на закрытой «Ревизии».
Future<bool> auditDraftExists(AppDatabase db) async {
  try {
    final raw = await db.getSetting('audit.draft');
    if (raw == null || raw.isEmpty) return false;
    return ((jsonDecode(raw) as Map)['counted'] as Map?)?.isNotEmpty ?? false;
  } catch (_) {
    return false;
  }
}

/// Подпись пункта меню: если раздел [route] сейчас закрыт — с замком (обновляется при смене тарифа, модулей и льготы).
class PaidLockLabel extends StatelessWidget {
  final String? route;
  final PaidTool? tool; // для действий без адреса (например «Отложить чек»)
  final Widget child;
  const PaidLockLabel({super.key, this.route, this.tool, required this.child});

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: PaidTools.changes,
    builder: (c, _) {
      final locked = tool != null ? PaidTools.isLocked(tool!) : PaidTools.routeLocked(route ?? '');
      if (!locked) return child;
      return Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(Icons.lock_outline_rounded, size: 14, color: c.pal.textSoft, key: Key('lock${route ?? tool!.name}')),
          const SizedBox(width: 3),
          Flexible(child: child),
        ],
      );
    },
  );
}

/// Экран для прямых переходов (голосовой помощник, поиск, уведомления, ссылки) на закрытый платный раздел.
class ToolLockedScreen extends ConsumerWidget {
  static const path = '/tool-locked';
  final PaidTool tool;
  const ToolLockedScreen({super.key, required this.tool});

  static String location(PaidTool t) => '$path?tool=${t.name}';

  static PaidTool toolOf(Uri uri) {
    final n = uri.queryParameters['tool'];
    return PaidTool.values.firstWhere((t) => t.name == n, orElse: () => PaidTool.whAnalytics);
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final canConnect = _canConnect(ref.watch(sessionProvider));
    final price = FuncModules.snapshot?.item(PaidTools.moduleOf(tool))?.price;
    return Scaffold(
      appBar: ScreenTitle(paidToolName(context, tool)),
      body: MaxWidthBody(
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            Panel(
              key: const Key('toolLockedPanel'),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Icon(Icons.lock_outline_rounded, color: context.pal.warn),
                      const SizedBox(width: 10),
                      Expanded(
                        child: Text(
                          context.t5('Подключается отдельно', 'Өзүнчө туташтырылат', 'Alohida ulanadi', 'Connected separately', 'Ayrıca bağlanır'),
                          style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16),
                        ),
                      ),
                    ],
                  ),
                  const SizedBox(height: 10),
                  Text(paidToolBody(context, tool, canConnect: canConnect), style: const TextStyle(height: 1.35)),
                  if (canConnect) ...[
                    const SizedBox(height: 8),
                    Text(_priceLine(context, price), style: TextStyle(color: context.pal.textSoft)),
                    const SizedBox(height: 14),
                    FilledButton(
                      key: const Key('toolLockedScreenConnect'),
                      style: FilledButton.styleFrom(minimumSize: const Size(160, 48)),
                      onPressed: () => context.push(paidToolMarketRoute(tool)),
                      child: Text(context.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
                    ),
                  ],
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}

// ------------------------------------------------------------------ предупреждение о конце льготы

String _dateText(DateTime d) => '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}';

/// Текст предупреждения: что именно остаётся открытым и до какой даты.
String graceNoticeText(BuildContext c, {required DateTime until, required int left, required List<PaidTool> tools}) {
  final date = _dateText(until);
  final names = tools.map((t) => paidToolName(c, t)).join(', ');
  return c.t5(
    'Платные функции теперь подключаются отдельно, как в кассе. Эти функции остаются у вас до $date (осталось дней: $left): $names. После этой даты они закроются — подключить их можно в Маркетплейсе.',
    'Акы төлөнүүчү функциялар эми кассадагыдай өзүнчө туташтырылат. Бул функциялар сизде $date чейин сакталат (калган күн: $left): $names. Андан кийин жабылат — аларды Маркетплейстен туташтырса болот.',
    'Pullik funksiyalar endi kassadagidek alohida ulanadi. Bu funksiyalar sizda $date gacha qoladi (qolgan kunlar: $left): $names. Shundan keyin yopiladi — ularni Marketpleysda ulash mumkin.',
    'Paid features are now connected separately, as in the register. These features stay available until $date (days left: $left): $names. After that they close — you can connect them in the Marketplace.',
    'Ücretli özellikler artık kasadaki gibi ayrıca bağlanır. Bu özellikler $date tarihine kadar sizde kalır (kalan gün: $left): $names. Sonrasında kapanır — Marketplace’ten bağlayabilirsiniz.',
  );
}

/// Карточка предупреждения на главной и в «Управлении»: после обновления, за 7 дней и за 1 день. Только владельцу и администратору; кассиру — ничего;
/// продажу и оплату не перекрывает (обычная карточка в списке, закрывается).
class PaidGraceNotice extends ConsumerStatefulWidget {
  const PaidGraceNotice({super.key});
  @override
  ConsumerState<PaidGraceNotice> createState() => _PaidGraceNoticeState();
}

class _PaidGraceNoticeState extends ConsumerState<PaidGraceNotice> {
  String? _hidden; // стадия, закрытая в этом запуске

  @override
  Widget build(BuildContext context) {
    final session = ref.watch(sessionProvider);
    if (!_canConnect(session)) return const SizedBox.shrink();
    return ListenableBuilder(
      listenable: PaidTools.changes,
      builder: (c, _) {
        final stage = TariffGrace.noticeStageDue();
        final tools = PaidTools.graceKept();
        final until = TariffGrace.until;
        if (stage == null || stage == _hidden || tools.isEmpty || until == null) return const SizedBox.shrink();
        final text = graceNoticeText(c, until: until, left: TariffGrace.daysLeft ?? 0, tools: tools);
        Future<void> done({bool market = false}) async {
          setState(() => _hidden = stage);
          await TariffGrace.markNoticeShown(stage);
          if (market && c.mounted) await c.push('/admin/marketplace');
        }

        return Padding(
          padding: const EdgeInsets.only(top: 10),
          child: Panel(
            key: const Key('graceNotice'),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Icon(Icons.info_outline_rounded, color: c.pal.warn),
                    const SizedBox(width: 10),
                    Expanded(
                      child: Text(
                        c.t5('Функции ещё работают', 'Функциялар дагы иштейт', 'Funksiyalar hali ishlaydi', 'Features still work', 'Özellikler hâlâ çalışıyor'),
                        style: const TextStyle(fontWeight: FontWeight.w800),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 8),
                Text(text, style: const TextStyle(height: 1.35, fontSize: 13)),
                const SizedBox(height: 8),
                Wrap(
                  spacing: 8,
                  children: [
                    FilledButton(
                      key: const Key('graceNoticeMarket'),
                      style: FilledButton.styleFrom(minimumSize: const Size(64, 44)),
                      onPressed: () => done(market: true),
                      child: Text(c.t5('В Маркетплейс', 'Маркетплейске', 'Marketpleysga', 'Open Marketplace', 'Marketplace’e git')),
                    ),
                    TextButton(
                      key: const Key('graceNoticeClose'),
                      style: TextButton.styleFrom(minimumSize: const Size(64, 44)),
                      onPressed: done,
                      child: Text(c.t5('Закрыть', 'Жабуу', 'Yopish', 'Close', 'Kapat')),
                    ),
                  ],
                ),
              ],
            ),
          ),
        );
      },
    );
  }
}
