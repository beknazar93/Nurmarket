import 'dart:async' show unawaited;

import '../shift/shift_waiting.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/shop_mode.dart';
import '../../core/theme/tokens.dart';
import '../../core/ui/link_banner.dart';
import '../../core/update/update_ui.dart';
import '../../core/ui/infographic/infographics.dart' show PaymentSplit;
import '../../core/util/product_picker.dart';
import '../../core/ui/account_banners.dart';
import '../../core/util/ui.dart';
import '../staff/staff_providers.dart' show myTasksProvider;
import '../staff/tasks_screen.dart' show TasksTodayPlate;
import 'phone_request.dart';
import '../marketplace/paid_tool_ui.dart';
import '../marketplace/subscription_banner.dart';

/// Главная кассира (Т1): смена и мои продажи за смену, четыре плитки, «Заканчиваются N товаров».
class HomeScreen extends ConsumerStatefulWidget {
  const HomeScreen({super.key});
  @override
  ConsumerState<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends ConsumerState<HomeScreen> {
  int _low = 0;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) => _load());
  }

  /// 13.10, владелец: «открытие программы очень долгое». Раньше главный экран сначала ждал сервер (смена — до 3–7 с),
  /// и только потом показывал «Заканчиваются» из базы телефона. Теперь локальное — сразу, смена — параллельно.
  Future<void> _load() async {
    ref.invalidate(myTasksProvider); // 2026-10-26 (В7): плашка «Задач на сегодня» обновляется вместе с главной
    unawaited(ref.read(prefsProvider.notifier).syncShopFromServer()); // 2026-11-26: «потянуть для обновления» перечитывает и сферу магазина
    final shift = ref.read(shiftProvider.notifier).refresh();
    final db = ref.read(databaseProvider);
    await _countLow(db);
    if (await db.productCount() == 0) {
      try {
        await ref.read(catalogRepoProvider).sync();
        await _countLow(db);
      } on ApiException {
        // каталог подтянется при связи
      }
    }
    await shift;
  }

  Future<void> _countLow(AppDatabase db) async {
    // 2026-10-22 (мобилка, админ, П11): порог как на ПК — остаток меньше 10 (lowStockLimit), было ≤ 3.
    final low = await countLowStock(db); // 2026-10-30 (оптимизация, п. 4): COUNT(*) вместо чтения всех строк
    if (mounted) setState(() => _low = low);
  }

  Future<void> _openShift() => openShiftFlow(context, ref);

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final s = ref.watch(sessionProvider);
    final shift = ref.watch(shiftProvider);
    final pending = ref.watch(pendingCountProvider).value ?? 0;
    final p = context.pal;
    final opened = shift.shift?.openedAt;
    // 2026-10-29 (аудит мобилки, п. 5): смена из памяти без итогов — «—» вместо «0 сом · 0 чеков»; с итогами — «данные от ЧЧ:ММ»
    final noTotals = shift.cached && shift.shift != null && shift.fetchedAt == null;
    // 2026-10-26 (живой аудит, П2, С-2): большой шрифт — кнопки операций по одной в ряд, а не по две (подписи не обрезаются);
    // плитки — высота от шрифта вместо фиксированного соотношения сторон.
    final textScale = MediaQuery.textScalerOf(context).scale(1.0);
    final oneColumn = textScale > 1.15;
    final tileExtent = 64 + textScale * (15 + 3 * 11.5) * 1.35;
    // 2026-12-16 (аудит 16.12, адаптивность): от 840 dp (планшет, окно) — столбец шире и плитки в 3 (до 1200 dp) или 4 колонки, а не 2 колонки по 720 dp
    final screenW = MediaQuery.sizeOf(context).width;
    final wide = screenW >= 840;
    final tileCols = !wide ? 2 : (screenW >= 1200 ? 4 : 3);
    final isAdmin = s?.showAdmin ?? false;
    final canOrder = s?.canRoute('/admin/purchase') ?? false;
    // 2026-12-11 (аудит раунда 4, Д-2): на планшете «Главная» не растягивается на всю ширину (плитки по 620 px) — столбец не шире 720 dp
    return MaxWidthBody(maxWidth: wide ? 1100 : 720, child: RefreshIndicator(
      onRefresh: () {
        unawaited(ref.read(phoneRequestProvider.notifier).refresh(force: true)); // 2026-12-05: плашка «укажите номер»
        return _load();
      },
      child: ListView(
        // 13.10: viewPadding — отступ под строку состояния не «съедается» Scaffold оболочки (часы наезжали на шапку).
        padding: EdgeInsets.fromLTRB(16, MediaQuery.viewPaddingOf(context).top + 12, 16, 16),
        children: [
          Row(
            children: [
              // 2026-10-26 (живой аудит, П1/П2, С-7): аватар в тёмной теме — серая заливка и жёлтая рамка (был navy на чёрном).
              Semantics(
                button: true,
                label: l.profileTitle,
                excludeSemantics: true,
                child: InkWell(
                  onTap: () => context.push('/profile'),
                  borderRadius: BorderRadius.circular(24),
                  child: Container(
                    width: 48,
                    height: 48,
                    alignment: Alignment.center,
                    decoration: BoxDecoration(
                      shape: BoxShape.circle,
                      color: p.avatarBg,
                      border: Border.all(color: p.avatarBorder, width: 2),
                    ),
                    child: Text(
                      initials(s?.userName ?? '?').toUpperCase(),
                      style: TextStyle(color: p.onAvatar, fontWeight: FontWeight.w800, fontSize: 14),
                    ),
                  ),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    // 2026-11-26 (проверка в эмуляторе): длинное имя («Автозапчасти Тест») обрезалось до «Автозапчасти Те…» — переносится на вторую строку
                    Text(s?.userName ?? '', maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                    Text(
                      [s?.companyName, s?.cashboxName].whereType<String>().where((e) => e.isNotEmpty).join(' · '),
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(fontSize: 12, color: p.textSoft),
                    ),
                  ],
                ),
              ),
              // 13.10, макет О8: поиск товаров, клиентов, разделов и отложенных чеков.
              IconButton.outlined(style: _hdrBtn, tooltip: l.searchAll, onPressed: () => context.push('/search'), icon: const Icon(Icons.search_rounded)),
              const SizedBox(width: 4),
              Badge(
                isLabelVisible: pending > 0,
                label: Text('$pending'),
                child: IconButton.outlined(style: _hdrBtn, tooltip: l.sync, onPressed: () => context.push('/sync'), icon: const Icon(Icons.sync_rounded)),
              ),
              // 2026-10-26 (живой аудит, П2, Н-6): профиль был доступен только касанием аватара — теперь и значок ⚙ в шапке.
              const SizedBox(width: 4),
              IconButton.outlined(style: _hdrBtn, tooltip: l.profileTitle, onPressed: () => context.push('/profile'), icon: const Icon(Icons.settings_outlined)),
            ],
          ),
          const SizedBox(height: 16),
          Container(
            padding: const EdgeInsets.all(18),
            decoration: BoxDecoration(
              color: p.heroBg,
              borderRadius: BorderRadius.circular(20),
              border: Border.all(color: p.heroBorder),
            ),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Icon(Icons.circle, size: 9, color: shift.isOpen ? p.heroOk : p.heroBad),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(
                        shift.isOpen ? l.shiftOpenSince(opened == null ? '—' : TimeOfDay.fromDateTime(opened).format(context)) : l.shiftClosed,
                        style: const TextStyle(color: Colors.white, fontSize: 13, fontWeight: FontWeight.w600),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 12),
                Text(l.mySalesForShift, style: TextStyle(color: p.heroTextSoft, fontSize: 12)),
                const SizedBox(height: 4),
                Row(
                  crossAxisAlignment: CrossAxisAlignment.end,
                  children: [
                    Expanded(
                      child: FittedBox(
                        fit: BoxFit.scaleDown,
                        alignment: Alignment.centerLeft,
                        child: Text(
                          noTotals ? '—' : '${money(shift.shift?.salesTotal ?? 0)} ${l.som}',
                          style: const TextStyle(color: T.accent, fontSize: 30, fontWeight: FontWeight.w800),
                        ),
                      ),
                    ),
                    const SizedBox(width: 8),
                    if (!noTotals) Text(l.checksCount(shift.shift?.salesCount ?? 0), style: TextStyle(color: p.heroTextSoft, fontSize: 12)),
                  ],
                ),
                if (shift.cached && shift.shift != null) ...[
                  const SizedBox(height: 4),
                  Text(
                    [
                      noTotals ? l.noDataOffline : l.dataAsOf(TimeOfDay.fromDateTime(shift.fetchedAt!).format(context)),
                      if (pending > 0) l.unsentOnPhone(pending),
                    ].join(' · '),
                    style: TextStyle(color: p.heroTextSoft, fontSize: 11.5),
                  ),
                ],
                // 2026-10-29 (инфографика, спека Fable): чем платили в этой смене — полоса и проценты (нет продаж — не показываем).
                if (!noTotals && shift.shift != null && (shift.shift!.cashSales + shift.shift!.nonCashSales + shift.shift!.debtSales) > 0) ...[
                  const SizedBox(height: 12),
                  PaymentSplit(cash: shift.shift!.cashSales, nonCash: shift.shift!.nonCashSales, debt: shift.shift!.debtSales, onDark: true),
                ],
                const SizedBox(height: 14),
                if (shift.isOpen)
                  OutlinedButton(
                    style: OutlinedButton.styleFrom(
                      minimumSize: const Size.fromHeight(48),
                      backgroundColor: Colors.transparent,
                      foregroundColor: Colors.white,
                      side: BorderSide(color: p.heroOutline),
                    ),
                    onPressed: () => context.push('/close-shift'),
                    child: Text(l.closeShift),
                  )
                else
                  FilledButton(
                    key: const Key('openShiftBtn'), // 2026-11-05 (E2E)
                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)),
                    onPressed: _openShift,
                    child: Text(l.openShift),
                  ),
              ],
            ),
          ),
          // 2026-12-05 (просьба бэкенда): «укажите номер телефона» — владельцу и администратору, пока не нажмут кнопку
          const PhoneRequestBanner(margin: EdgeInsets.only(top: 10)),
          // 2026-12-11 (аудит 11.12): «N чеков ждут смену» — чтобы тупик «смена закрыта сервером» был виден сразу
          const ShiftWaitingBar(margin: EdgeInsets.only(top: 10)),
          // 2026-10-26 (голос-управление, В7): «Задач на сегодня: 2 · просрочено 1» и напоминание — тапом в «Мои задачи».
          TasksTodayPlate(
            onTap: () async {
              await context.push('/tasks/my');
              if (mounted) ref.invalidate(myTasksProvider); // вернулись — плашка пересчитывается
            },
          ),
          // 2026-10-26 (живой аудит, П2, 5.1 «Главная»): администратору и владельцу «Управление» сразу под карточкой смены,
          // а не после прокрутки (макеты Т8, Т11).
          if (isAdmin) ...[
            const SizedBox(height: 10),
            Panel(
              color: p.heroBg,
              onTap: () => context.push('/admin'),
              child: Row(
                children: [
                  const Icon(Icons.dashboard_customize_outlined, color: T.accent),
                  const SizedBox(width: 12),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          l.admin,
                          style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 15),
                        ),
                        Text(l.adminSub, style: TextStyle(color: p.heroTextSoft, fontSize: 12)),
                      ],
                    ),
                  ),
                  const Icon(Icons.chevron_right_rounded, color: Colors.white),
                ],
              ),
            ),
          ],
          // 2026-10-22 (мобилка, деньги, К-1): на этой кассе смена другого кассира — продавать в неё нельзя, откройте свою.
          if (!shift.isOpen && shift.foreignShift) ...[
            const SizedBox(height: 10),
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(color: context.pal.warnSoft, borderRadius: BorderRadius.circular(12)),
              child: Row(
                children: [
                  Icon(Icons.person_off_outlined, color: p.warn, size: 18),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(l.foreignShiftHint, style: TextStyle(color: p.warn, fontSize: 12.5)),
                  ),
                ],
              ),
            ),
          ],
          // 2026-10-29 (аудит мобилки, п. 5): плашка следит за связью сама (ApiClient.link) и уходит, когда связь вернулась
          // 2026-10-29 (полная изоляция аккаунтов): загрузка данных этого аккаунта и неотправленные продажи других аккаунтов
          // 2026-10-31 (владелец: «режимы должны отличаться в интерфейсе»): режим магазина виден на главной — значок, цвет, название
          Padding(padding: const EdgeInsets.only(top: 12), child: _ShopModeChip(mode: ref.watch(prefsProvider).shop, chosen: ref.watch(prefsProvider).shopShown)),
          const AccountLoadBanner(margin: EdgeInsets.only(top: 10)),
          LinkBanner(force: shift.error != null, dataAt: shift.fetchedAt, detail: l.offlineWorking, margin: const EdgeInsets.only(top: 10)),
          // 2026-11-01 (обновление через GitHub): «Доступна версия X»; пока в чеке есть позиции (идёт продажа) — не показывается
          const UpdateBanner(margin: EdgeInsets.only(top: 10), hideWhenSelling: true),
          const PaidGraceNotice(), // 2026-12-13: «функции ещё работают до …» — только владельцу и администратору
          const SubscriptionBanner(margin: EdgeInsets.only(top: 10)), // 2026-12-19 (аудит тарифов): «Подписка до …» и напоминание за 7/3/1 день — владельцу и администратору
          const SizedBox(height: 14),
          GridView(
            padding: EdgeInsets.zero, // 2026-12-13: без этого сетка добавляла сверху отступ строки состояния — пустота под «Режимом магазина»
            shrinkWrap: true,
            physics: const NeverScrollableScrollPhysics(),
            gridDelegate: SliverGridDelegateWithFixedCrossAxisCount(crossAxisCount: tileCols, mainAxisSpacing: 10, crossAxisSpacing: 10, mainAxisExtent: tileExtent),
            children: homeTiles(context, ref.watch(prefsProvider).shop, ref.watch(prefsProvider).shopChosen),
          ),
          // 13.10: операции старой кассы — внесение/изъятие, долги, отложенные чеки. 2026-10-26 (П2, С-2): подписи в 2 строки.
          const SizedBox(height: 10),
          LayoutBuilder(
            builder: (c, box) {
              final half = wide ? (box.maxWidth - 8 * 3) / 4 : (box.maxWidth - 8) / 2; // 2026-12-16: на планшете четыре кнопки в ряд
              Widget action(IconData icon, String label, String route, {bool full = false}) => SizedBox(
                width: full || oneColumn ? box.maxWidth : half,
                child: _ActionButton(icon: icon, label: label, onTap: () => context.push(route)),
              );
              return Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  action(Icons.swap_vert_rounded, l.cashInOut, '/cash'),
                  action(Icons.account_balance_wallet_outlined, l.debts, '/debts'),
                  action(Icons.pause_circle_outline_rounded, l.heldChecks, '/held'),
                  // 13.10, макет С8: прокат.
                  action(Icons.event_repeat_rounded, l.rentals, '/rentals'),
                ],
              );
            },
          ),
          if (_low > 0) ...[
            const SizedBox(height: 12),
            Panel(
              // 2026-10-26 (П2, Н-5): «Сообщите администратору» — только кассиру. Администратору и владельцу — «заказать»
              // со ссылкой на заказ поставщику (если раздел открыт), иначе — список «Заканчиваются».
              onTap: () => isAdmin && canOrder ? openGated(context, '/admin/purchase') : context.go('/stock?filter=low'),
              child: Row(
                children: [
                  Container(
                    width: 36,
                    height: 36,
                    decoration: BoxDecoration(color: context.pal.dangerSoft, borderRadius: BorderRadius.circular(10)),
                    alignment: Alignment.center,
                    child: Text(
                      '!',
                      style: TextStyle(color: p.danger, fontWeight: FontWeight.w800, fontSize: 18),
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(l.runningOut(_low), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 14)),
                        Text(isAdmin ? (canOrder ? l.supplierOrder : l.tabStock) : l.tellAdmin, style: TextStyle(fontSize: 12, color: p.textSoft)),
                      ],
                    ),
                  ),
                  const Icon(Icons.chevron_right_rounded),
                ],
              ),
            ),
          ],
        ],
      ),
    ));
  }
}

/// 2026-10-26 (живой аудит, П2, Н-2): значки шапки главной — касание 48 dp (было 40).
final _hdrBtn = IconButton.styleFrom(fixedSize: const Size(48, 48));

/// 2026-10-26 (живой аудит, П2, С-2): кнопка операции — значок и подпись до трёх строк (раньше одна строка с «…»; на кыргызском «Кийинкиге калтырылган чектер» не помещалось в две).
class _ActionButton extends StatelessWidget {
  final IconData icon;
  final String label;
  final VoidCallback onTap;
  const _ActionButton({required this.icon, required this.label, required this.onTap});
  @override
  Widget build(BuildContext context) => OutlinedButton.icon(
    style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52), padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 8)),
    onPressed: onTap,
    icon: Icon(icon, size: 18),
    label: Text(label, maxLines: 3, overflow: TextOverflow.ellipsis, textAlign: TextAlign.center, style: const TextStyle(fontSize: 13)),
  );
}

/// 2026-10-31 (режим магазина): набор и порядок плиток главной. Режим не выбран — прежний набор (Продажа, Сканер, Чеки, Склад).
/// Продажа всегда первая; остальные плитки ведут в готовые разделы с нужным фильтром.
List<Widget> homeTiles(BuildContext context, ShopMode mode, bool chosen) {
  final l = context.l;
  final sale = _Tile(icon: Icons.shopping_cart_outlined, title: l.tabSale, sub: l.newCheck, accent: true, onTap: () => context.go('/sale'));
  if (!chosen) {
    return [
      sale,
      _Tile(icon: Icons.qr_code_scanner_rounded, title: l.tabScan, sub: l.scanTileSub, onTap: () => context.go(PaidTools.routeLocked('/scan?mode=price') ? '/scan' : '/scan?mode=price')), // 2026-12-13: «Проверка цены» закрыта — плитка открывает сканер продажи
      _Tile(icon: Icons.receipt_long_outlined, title: l.tabChecks, sub: l.checksTileSub, onTap: () => context.go('/checks')),
      _Tile(icon: Icons.inventory_2_outlined, title: l.tabStock, sub: l.stockTileSub, onTap: () => context.go('/stock')),
    ];
  }
  final receive = _Tile(key: const Key('tileReceive'), icon: Icons.move_to_inbox_outlined, title: l.tileReceive, sub: l.tileReceiveSub, onTap: () => context.push('/stock/receive'));
  switch (mode) {
    case ShopMode.clothing:
      return [
        sale,
        _Tile(key: const Key('tileSizes'), icon: Icons.checkroom_rounded, title: l.tileSizes, sub: l.tileSizesSub, onTap: () => context.push('/sizes')),
        receive,
        _Tile(icon: Icons.inventory_2_outlined, title: l.tabStock, sub: l.tileStockSub, onTap: () => context.go('/stock')),
      ];
    case ShopMode.grocery:
      return [
        sale,
        _Tile(key: const Key('tileWeighed'), icon: Icons.scale_rounded, title: l.tileWeighed, sub: l.tileWeighedSub, onTap: () => context.go('/stock?filter=weight')),
        _Tile(key: const Key('tileExpiry'), icon: Icons.event_busy_outlined, title: l.tileExpiry, sub: l.tileExpirySub, lockRoute: '/stock?filter=expiry', onTap: () => openGated(context, '/stock?filter=expiry', go: true)),
        receive,
      ];
    case ShopMode.hardware:
      return [
        sale,
        _Tile(key: const Key('tileUnits'), icon: Icons.straighten_rounded, title: l.tileUnits, sub: l.tileUnitsSub, onTap: () => context.go('/stock?filter=units')),
        receive,
        _Tile(icon: Icons.inventory_2_outlined, title: l.tabStock, sub: l.tileStockSub, onTap: () => context.go('/stock')),
      ];
    case ShopMode.bazaar:
      // 2026-11-22 («Базар»): быстрые продажи; приход, долги, чеки — готовые разделы (отдельных серверных функций у сферы пока нет)
      return [
        sale,
        receive,
        _Tile(icon: Icons.receipt_long_outlined, title: l.tabChecks, sub: l.checksTileSub, onTap: () => context.go('/checks')),
        _Tile(icon: Icons.account_balance_wallet_outlined, title: l.debts, sub: l.tileDebtsSub, onTap: () => context.push('/debts')),
      ];
    case ShopMode.autoparts:
      // 2026-11-22 («Автозапчасти»): склад (поиск по каталожному номеру — в строке поиска «Продажи» и «Склада»), приход, чеки
      return [
        sale,
        _Tile(icon: Icons.inventory_2_outlined, title: l.tabStock, sub: l.tileStockSub, onTap: () => context.go('/stock')),
        receive,
        _Tile(icon: Icons.receipt_long_outlined, title: l.tabChecks, sub: l.checksTileSub, onTap: () => context.go('/checks')),
      ];
    case ShopMode.services:
      return [
        sale,
        _Tile(key: const Key('tileRentals'), icon: Icons.event_repeat_rounded, title: l.rentals, sub: l.tileRentalsSub, onTap: () => context.push('/rentals')),
        _Tile(icon: Icons.receipt_long_outlined, title: l.tabChecks, sub: l.checksTileSub, onTap: () => context.go('/checks')),
        _Tile(icon: Icons.account_balance_wallet_outlined, title: l.debts, sub: l.tileDebtsSub, onTap: () => context.push('/debts')),
      ];
  }
}

/// Плашка режима магазина на главной: цветной значок режима и название. 2026-11-22: только показ — сфера приходит с сервера, выбора в мобилке нет.
class _ShopModeChip extends StatelessWidget {
  final ShopMode mode;
  final bool chosen;
  const _ShopModeChip({required this.mode, required this.chosen});
  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final color = chosen ? mode.accent : pal.textSoft;
    return Semantics(
        label: '${l.shopModeTitle}: ${chosen ? mode.title(l) : l.shopModeNotChosen}',
        excludeSemantics: true,
        child: Container(
          key: const Key('shopModeChip'),
            constraints: const BoxConstraints(minHeight: 48),
            padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
            decoration: BoxDecoration(
              color: color.withValues(alpha: 0.10),
              borderRadius: BorderRadius.circular(14),
              border: Border.all(color: color.withValues(alpha: 0.55)),
            ),
            child: Row(
              children: [
                Container(
                  width: 32,
                  height: 32,
                  decoration: BoxDecoration(color: color, shape: BoxShape.circle),
                  child: Icon(chosen ? mode.icon : Icons.storefront_outlined, size: 18, color: Colors.white),
                ),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(l.shopModeTitle, style: TextStyle(fontSize: 11, color: pal.textSoft)),
                      Text(chosen ? mode.title(l) : l.shopModeNotChosen, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 14)),
                    ],
                  ),
                ),
              ],
            ),
          ),
    );
  }
}

class _Tile extends StatelessWidget {
  final IconData icon;
  final String title;
  final String sub;
  final bool accent;
  final VoidCallback onTap;
  final String? lockRoute; // 2026-12-13: платный раздел — у названия замок, пока он закрыт
  const _Tile({super.key, required this.icon, required this.title, required this.sub, required this.onTap, this.accent = false, this.lockRoute});
  @override
  Widget build(BuildContext context) => Panel(
    color: accent ? T.accent : null,
    onTap: onTap,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      mainAxisAlignment: MainAxisAlignment.spaceBetween,
      children: [
        Icon(icon, color: accent ? T.navy : null),
        Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            lockRoute == null ? _title() : PaidLockLabel(route: lockRoute!, child: _title()),
            // 2026-10-26 (П2, С-2): подпись плитки — до трёх строк (кыргызский, шрифт 1,3×), высота плитки считается от шрифта.
            Text(
              sub,
              maxLines: 3,
              overflow: TextOverflow.ellipsis,
              style: TextStyle(fontSize: 11.5, color: accent ? T.navy : context.pal.textSoft),
            ),
          ],
        ),
      ],
    ),
  );

  Widget _title() => Text(
    title,
    maxLines: 1,
    overflow: TextOverflow.ellipsis,
    style: TextStyle(fontWeight: FontWeight.w800, fontSize: 15, color: accent ? T.navy : null),
  );
}

/// 2026-11-05 (аудит №4, М6-22): открытие смены вынесено из главной — её же вызывает «Открыть смену» на экране продажи.
Future<void> openShiftFlow(BuildContext context, WidgetRef ref) async {
  final l = context.l;
  // 2026-11-05 (аудит №3, М4-12): «Остаток по системе» из последней закрытой смены — как в кассе 1.17.73 (жалоба клиента: смену открывали
  // с нулём при деньгах в ящике). Не узнали за 5 с — открываем как раньше, но ноль нужно подтвердить.
  final box = ref.read(sessionProvider)?.cashboxId;
  final system = await ref.read(shiftRepoProvider).lastClosedCash(box).timeout(const Duration(seconds: 5), onTimeout: () => null);
  if (!context.mounted) return;
  final known = system?.cash ?? 0;
  // 2026-10-26 (живой аудит, П2, Н-10): у поля суммы теперь есть подпись «Сумма в кассе на начало смены» и «сом».
  final cash = await askNumber(
    context,
    title: l.openShift,
    hint: system == null
        ? l.openingCashHint
        : '${context.t5('Остаток по системе', 'Системадагы калдык', 'Tizim qoldig\'i', 'System balance', 'Sistem bakiyesi')}: ${money(known)} ${l.som}'
            '${system.estimated ? ' (${context.t5('расчётный', 'эсептелген', 'hisoblangan', 'estimated', 'hesaplanan')})' : ''}',
    label: l.openingCashField,
    suffix: l.som,
    initial: known,
    ok: l.openShift,
  );
  if (cash == null || !context.mounted) return;
  // Ноль при остатке по системе — спросить; остаток не узнали — тоже подтвердить ноль (молча открывать с нулём нельзя).
  if (cash == 0 && (system == null || known > 0.005)) {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        content: Text(system == null
            ? c.t5('Остаток по системе не загрузился. Открыть смену с нулевой суммой? Проверьте деньги в ящике.',
                'Системадагы калдык жүктөлгөн жок. Сменаны нөлдүк сумма менен ачабызбы? Акчаны текшериңиз.',
                'Tizim qoldig\'i yuklanmadi. Smenani nol summa bilan ochamizmi? Qutidagi pulni tekshiring.',
                'The system balance did not load. Open the shift with zero? Check the cash in the drawer.',
                'Sistem bakiyesi yüklenmedi. Vardiya sıfırla açılsın mı? Çekmecedeki parayı kontrol edin.')
            : known > 0.005
                ? c.t5('Остаток по системе ${money(known)}, а вы вводите 0. Открыть смену с нулём?',
                    'Системадагы калдык ${money(known)}, ал эми сиз 0 киргизип жатасыз. Сменаны нөл менен ачабызбы?',
                    'Tizim qoldig\'i ${money(known)}, siz esa 0 kiritayapsiz. Smenani nol bilan ochamizmi?',
                    'The system balance is ${money(known)}, but you enter 0. Open the shift with zero?',
                    'Sistem bakiyesi ${money(known)}, siz ise 0 giriyorsunuz. Vardiya sıfırla açılsın mı?')
                : ''),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(c.t5('Открыть с нулём', 'Нөл менен ачуу', 'Nol bilan ochish', 'Open with zero', 'Sıfırla aç'))),
        ],
      ),
    );
    if (ok != true || !context.mounted) return;
  }
  try {
    await ref.read(shiftProvider.notifier).open(cash);
  } on ApiException catch (e) {
    // 2026-11-05 (М4-12): после тайм-аута повтор даёт 400 «уже открыта» — обновляем главную, смена появится
    if (e.status == 400) await ref.read(shiftProvider.notifier).refresh();
    if (context.mounted) toast(context, e.message, error: true);
  }
}
