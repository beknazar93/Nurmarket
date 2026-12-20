import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:share_plus/share_plus.dart';

import '../../core/api/api_client.dart';
import '../../core/api/session_store.dart' show Session;
import '../../core/db/database.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';
import 'admin_receive.dart' show AdminReceiveRepository, adminReceiveRepoProvider;
import 'admin_screens.dart' show SwipeToRemove, openWhatsApp;
import 'ai_procurement_logic.dart';

// 2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель D): плитка «ИИ-закупщик» в «Закупках» и экран «что заказать у каждого поставщика».
// Основа — серверная «Рекомендуемая закупка» (suppliers/{id}/recommendations/) + «до минимума» из карточек (тот же расчёт, что в «Заказе по минимуму»,
// сам экран «Заказ по минимуму» не дублируется — на него ведёт кнопка). Заказы хранятся только на этом телефоне; отправка — WhatsApp или «Поделиться»,
// цены в тексте — только у владельца и тех, кому открыта закупка. Ничего не уходит само. Состояние держат ChangeNotifier-ы (без setState).

/// Страница модуля в Маркетплейсе: если сервер такой модуль прислал — его страница, иначе общий Маркетплейс.
String aiProcurementMarketRoute() => FuncModules.snapshot?.item(aiProcurementModuleId) != null ? '/admin/marketplace?module=$aiProcurementModuleId' : '/admin/marketplace';

String aiProcurementTitle(BuildContext c) => c.t5('ИИ-закупщик', 'ЖИ-сатып алуучу', 'AI xaridchi', 'AI Buyer', 'YZ Satın Alma');

/// Подпись плитки в «Закупках»: с замком, пока модуль не подключён (обновляется при смене списка модулей).
class AiProcurementLockLabel extends StatelessWidget {
  final Widget child;
  const AiProcurementLockLabel({super.key, required this.child});

  @override
  Widget build(BuildContext context) => ListenableBuilder(
    listenable: FuncModules.changes,
    builder: (c, _) {
      if (aiProcurementOn()) return child;
      return Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(Icons.lock_outline_rounded, size: 14, color: c.pal.textSoft, key: const Key('lockAiProcurement')),
          const SizedBox(width: 3),
          Flexible(child: child),
        ],
      );
    },
  );
}

/// Мелкая метка: текст на цветной подложке.
class _Tag extends StatelessWidget {
  final String text;
  final Color color;
  final IconData? icon;
  const _Tag(this.text, this.color, {this.icon});

  @override
  Widget build(BuildContext context) => Container(
    padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
    decoration: BoxDecoration(color: color.withValues(alpha: .14), borderRadius: BorderRadius.circular(8)),
    child: Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        if (icon != null) ...[Icon(icon, size: 14, color: color), const SizedBox(width: 4)],
        Flexible(child: Text(text, maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: color))),
      ],
    ),
  );
}

String _dm(DateTime d) => '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}';
String _hm(DateTime d) => '${d.hour.toString().padLeft(2, '0')}:${d.minute.toString().padLeft(2, '0')}';

// ------------------------------------------------------------------------------------------------ главный экран

/// Состояние главного экрана: поставщики с их планами и сохранённые заказы. Меняется — зовёт слушателей, setState не нужен.
class AiProcurementVm extends ChangeNotifier {
  AiProcurementVm({required this.api, required this.db, required this.repo}) : loader = AiProcurementLoader(api);
  final ApiClient api;
  final AppDatabase db;
  final AdminReceiveRepository repo;
  final AiProcurementLoader loader;

  final plans = <ProcPlan>[];
  List<AiOrder> orders = [];
  bool loadingList = true;
  String? error;
  bool _disposed = false;
  int _run = 0;
  Map<String, double> _mins = {};

  void _ping() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }

  Future<void> reloadOrders() async {
    orders = await AiOrdersStore.load(db);
    _ping();
  }

  /// Загрузить поставщиков и их планы. [force] — минуя копию на 10 минут.
  Future<void> load({bool force = false}) async {
    final run = ++_run;
    loadingList = true;
    error = null;
    if (force) AiProcurementLoader.clearCache();
    _ping();
    orders = await AiOrdersStore.load(db);
    List<(String, String, String)> sup;
    try {
      sup = await repo.supplierContacts();
    } on ApiException catch (e) {
      if (run != _run) return;
      error = e.message;
      loadingList = false;
      _ping();
      return;
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: поставщики не загружены: $e');
      if (run != _run) return;
      error = ApiText.networkError;
      loadingList = false;
      _ping();
      return;
    }
    try {
      _mins = await AiProcurementLoader.minimums(db);
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: минимумы не прочитаны: $e');
      _mins = {};
    }
    if (run != _run) return;
    plans
      ..clear()
      ..addAll([for (final s in sup) ProcPlan(supplierId: s.$1, name: s.$2, phone: s.$3)]);
    _ping();
    await runPool(List<ProcPlan>.of(plans), AiProcurementLoader.parallel, (p) => _loadOne(p, run, force: force));
    if (run != _run) return;
    loadingList = false;
    _ping();
  }

  Future<void> _loadOne(ProcPlan p, int run, {bool force = false}) async {
    p.loading = true;
    p.error = null;
    try {
      final rows = await loader.rows(p.supplierId, force: force);
      if (rows == null) {
        p.unsupported = true;
        p.lines = const [];
      } else {
        p.unsupported = false;
        p.partial = loader.isPartial(p.supplierId);
        p.lines = buildProcLines(rows, _mins);
      }
    } on ApiException catch (e) {
      p.error = e.message;
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: поставщик ${p.supplierId}: $e');
      p.error = ApiText.networkError;
    }
    p.loading = false;
    if (run == _run) _ping();
  }

  Future<void> retry(ProcPlan p) => _loadOne(p, _run, force: true);

  /// Черновик этого поставщика, если есть.
  AiOrder? draftOf(String supplierId) {
    for (final o in orders) {
      if (o.id == AiOrder.draftId(supplierId)) return o;
    }
    return null;
  }

  bool get allUnsupported => plans.isNotEmpty && plans.every((p) => !p.loading && p.unsupported);

  /// Что показывать карточками: сначала с заказом (больше критичных — выше), затем грузящиеся и с ошибкой.
  List<ProcPlan> get withOrder {
    final l = plans.where((p) => !p.loading && p.error == null && p.lines.isNotEmpty).toList();
    l.sort((a, b) {
      final c = b.critical.compareTo(a.critical);
      return c != 0 ? c : (b.total ?? 0).compareTo(a.total ?? 0);
    });
    return l;
  }

  List<ProcPlan> get pending => plans.where((p) => p.loading).toList();
  List<ProcPlan> get failed => plans.where((p) => !p.loading && p.error != null).toList();
  int get nothing => plans.where((p) => !p.loading && p.error == null && !p.unsupported && p.lines.isEmpty).length;
}

class AiProcurementScreen extends ConsumerStatefulWidget {
  const AiProcurementScreen({super.key});
  @override
  ConsumerState<AiProcurementScreen> createState() => _AiProcurementScreenState();
}

class _AiProcurementScreenState extends ConsumerState<AiProcurementScreen> {
  // 2026-12-19: модель держим в ValueNotifier — если модуль подключили в Маркетплейсе и вернулись, экран сам открывается (раньше оставался замок).
  final _vmN = ValueNotifier<AiProcurementVm?>(null);
  AiProcurementVm? get _vm => _vmN.value;

  @override
  void initState() {
    super.initState();
    FuncModules.changes.addListener(_startVm);
    _startVm();
  }

  void _startVm() {
    if (_vm != null || !mounted || !aiProcurementOn()) return;
    final vm = AiProcurementVm(api: ref.read(apiProvider), db: ref.read(databaseProvider), repo: ref.read(adminReceiveRepoProvider));
    _vmN.value = vm;
    unawaited(vm.load());
  }

  @override
  void dispose() {
    FuncModules.changes.removeListener(_startVm);
    _vm?.dispose();
    _vmN.dispose();
    super.dispose();
  }

  Future<void> _open(ProcPlan p) async {
    final vm = _vm!;
    final draft = vm.draftOf(p.supplierId);
    final order = draft ?? AiOrder(id: AiOrder.draftId(p.supplierId), supplierId: p.supplierId, supplierName: p.name, phone: p.phone, lines: [for (final l in p.lines) ProcLine.fromJson(l.toJson())]);
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => AiOrderScreen(order: order, fresh: p.lines)));
    await vm.reloadOrders();
  }

  Future<void> _openSaved(AiOrder o) async {
    final vm = _vm!;
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => AiOrderScreen(order: o)));
    await vm.reloadOrders();
  }

  Future<void> _delete(AiOrder o) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(c.t5('Удалить заказ?', 'Заказ өчүрүлсүнбү?', 'Buyurtma o‘chirilsinmi?', 'Delete the order?', 'Sipariş silinsin mi?')),
        content: Text(c.t5('Он хранится только на этом телефоне.', 'Ал ушул телефондо гана сакталат.', 'U faqat shu telefonda saqlanadi.', 'It is stored only on this phone.', 'Yalnızca bu telefonda saklanır.')),
        actions: [
          TextButton(style: TextButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(c, false), child: Text(c.l.cancel)),
          FilledButton(key: const Key('aiDeleteConfirm'), style: FilledButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(c, true), child: Text(c.t5('Удалить', 'Өчүрүү', 'O‘chirish', 'Delete', 'Sil'))),
        ],
      ),
    );
    if (ok != true) return;
    await AiOrdersStore.remove(ref.read(databaseProvider), o.id);
    await _vm?.reloadOrders();
  }

  @override
  Widget build(BuildContext context) {
    final s = ref.watch(sessionProvider);
    return ValueListenableBuilder<AiProcurementVm?>(
      valueListenable: _vmN,
      builder: (context, vm, _) => Scaffold(
        appBar: ScreenTitle(
          aiProcurementTitle(context),
          actions: [
            if (vm != null) IconButton(key: const Key('aiRefresh'), tooltip: context.t5('Обновить', 'Жаңыртуу', 'Yangilash', 'Refresh', 'Yenile'), onPressed: () => unawaited(vm.load(force: true)), icon: const Icon(Icons.refresh_rounded)),
          ],
        ),
        body: SafeArea(
          child: vm == null ? _LockedPanel(session: s) : ListenableBuilder(listenable: vm, builder: (c, _) => _body(c, vm, s)),
        ),
      ),
    );
  }

  Widget _body(BuildContext context, AiProcurementVm vm, Session? s) {
    final pal = context.pal;
    final seePrices = s?.canSeePurchase ?? false;
    final ready = vm.withOrder;
    return MaxWidthBody(
      maxWidth: 980,
      child: LayoutBuilder(
        builder: (c, box) {
          final cols = box.maxWidth >= 700 ? 2 : 1;
          final tile = (box.maxWidth - 32 - (cols - 1) * 12) / cols;
          Widget cardBox(Widget child) => SizedBox(width: tile, child: child);
          return ListView(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
            children: [
              Padding(
                padding: const EdgeInsets.only(bottom: 10),
                child: Text(
                  context.t5(
                    'Сайт считает, что и сколько заказать у каждого поставщика. Вы проверяете и сами нажимаете «Отправить» — сам заказ не уходит.',
                    'Сайт ар бир жеткирүүчүдөн эмнени жана канча заказ кылууну эсептейт. Сиз текшерип, өзүңүз «Жөнөтүү» баскычын басасыз — заказ өзү кетпейт.',
                    'Sayt har bir yetkazib beruvchidan nima va qancha buyurtma qilishni hisoblaydi. Siz tekshirib, o‘zingiz «Yuborish»ni bosasiz — buyurtma o‘zi ketmaydi.',
                    'The site works out what and how much to order from each supplier. You check it and press “Send” yourself — nothing goes out on its own.',
                    'Site, her tedarikçiden ne kadar sipariş edileceğini hesaplar. Siz kontrol edip “Gönder”e kendiniz basarsınız — sipariş kendiliğinden gitmez.',
                  ),
                  style: TextStyle(fontSize: 13, color: pal.textSoft, height: 1.3),
                ),
              ),
              OutlinedButton.icon(
                key: const Key('aiToMin'),
                style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)),
                onPressed: () => context.push('/admin/min-order'),
                icon: const Icon(Icons.low_priority_rounded),
                label: Text(context.t5('Заказ по минимуму', 'Минимум боюнча заказ', 'Minimum bo‘yicha buyurtma', 'Order to minimum', 'Asgariye göre sipariş')),
              ),
              const SizedBox(height: 12),
              if (vm.error != null && vm.plans.isEmpty)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 16),
                  child: Column(
                    children: [
                      Text(vm.error!, key: const Key('aiError'), textAlign: TextAlign.center, style: TextStyle(color: pal.danger)),
                      const SizedBox(height: 12),
                      FilledButton(style: FilledButton.styleFrom(minimumSize: const Size(120, 48)), onPressed: () => unawaited(vm.load(force: true)), child: Text(context.l.retry)),
                    ],
                  ),
                )
              else if (vm.allUnsupported)
                Panel(
                  key: const Key('aiUnsupported'),
                  child: Text(
                    context.t5(
                      'Сервер пока не присылает расчёт закупки. Воспользуйтесь «Заказом по минимуму».',
                      'Сервер азырынча сатып алуу эсебин бербейт. «Минимум боюнча заказды» колдонуңуз.',
                      'Server hozircha xarid hisobini bermayapti. «Minimum bo‘yicha buyurtma»dan foydalaning.',
                      'The server does not send the purchase calculation yet. Use “Order to minimum”.',
                      'Sunucu henüz alım hesabını göndermiyor. “Asgariye göre sipariş”i kullanın.',
                    ),
                  ),
                )
              else ...[
                if (vm.loadingList && vm.plans.isEmpty) const Padding(padding: EdgeInsets.all(24), child: Center(child: CircularProgressIndicator())),
                if (ready.isNotEmpty || vm.pending.isNotEmpty || vm.failed.isNotEmpty)
                  Wrap(
                    spacing: 12,
                    runSpacing: 12,
                    children: [
                      for (final p in ready)
                        cardBox(
                          Panel(
                            key: Key('aiSup_${p.supplierId}'),
                            onTap: () => unawaited(_open(p)),
                            padding: const EdgeInsets.all(14),
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Row(
                                  children: [
                                    Icon(Icons.local_shipping_outlined, color: pal.action),
                                    const SizedBox(width: 10),
                                    Expanded(child: Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
                                    Icon(Icons.chevron_right_rounded, color: pal.textSoft),
                                  ],
                                ),
                                const SizedBox(height: 8),
                                Wrap(
                                  spacing: 8,
                                  runSpacing: 6,
                                  children: [
                                    _Tag(context.t5('${p.lines.length} поз.', '${p.lines.length} сап', '${p.lines.length} qator', '${p.lines.length} items', '${p.lines.length} kalem'), pal.action),
                                    if (p.critical > 0) _Tag(context.t5('Кончается: ${p.critical}', 'Бүтүп баратат: ${p.critical}', 'Tugayapti: ${p.critical}', 'Running out: ${p.critical}', 'Bitiyor: ${p.critical}'), pal.danger, icon: Icons.warning_amber_rounded),
                                    if (seePrices && p.total != null) _Tag('${money(p.total!)} ${context.l.som}', pal.success),
                                    if (p.partial) _Tag(context.t5('Показаны не все позиции', 'Бардык сап көрсөтүлгөн жок', 'Barcha qatorlar ko‘rsatilmagan', 'Not all items are shown', 'Tüm kalemler gösterilmiyor'), pal.warn, icon: Icons.info_outline_rounded),
                                    if (vm.draftOf(p.supplierId) != null) _Tag(context.t5('Есть черновик', 'Караламасы бар', 'Qoralama bor', 'Draft saved', 'Taslak var'), pal.warn, icon: Icons.edit_note_rounded),
                                  ],
                                ),
                              ],
                            ),
                          ),
                        ),
                      for (final p in vm.pending)
                        cardBox(
                          Panel(
                            key: Key('aiSupLoading_${p.supplierId}'),
                            child: Row(
                              children: [
                                const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2)),
                                const SizedBox(width: 12),
                                Expanded(child: Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(color: pal.textSoft, fontWeight: FontWeight.w700))),
                              ],
                            ),
                          ),
                        ),
                      for (final p in vm.failed)
                        cardBox(
                          Panel(
                            key: Key('aiSupError_${p.supplierId}'),
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800)),
                                const SizedBox(height: 4),
                                Text(p.error!, style: TextStyle(fontSize: 12.5, color: pal.danger)),
                                Align(
                                  alignment: Alignment.centerLeft,
                                  child: TextButton(key: Key('aiRetry_${p.supplierId}'), style: TextButton.styleFrom(minimumSize: const Size(64, 44)), onPressed: () => unawaited(vm.retry(p)), child: Text(context.l.retry)),
                                ),
                              ],
                            ),
                          ),
                        ),
                    ],
                  ),
                if (!vm.loadingList && ready.isEmpty && vm.failed.isEmpty && vm.plans.isNotEmpty)
                  Panel(
                    key: const Key('aiNothing'),
                    child: Text(context.t5('Сейчас заказывать нечего: у всех поставщиков хватает.', 'Азыр заказ кылуунун кереги жок: бардык жеткирүүчүдө жетет.', 'Hozir buyurtma qiladigan narsa yo‘q: hammasida yetarli.', 'Nothing to order now: every supplier is covered.', 'Şu an sipariş edilecek bir şey yok: hepsinde yeterli.')),
                  ),
                if (!vm.loadingList && ready.isNotEmpty && vm.nothing > 0)
                  Padding(
                    padding: const EdgeInsets.only(top: 10),
                    child: Text(
                      context.t5('Остальные поставщики (${vm.nothing}): заказывать нечего.', 'Калган жеткирүүчүлөр (${vm.nothing}): заказ кереги жок.', 'Qolgan yetkazib beruvchilar (${vm.nothing}): buyurtma kerak emas.', 'Other suppliers (${vm.nothing}): nothing to order.', 'Diğer tedarikçiler (${vm.nothing}): sipariş gerekmiyor.'),
                      key: const Key('aiNothingNote'),
                      style: TextStyle(fontSize: 12.5, color: pal.textSoft),
                    ),
                  ),
              ],
              if (vm.orders.isNotEmpty) ...[
                const SizedBox(height: 16),
                FieldLabel(context.t5('Заказы на этом телефоне', 'Ушул телефондогу заказдар', 'Shu telefondagi buyurtmalar', 'Orders on this phone', 'Bu telefondaki siparişler')),
                Wrap(
                  spacing: 12,
                  runSpacing: 8,
                  children: [
                    for (final o in vm.orders.take(10))
                      cardBox(
                        Panel(
                          key: Key('aiOrder_${o.id}'),
                          onTap: () => unawaited(_openSaved(o)),
                          padding: const EdgeInsets.fromLTRB(14, 8, 4, 8),
                          child: Row(
                            children: [
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text(o.supplierName.isEmpty ? '—' : o.supplierName, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                                    Text(
                                      o.isDraft
                                          ? context.t5('Черновик · ${o.lines.length} поз.', 'Караламасы · ${o.lines.length} сап', 'Qoralama · ${o.lines.length} qator', 'Draft · ${o.lines.length} items', 'Taslak · ${o.lines.length} kalem')
                                          : context.t5('Отправлен ${_dm(o.sentAt ?? o.createdAt)} · ${o.lines.length} поз.', 'Жөнөтүлдү ${_dm(o.sentAt ?? o.createdAt)} · ${o.lines.length} сап', 'Yuborildi ${_dm(o.sentAt ?? o.createdAt)} · ${o.lines.length} qator', 'Sent ${_dm(o.sentAt ?? o.createdAt)} · ${o.lines.length} items', 'Gönderildi ${_dm(o.sentAt ?? o.createdAt)} · ${o.lines.length} kalem'),
                                      maxLines: 2,
                                      overflow: TextOverflow.ellipsis,
                                      style: TextStyle(fontSize: 12, color: o.isDraft ? pal.warn : pal.textSoft),
                                    ),
                                  ],
                                ),
                              ),
                              IconButton(key: Key('aiOrderDel_${o.id}'), tooltip: context.l.removeAction, onPressed: () => unawaited(_delete(o)), icon: const Icon(Icons.delete_outline_rounded)),
                            ],
                          ),
                        ),
                      ),
                  ],
                ),
              ],
            ],
          );
        },
      ),
    );
  }
}

/// Модуль не подключён: объяснение и, владельцу и администратору, кнопка «Подключить» (страница модуля в Маркетплейсе).
class _LockedPanel extends StatelessWidget {
  final Session? session;
  const _LockedPanel({required this.session});

  @override
  Widget build(BuildContext context) {
    final canConnect = session?.isAdmin ?? false;
    final price = FuncModules.snapshot?.item(aiProcurementModuleId)?.price;
    final priceLine = price == null
        ? context.t5('Цену покажет Маркетплейс (с сервера).', 'Баасын Маркетплейс көрсөтөт (серверден).', 'Narxni Marketpleys ko‘rsatadi (serverdan).', 'The price is shown in the Marketplace (from the server).', 'Fiyatı Marketplace gösterir (sunucudan).')
        : context.t5(
            'Цена с сервера: ${price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2)} сом в месяц.',
            'Серверден баасы: айына ${price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2)} сом.',
            'Serverdagi narx: oyiga ${price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2)} so‘m.',
            'Price from the server: ${price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2)} som per month.',
            'Sunucudaki fiyat: ayda ${price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2)} som.',
          );
    return MaxWidthBody(
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Panel(
            key: const Key('aiLockedPanel'),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Icon(Icons.lock_outline_rounded, color: context.pal.warn),
                    const SizedBox(width: 10),
                    Expanded(child: Text(context.t5('Подключается отдельно', 'Өзүнчө туташтырылат', 'Alohida ulanadi', 'Connected separately', 'Ayrıca bağlanır'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
                  ],
                ),
                const SizedBox(height: 10),
                Text(
                  canConnect
                      ? context.t5(
                          'Модуль «ИИ-закупщик» считает, что и сколько заказать у каждого поставщика. Подключите его в Маркетплейсе — он откроется сразу.',
                          '«ЖИ-сатып алуучу» модулу ар бир жеткирүүчүдөн эмнени жана канча заказ кылууну эсептейт. Аны Маркетплейстен туташтырыңыз — дароо ачылат.',
                          '«AI xaridchi» moduli har bir yetkazib beruvchidan nima va qancha buyurtma qilishni hisoblaydi. Uni Marketpleysda ulang — darhol ochiladi.',
                          'The “AI Buyer” module works out what and how much to order from each supplier. Connect it in the Marketplace and it opens right away.',
                          '“YZ Satın Alma” modülü her tedarikçiden ne kadar sipariş edileceğini hesaplar. Marketplace’ten bağlayın, hemen açılır.',
                        )
                      : context.t5('Эта функция подключается отдельно. Обратитесь к владельцу.', 'Бул функция өзүнчө туташтырылат. Ээсине кайрылыңыз.', 'Bu funksiya alohida ulanadi. Egasiga murojaat qiling.', 'This feature is connected separately. Ask the owner.', 'Bu özellik ayrıca bağlanır. Sahibine başvurun.'),
                  style: const TextStyle(height: 1.35),
                ),
                if (canConnect) ...[
                  const SizedBox(height: 8),
                  Text(priceLine, style: TextStyle(color: context.pal.textSoft)),
                  const SizedBox(height: 14),
                  FilledButton(
                    key: const Key('aiLockedConnect'),
                    style: FilledButton.styleFrom(minimumSize: const Size(160, 48)),
                    onPressed: () => context.push(aiProcurementMarketRoute()),
                    child: Text(context.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
                  ),
                ],
              ],
            ),
          ),
        ],
      ),
    );
  }
}

// ------------------------------------------------------------------------------------------------ заказ поставщику

/// Состояние экрана заказа: строки, раскрытые «Почему столько?», переключатель «с ценами». Сохраняется на телефон после каждой правки.
class AiOrderDraft extends ChangeNotifier {
  AiOrderDraft(this.order, this.db);
  AiOrder order;
  final AppDatabase db;
  final Set<String> open = {};
  bool withPrices = true;
  bool _disposed = false;

  List<ProcLine> get lines => order.lines;

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }

  void _ping() {
    if (!_disposed) notifyListeners();
  }

  Future<void> _persist() async {
    if (order.lines.isEmpty && order.isDraft) {
      await AiOrdersStore.remove(db, order.id);
    } else {
      await AiOrdersStore.save(db, order);
    }
  }

  void setQty(ProcLine l, double v) {
    // 2026-12-19: 0 или пустой ввод строку не удаляют (случайный ноль стирал позицию) — удаление только смахиванием
    if (v <= 0) return;
    l.qty = double.parse(v.toStringAsFixed(3));
    _ping();
    unawaited(_persist());
  }

  void step(ProcLine l, double d) => setQty(l, l.qty + d);

  void remove(ProcLine l) {
    order.lines = [for (final x in order.lines) if (!identical(x, l)) x];
    open.remove(l.id);
    _ping();
    unawaited(_persist());
  }

  void setWithPrices(bool v) {
    withPrices = v;
    _ping();
  }

  void toggle(String id) {
    if (!open.remove(id)) open.add(id);
    _ping();
  }

  /// Заново взять строки из расчёта (поправки владельца пропадают).
  void recalc(List<ProcLine> fresh) {
    order.lines = [for (final l in fresh) ProcLine.fromJson(l.toJson())];
    order.calcAt = DateTime.now();
    open.clear();
    _ping();
    unawaited(_persist());
  }

  /// Заказ ушёл: черновик заменяется отправленным заказом (свой id), уже отправленный — обновляет дату.
  Future<void> markSent(DateTime now) async {
    final sent = order.sentCopy(now);
    if (order.isDraft) await AiOrdersStore.remove(db, order.id);
    order = sent;
    await AiOrdersStore.save(db, sent);
  }
}

class AiOrderScreen extends ConsumerStatefulWidget {
  final AiOrder order;

  /// Свежий расчёт (если заказ открыт с карточки поставщика) — для кнопки «Пересчитать».
  final List<ProcLine>? fresh;
  const AiOrderScreen({super.key, required this.order, this.fresh});
  @override
  ConsumerState<AiOrderScreen> createState() => _AiOrderScreenState();
}

class _AiOrderScreenState extends ConsumerState<AiOrderScreen> {
  late final AiOrderDraft _d = AiOrderDraft(widget.order, ref.read(databaseProvider));

  @override
  void dispose() {
    _d.dispose();
    super.dispose();
  }

  Future<void> _edit(ProcLine l) async {
    final v = await askNumber(context, title: context.l.orderQty, hint: l.row.name, initial: l.qty, kind: l.row.weighted ? NumKind.weight : NumKind.qty);
    if (v == null || !mounted) return;
    _d.setQty(l, v);
  }

  String _text(bool seePrices) => aiOrderText(context.t5, _d.lines, company: ref.read(sessionProvider)?.companyName ?? '', withPrices: seePrices && _d.withPrices);

  Future<void> _send({required bool share, required bool seePrices}) async {
    final text = _text(seePrices);
    // 2026-12-19: заказ отмечается отправленным, только если WhatsApp / «Поделиться» действительно открылись
    var opened = true;
    try {
      if (share) {
        final r = await SharePlus.instance.share(ShareParams(text: text));
        if (r.status == ShareResultStatus.dismissed) return;
        opened = r.status != ShareResultStatus.unavailable;
      } else {
        opened = await openWhatsApp(_d.order.phone, text);
      }
    } catch (e) {
      Audit.log('error', 'ИИ-закупщик: отправка заказа: $e');
      if (mounted) toast(context, context.t5('Не удалось открыть отправку.', 'Жөнөтүүнү ачуу мүмкүн болгон жок.', 'Yuborishni ochib bo‘lmadi.', 'Could not open sending.', 'Gönderim açılamadı.'), error: true);
      return;
    }
    if (!opened) {
      if (mounted) toast(context, context.t5('Не удалось открыть WhatsApp', 'WhatsApp ачылган жок', 'WhatsApp ochilmadi', 'Could not open WhatsApp', 'WhatsApp açılamadı'), error: true);
      return;
    }
    await _d.markSent(DateTime.now());
    if (!mounted) return;
    toast(context, context.t5('Заказ отмечен как отправленный.', 'Заказ жөнөтүлдү деп белгиленди.', 'Buyurtma yuborilgan deb belgilandi.', 'The order is marked as sent.', 'Sipariş gönderildi olarak işaretlendi.'));
    Navigator.of(context).maybePop();
  }

  @override
  Widget build(BuildContext context) {
    final s = ref.watch(sessionProvider);
    final seePrices = s?.canSeePurchase ?? false;
    return Scaffold(
      appBar: ScreenTitle(
        widget.order.supplierName.isEmpty ? aiProcurementTitle(context) : widget.order.supplierName,
        subtitle: aiProcurementTitle(context),
        actions: [
          if (widget.fresh != null)
            IconButton(key: const Key('aiRecalc'), tooltip: context.t5('Пересчитать', 'Кайра эсептөө', 'Qayta hisoblash', 'Recalculate', 'Yeniden hesapla'), onPressed: () => _d.recalc(widget.fresh!), icon: const Icon(Icons.calculate_outlined)),
        ],
      ),
      body: SafeArea(
        child: MaxWidthBody(
          child: ListenableBuilder(
            listenable: _d,
            builder: (c, _) => _body(c, seePrices),
          ),
        ),
      ),
    );
  }

  /// Метки строки: нет в наличии / кончится сегодня-завтра / хватит на N дн. и «ниже минимума».
  List<Widget> _tags(BuildContext context, ProcLine l) {
    final pal = context.pal;
    final r = l.row;
    final out = <Widget>[];
    if (r.stock <= 0) {
      out.add(_Tag(context.t5('Нет в наличии', 'Жок', 'Yo‘q', 'Out of stock', 'Stokta yok'), pal.danger, icon: Icons.warning_amber_rounded));
    } else if (r.daysLeft != null && r.daysLeft! <= 1) {
      out.add(_Tag(r.daysLeft! <= 0 ? context.t5('Кончится сегодня', 'Бүгүн бүтөт', 'Bugun tugaydi', 'Runs out today', 'Bugün biter') : context.t5('Кончится завтра', 'Эртең бүтөт', 'Ertaga tugaydi', 'Runs out tomorrow', 'Yarın biter'), pal.danger, icon: Icons.warning_amber_rounded));
    } else if (l.critical) {
      out.add(_Tag(context.t5('Критический остаток', 'Критикалык калдык', 'Kritik qoldiq', 'Critical stock', 'Kritik stok'), pal.danger, icon: Icons.warning_amber_rounded));
    } else if (r.daysLeft != null) {
      final n = qtyText(r.daysLeft!.floorToDouble());
      out.add(_Tag(context.t5('Хватит на $n дн.', '$n күнгө жетет', '$n kunga yetadi', 'Lasts $n days', '$n gün yeter'), pal.textSoft));
    }
    if (l.minNeed > 0) out.add(_Tag(context.t5('Ниже минимума', 'Минимумдан төмөн', 'Minimumdan past', 'Below minimum', 'Asgarinin altında'), pal.warn));
    return out;
  }

  Widget _line(BuildContext context, ProcLine l, bool seePrices) {
    final pal = context.pal;
    final r = l.row;
    final open = _d.open.contains(l.id);
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: SwipeToRemove(
        key: ValueKey('aiSwipe_${l.id}'),
        label: context.l.removeAction,
        onRemove: () => _d.remove(l),
        child: Panel(
          key: Key('aiLine_${l.id}'),
          padding: const EdgeInsets.fromLTRB(12, 10, 8, 6),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(r.name, maxLines: 3, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                        Text('${context.l.onStockLabel}: ${qtyText(r.stock)} ${r.unit}', style: TextStyle(fontSize: 12, color: pal.textSoft)),
                      ],
                    ),
                  ),
                  IconButton.outlined(key: Key('aiMinus_${l.id}'), onPressed: l.qty <= 1 ? null : () => _d.step(l, -1), icon: const Icon(Icons.remove)),
                  InkWell(
                    key: Key('aiQty_${l.id}'),
                    onTap: () => unawaited(_edit(l)),
                    borderRadius: BorderRadius.circular(10),
                    child: Container(
                      constraints: const BoxConstraints(minWidth: 52),
                      height: 44,
                      alignment: Alignment.center,
                      padding: const EdgeInsets.symmetric(horizontal: 6),
                      child: Text(qtyText(l.qty), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                    ),
                  ),
                  IconButton.filled(key: Key('aiPlus_${l.id}'), style: IconButton.styleFrom(backgroundColor: pal.action, foregroundColor: pal.onAction), onPressed: () => _d.step(l, 1), icon: const Icon(Icons.add)),
                ],
              ),
              const SizedBox(height: 4),
              Wrap(
                spacing: 8,
                runSpacing: 6,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  ..._tags(context, l),
                  Text(r.unit, style: TextStyle(fontSize: 12, color: pal.textSoft)),
                  if (seePrices && l.sum != null) Text('${money(l.sum!)} ${context.l.som}', key: Key('aiSum_${l.id}'), style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, color: pal.textSoft)),
                ],
              ),
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton.icon(
                  key: Key('aiWhy_${l.id}'),
                  style: TextButton.styleFrom(minimumSize: const Size(64, 44), padding: const EdgeInsets.symmetric(horizontal: 4)),
                  onPressed: () => _d.toggle(l.id),
                  icon: Icon(open ? Icons.expand_less_rounded : Icons.help_outline_rounded, size: 18),
                  label: Text(context.t5('Почему столько?', 'Эмне үчүн ушунча?', 'Nega shuncha?', 'Why this much?', 'Neden bu kadar?')),
                ),
              ),
              if (open)
                Padding(
                  padding: const EdgeInsets.only(left: 4, right: 4, bottom: 8),
                  child: Text(procReason(context.t5, l), key: Key('aiReason_${l.id}'), style: TextStyle(fontSize: 12.5, height: 1.35, color: pal.textSoft)),
                ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _body(BuildContext context, bool seePrices) {
    final lines = _d.lines;
    final total = seePrices ? procTotal(lines) : null;
    return Column(
      children: [
        Expanded(
          child: lines.isEmpty
              ? Padding(
                  padding: const EdgeInsets.all(24),
                  child: Center(child: Text(context.t5('В заказе нет строк.', 'Заказда сап жок.', 'Buyurtmada qator yo‘q.', 'The order has no lines.', 'Siparişte satır yok.'), key: const Key('aiOrderEmpty'), textAlign: TextAlign.center)),
                )
              : ListView(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                  children: [
                    // 2026-12-19: старый черновик — остатки могли измениться, подсказываем «Пересчитать» (кнопка есть, когда открыто с карточки поставщика)
                    if (widget.fresh != null && _d.order.isStaleDraft(DateTime.now()))
                      Padding(
                        padding: const EdgeInsets.only(bottom: 8),
                        child: Text(
                          context.t5(
                            'Черновик от ${_dm(_d.order.calcTime)} ${_hm(_d.order.calcTime)} — нажмите «Пересчитать»',
                            'Караламасы ${_dm(_d.order.calcTime)} ${_hm(_d.order.calcTime)} — «Кайра эсептөө» баскычын басыңыз',
                            'Qoralama ${_dm(_d.order.calcTime)} ${_hm(_d.order.calcTime)} dan — «Qayta hisoblash»ni bosing',
                            'Draft from ${_dm(_d.order.calcTime)} ${_hm(_d.order.calcTime)} — press “Recalculate”',
                            'Taslak ${_dm(_d.order.calcTime)} ${_hm(_d.order.calcTime)} — “Yeniden hesapla”ya basın',
                          ),
                          key: const Key('aiStaleDraft'),
                          style: TextStyle(fontSize: 13, fontWeight: FontWeight.w700, color: context.pal.warn, height: 1.3),
                        ),
                      ),
                    Padding(
                      padding: const EdgeInsets.only(bottom: 8),
                      child: Text(
                        context.t5('Позиций: ${lines.length}. Нажмите на число, чтобы поправить; смахните строку влево, чтобы убрать.', 'Саптар: ${lines.length}. Санды оңдоо үчүн басыңыз; алып салуу үчүн саптан солго сүрүңүз.', 'Qatorlar: ${lines.length}. Sonni tuzatish uchun bosing; olib tashlash uchun qatorni chapga suring.', 'Items: ${lines.length}. Tap the number to change it; swipe a row left to remove it.', 'Kalem: ${lines.length}. Düzeltmek için sayıya dokunun; kaldırmak için satırı sola kaydırın.'),
                        style: TextStyle(fontSize: 13, color: context.pal.textSoft),
                      ),
                    ),
                    for (final l in lines) _line(context, l, seePrices),
                    // 2026-12-19: переключатель — в конце списка, а не в нижней панели: на низком экране панель не съедает список
                    if (total != null)
                      SwitchListTile(
                        key: const Key('aiWithPrices'),
                        dense: true,
                        contentPadding: EdgeInsets.zero,
                        value: _d.withPrices,
                        onChanged: _d.setWithPrices,
                        title: Text(context.t5('Цены в тексте заказа', 'Заказ текстинде баалар', 'Buyurtma matnida narxlar', 'Prices in the order text', 'Sipariş metninde fiyatlar'), style: const TextStyle(fontSize: 13.5)),
                      ),
                  ],
                ),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (total != null) ...[
                Text(context.t5('Итого по закупочным ценам: ${money(total)} сом', 'Сатып алуу баасы боюнча жыйынтык: ${money(total)} сом', 'Xarid narxlari bo‘yicha jami: ${money(total)} so‘m', 'Total at purchase prices: ${money(total)} som', 'Alış fiyatlarıyla toplam: ${money(total)} som'), key: const Key('aiTotal'), style: const TextStyle(fontWeight: FontWeight.w800)),
                const SizedBox(height: 8),
              ],
              FilledButton.icon(
                key: const Key('aiSendWa'),
                style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
                onPressed: lines.isEmpty ? null : () => unawaited(_send(share: false, seePrices: seePrices)),
                icon: const Icon(Icons.send_rounded),
                label: Text(context.t5('Отправить в WhatsApp', 'WhatsApp аркылуу жөнөтүү', 'WhatsApp orqali yuborish', 'Send via WhatsApp', 'WhatsApp ile gönder')),
              ),
              const SizedBox(height: 8),
              OutlinedButton.icon(
                key: const Key('aiShare'),
                style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
                onPressed: lines.isEmpty ? null : () => unawaited(_send(share: true, seePrices: seePrices)),
                icon: const Icon(Icons.share_rounded),
                label: Text(context.l.share),
              ),
            ],
          ),
        ),
      ],
    );
  }
}
