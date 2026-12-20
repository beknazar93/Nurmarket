import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'logout_guard.dart';
import '../../core/ai/ai_access.dart';
import '../../core/catalog/global_products.dart';
import '../../core/db/database.dart';
import '../../core/link/kassa_link.dart';
import 'language_picker.dart';
import '../../core/providers.dart';
import '../../core/shop_mode.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/theme/brand_mark.dart';
import '../../core/theme/tokens.dart';
import '../../core/tester/tester_mode.dart';
import '../../core/update/app_update_service.dart';
import '../../core/update/update_ui.dart';
import '../../core/util/ui.dart';
import '../sale/piece_sale_mode.dart';
import '../../core/mode/mode_profile.dart' show ModeSource;
import '../../core/mode/mode_provider.dart';
import '../admin/advisor.dart';
import '../terminal/terminal_mode.dart' show TerminalModeTile, TerminalScreenRule, terminalDisplayDp, terminalModeProvider;
import '../admin/ai_access_ui.dart';
import 'kassa_link_screen.dart';
import 'printer_settings.dart';
import 'customer_display_screen.dart';
import 'sunmi_scanner_screen.dart';

/// Профиль (Т19): касса, язык, тёмная тема, работа без интернета (очередь), выход.
class ProfileScreen extends ConsumerWidget {
  const ProfileScreen({super.key});

  static const languages = {'ru': 'Русский', 'ky': 'Кыргызча', 'en': 'English', 'tr': 'Türkçe', 'uz': "O'zbekcha"};

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final l = context.l;
    final pal = context.pal;
    final s = ref.watch(sessionProvider);
    final prefs = ref.watch(prefsProvider);
    final pending = ref.watch(pendingCountProvider).value ?? 0;
    // 2026-10-26 (владелец: ИИ — не больше 2 сотрудникам): правило «кому разрешён ИИ» — статус рядом с «Настройкой ИИ».
    final aiPolicy = ref.watch(aiPolicyProvider).value;
    Widget item(IconData icon, String title, {String? sub, Widget? subWidget, Widget? trailing, VoidCallback? onTap, Color? tint}) => ListTile(
      leading: Container(
        width: 36,
        height: 36,
        decoration: BoxDecoration(color: tint?.withValues(alpha: 0.16) ?? pal.window, borderRadius: BorderRadius.circular(10)),
        child: Icon(icon, size: 20, color: tint),
      ),
      title: Text(title, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5)),
      subtitle: subWidget ?? (sub == null ? null : Text(sub, style: TextStyle(fontSize: 12, color: pal.textSoft))),
      trailing: trailing,
      onTap: onTap,
    );
    return Scaffold(
      appBar: ScreenTitle(l.profileTitle), // 2026-10-26 (П2): у экрана был пустой заголовок
      // 2026-12-11 (аудит раунда 4, Д-2): на планшете «Профиль» не растягивается на всю ширину
      body: MaxWidthBody(child: ListView(
        padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
        children: [
          Row(
            children: [
              CircleAvatar(
                radius: 28,
                backgroundColor: T.accent,
                child: Text(
                  initials(s?.userName ?? '?').toUpperCase(),
                  style: const TextStyle(color: T.navy, fontWeight: FontWeight.w800, fontSize: 18),
                ),
              ),
              const SizedBox(width: 14),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(s?.userName ?? '', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
                    Text(
                      [s?.companyName, s?.role, s?.cashboxName].whereType<String>().where((e) => e.isNotEmpty).join(' · '),
                      style: TextStyle(fontSize: 12.5, color: pal.textSoft),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 16),
          Panel(
            padding: EdgeInsets.zero,
            child: Column(
              children: [
                item(
                  Icons.point_of_sale_rounded,
                  l.cashbox,
                  sub: s?.cashboxName,
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => context.push('/cashbox'),
                ),
                // 2026-10-20, владелец: «исправь подключение к принтерам» — вместо «в следующем обновлении» настройка печати.
                item(
                  Icons.print_outlined,
                  l.receiptPrinter,
                  sub: l.prnSub,
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const PrinterSettingsScreen())),
                ),
                // 2026-12-13 (пакет Г режима кассы для терминалов): «Весы» — отправка PLU на весы по сети (Rongta, TM-30F); владельцу и администратору
                if (s?.isAdmin ?? false) item(Icons.scale_rounded, context.t5('Весы', 'Таразалар', 'Tarozilar', 'Scales', 'Tartılar'), sub: context.t5('Отправка товаров на весы по сети', 'Товарларды таразага тармак аркылуу жөнөтүү', 'Tovarlarni taroziga tarmoq orqali yuborish', 'Sending goods to scales over the network', 'Ürünleri tartıya ağ üzerinden gönderme'), trailing: const Icon(Icons.chevron_right_rounded), onTap: () => context.push('/scales')),
                // 2026-12-13 («телефон как сканер»): только на устройстве в режиме кассы (терминал принимает коды с телефонов); владельцу и администратору
                if ((s?.isAdmin ?? false) && ref.watch(terminalModeProvider) && TerminalScreenRule.displayFits(terminalDisplayDp(context)))
                  item(
                    Icons.phone_android_rounded,
                    context.t5('Телефон как сканер', 'Телефон сканер катары', 'Telefon skaner sifatida', 'Phone as a scanner', 'Tarayıcı olarak telefon'),
                    sub: context.t5('Телефон сканирует штрихкоды в чек терминала', 'Телефон штрих-коддорду терминалдын чегине сканерлейт', 'Telefon shtrix-kodlarni terminal chekiga skanerlaydi', 'A phone scans barcodes into the terminal receipt', 'Telefon barkodları terminal fişine tarar'),
                    trailing: const Icon(Icons.chevron_right_rounded),
                    onTap: () => context.push('/phone-scanner'),
                  ),
                // 2026-12-13 (владелец: «в мобилке 2 экран не работает»): «Экран покупателя» — маленький экран Sunmi T2 Mini; не Sunmi — карточки нет
                const CustomerDisplayTile(),
                // 2026-12-13 («Скан sunmi не работает»): камера окна SCAN как сканер, проверка и «Скопировать сведения»; не Sunmi — строки нет
                const SunmiScannerTile(),
                // 2026-10-27: «Связь с кассой» — сопряжение телефона с кассой по QR (сканер для кассы). Только в мобилке.
                if (KassaLink.supported)
                  ListenableBuilder(
                    listenable: KassaLink.instance,
                    builder: (context, _) {
                      final link = KassaLink.instance;
                      if (!link.loaded) link.ensureLoaded();
                      return item(
                        Icons.cast_connected_rounded,
                        l.klTitle,
                        sub: !link.isPaired ? l.klProfileOff : [if (link.kassaName.isNotEmpty) l.klKassaName(link.kassaName), link.status.text(l)].join(' · '),
                        trailing: const Icon(Icons.chevron_right_rounded),
                        onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const KassaLinkScreen())),
                      );
                    },
                  ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          const UpdateBanner(margin: EdgeInsets.only(bottom: 12)), // 2026-11-01: обновление через GitHub
          const AiAccessBanner(), // 2026-10-26: «Рекомендуем ограничить ИИ двумя сотрудниками» — только владельцу и пока список не задан
          Panel(
            padding: EdgeInsets.zero,
            child: Column(
              children: [
                item(
                  Icons.language_rounded,
                  l.language,
                  trailing: Text(languages[prefs.locale.languageCode] ?? '', style: TextStyle(color: pal.textSoft)),
                  // 2026-11-29 (жалоба владельца: «не могу выбрать узбекский»): при открытии пакет «Язык» проверяется заново, закрытый язык нажимается —
                  // окно «Языковой пакет не подключён» с «Проверить снова» (language_picker.dart)
                  onTap: () async {
                    final code = await showLanguagePicker(context, current: prefs.locale.languageCode);
                    if (code != null) ref.read(prefsProvider.notifier).setLocale(code);
                  },
                ),
                // 2026-10-31 (владелец: «режим магазина тоже добавь в мобилку»): сфера магазина, как «Сфера магазина» кассы.
                // 2026-11-22 (владелец: «у клиента нет возможности выбора сферы в мобилке»): только показ — сферу выбирает владелец в кассе/CRM,
                // телефон берёт её с сервера (ShopModeSync.syncFromServer); нажатия и окна выбора нет.
                item(
                  prefs.shopShown ? prefs.shop.icon : Icons.storefront_outlined,
                  l.shopModeTitle,
                  tint: prefs.shopShown ? prefs.shop.accent : null,
                  sub: prefs.shopShown ? prefs.shop.title(l) : l.shopModeNotChosen,
                ),
                // 2026-11-20 (тариф «Мини», Простой режим): переключатель вручную — до появления тарифа «Мини» на сервере; по умолчанию выключен.
                // На тарифе «Мини» режим включён всегда (выключить нельзя).
                item(
                  Icons.view_agenda_outlined,
                  context.t5('Простой режим (для базара)', 'Жөнөкөй режим (базар үчүн)', "Oddiy rejim (bozor uchun)", 'Simple mode (for the market)', 'Basit mod (pazar için)'),
                  sub: context.t5('3 вкладки, крупные кнопки, продажа за 3 нажатия', '3 өтмөк, чоң баскычтар, 3 басуу менен сатуу', "3 ta tab, katta tugmalar, 3 bosishda sotuv", '3 tabs, big buttons, a sale in 3 taps', '3 sekme, büyük düğmeler, 3 dokunuşta satış'),
                  trailing: Semantics(
                    label: 'simple mode',
                    child: Switch(
                      key: const Key('simpleModeSwitch'),
                      value: ref.watch(modeProfileProvider).simple,
                      onChanged: ref.watch(modeProfileProvider).source == ModeSource.plan ? null : (v) => ref.read(simpleModeProvider.notifier).set(v),
                    ),
                  ),
                ),
                // 2026-12-13 (режим кассы для терминалов): «Режим кассы как на компьютере» — для терминалов и планшетов, включает владелец или администратор
                const TerminalModeTile(),
                // 2026-10-27 (ревью М-6): быстро выключить продажу штуки из упаковки, если сервер её не понимает
                item(
                  Icons.view_in_ar_rounded,
                  l.pieceSaleMode,
                  sub: l.pieceSaleModeSub,
                  trailing: Semantics(
                    label: l.pieceSaleMode,
                    child: Switch(key: const Key('pieceSaleSwitch'), value: ref.watch(pieceSaleProvider), onChanged: (v) => ref.read(pieceSaleProvider.notifier).setOn(v)),
                  ),
                ),
                // 13.10, макет ТМ3: светлая, тёмная или как в системе.
                // 14.10, владелец: «Нур Советник — настройка и добавление ИИ».
                item(
                  Icons.auto_awesome_rounded,
                  l.aiSettings,
                  sub: aiPolicy == null ? null : AiAccess.statusText(l, s, aiPolicy),
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const AiSettingsScreen())),
                ),
                // 2026-10-26: кому разрешён ИИ (не больше 2 сотрудников) — задаёт владелец или администратор.
                if (AiAccess.canManage(s))
                  item(
                    Icons.groups_2_outlined,
                    l.aiAccTitle,
                    sub: aiPolicy == null
                        ? null
                        : aiPolicy.isSet
                        ? l.aiAccCounter(aiPolicy.users!.length, AiAccess.limit)
                        : l.aiAccNotSet,
                    trailing: const Icon(Icons.chevron_right_rounded),
                    onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const AiAccessScreen())),
                  ),
                // 2026-10-26 (голос-управление, В5): режим помощника и журнал действий ИИ (доступны всем по роли).
                item(
                  Icons.tune_rounded,
                  l.assistantTitle,
                  sub: l.assistantSub,
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => context.push('/ai/settings'),
                ),
                item(
                  Icons.history_rounded,
                  l.aiLogTitle,
                  sub: s != null && s.isAdmin ? l.aiLogSubAll : l.aiLogMineOnly,
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => context.push('/ai/log'),
                ),
                item(Icons.dark_mode_outlined, l.appearance),
                // 14.10, владелец: «смена темы по времени» — четвёртый вариант и часы тёмной темы.
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                  child: Wrap(
                    spacing: 6,
                    runSpacing: 6,
                    children: [
                      for (final (v, label) in [('light', l.themeLight), ('dark', l.themeDark), ('system', l.themeSystem), ('auto', l.themeAuto)])
                        ChoiceChip(label: Text(label), selected: prefs.mode == v, onSelected: (_) => ref.read(prefsProvider.notifier).setMode(v)),
                    ],
                  ),
                ),
                if (prefs.auto)
                  Padding(
                    padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                    child: Row(
                      children: [
                        Text(l.darkFrom),
                        const SizedBox(width: 6),
                        OutlinedButton(
                          onPressed: () async {
                            final t = await showTimePicker(
                              context: context,
                              initialTime: TimeOfDay(hour: prefs.darkFrom ~/ 60, minute: prefs.darkFrom % 60),
                            );
                            if (t != null) await ref.read(prefsProvider.notifier).setDarkHours(from: t.hour * 60 + t.minute);
                          },
                          child: Text(PrefsController.hhmm(prefs.darkFrom)),
                        ),
                        const SizedBox(width: 6),
                        Text(l.darkTo),
                        const SizedBox(width: 6),
                        OutlinedButton(
                          onPressed: () async {
                            final t = await showTimePicker(
                              context: context,
                              initialTime: TimeOfDay(hour: prefs.darkTo ~/ 60, minute: prefs.darkTo % 60),
                            );
                            if (t != null) await ref.read(prefsProvider.notifier).setDarkHours(to: t.hour * 60 + t.minute);
                          },
                          child: Text(PrefsController.hhmm(prefs.darkTo)),
                        ),
                      ],
                    ),
                  ),
                item(
                  Icons.wifi_off_rounded,
                  l.offlineMode,
                  sub: l.waitingToSend(pending),
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => context.push('/sync'),
                ),
                // 2026-10-27: встроенный справочник готовых наименований NurCRM — сколько товаров, от какой выгрузки, сколько добавлено
                item(
                  Icons.menu_book_outlined,
                  l.globalCatalogTitle,
                  sub: ref
                      .watch(globalCatalogStatusProvider)
                      .when(
                        data: (st) => st == null ? l.globalCatalogOff : l.globalCatalogStatus(groupThousands(st.count), niceCatalogDate(st.exportedAt), '${st.added}'),
                        loading: () => null,
                        error: (_, _) => l.globalCatalogOff,
                      ),
                ),
                // 2026-11-01, владелец: «обновление через GitHub» — версия приложения и ручная проверка (только Android)
                if (AppUpdateController.supported)
                  item(
                    Icons.system_update_alt_rounded,
                    l.updVersionTitle,
                    // 2026-12-11 (живая проверка): «Проверить обновления» справа сжимало заголовок до слогов («приложени-я») —
                    // кнопка-подпись ушла под версию, заголовок на всю ширину
                    subWidget: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(updateRowSubtitle(context, ref.watch(appUpdateProvider)), style: TextStyle(fontSize: 12, color: pal.textSoft)),
                        const SizedBox(height: 4),
                        Text(l.updCheck, style: TextStyle(color: pal.action, fontWeight: FontWeight.w700, fontSize: 12.5)) // 2026-12-11: жёлтый на белом не читался — цвет действия темы,
                      ],
                    ),
                    onTap: () => checkForUpdatesManually(context, ref),
                  ),
              ],
            ),
          ),
          const SizedBox(height: 24),
          OutlinedButton(
            style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52), foregroundColor: pal.danger),
            onPressed: () async {
              // 2026-10-29 («ничего не должно остаться»): с неотправленными продажами выйти нельзя — отправить, выгрузить в файл
              // или удалить, подтвердив словом; после этого выход стирает с телефона всё
              if (!await confirmCartDiscarded(context, ref)) return; // 2026-11-06 (аудит №5, М7-04): чек и отложенные не стираются молча
              if (!context.mounted) return;
              if (!await confirmQueueResolved(context, ref)) return;
              await ref.read(sessionProvider.notifier).logout();
              if (context.mounted) context.go('/login');
            },
            child: Text(l.logout),
          ),
          // 2026-10-22, брендбук NUR CRM: логотип внизу профиля («о приложении»).
          Padding(
            padding: const EdgeInsets.only(top: 28, bottom: 8),
            // 2026-10-27: 5 быстрых нажатий на логотип — «Режим тестировщика» (только тестовая сборка или по коду)
            child: Center(child: TesterTap(child: BrandLogo(width: 130, variant: pal.dark ? BrandVariant.dark : BrandVariant.light))),
          ),
        ],
      )),
    );
  }
}

/// Синхронизация (О10): что ждёт отправки, что не принято сервером, «Отправить сейчас».
class SyncScreen extends ConsumerStatefulWidget {
  const SyncScreen({super.key});
  @override
  ConsumerState<SyncScreen> createState() => _SyncScreenState();
}

class _SyncScreenState extends ConsumerState<SyncScreen> {
  bool _busy = false;
  String? _catalogAt;
  String? _legacyOwner;

  /// 2026-10-30 (оптимизация, п. 2): поток очереди создаётся один раз (раньше — в build() на каждую перерисовку); снятые записи
  /// и всё, что дальше первых 150, в SQL отсекаются (на экран идут последние 100 записей своего аккаунта).
  late final Stream<List<OutboxData>> _outbox;

  /// 2026-11-01 (приёмка, Н-9): чеки старше 5 суток считаются SQL по всей очереди, а не по последним записям экрана.
  Stream<int>? _stale;

  @override
  void initState() {
    super.initState();
    _outbox = ref.read(databaseProvider).watchOutbox(hideDropped: true, limit: 150);
    _readCatalogAt().then((v) => mounted ? setState(() => _catalogAt = v) : null);
    ref.read(databaseProvider).getSetting(OutboxMeta.legacyOwnerSetting).then((v) {
      if (!mounted) return;
      setState(() {
        _legacyOwner = v;
        _stale = ref.read(databaseProvider).watchStaleSalesFor(OutboxMeta.ownerOf(ref.read(sessionProvider)), legacyOwner: v);
      });
    });
  }

  /// 2026-10-29 (аудит, п. 2): «каталог обновлён» — время последней сверки с сервером (лента без изменений тоже сверка).
  Future<String?> _readCatalogAt() async {
    final db = ref.read(databaseProvider);
    return await db.getSetting('catalog.checkedAt') ?? await db.getSetting('catalog.syncedAt');
  }

  Future<void> _now() async {
    setState(() => _busy = true);
    await ref.read(syncProvider).runOnce(force: true);
    final at = await _readCatalogAt();
    if (mounted) {
      setState(() {
        _busy = false;
        _catalogAt = at;
      });
      final err = ref.read(syncProvider).lastError;
      if (err != null) toast(context, err, error: true);
    }
  }

  String _kind(BuildContext context, String k) => switch (k) {
    'sale' => context.l.kindSale,
    'receive' => context.l.receiving,
    'audit' => context.l.audit,
    'bonus' => context.l.kindBonus, // 2026-11-01 (М-05)
    'barcode' => context.l.kindBarcode, // 2026-11-20: штрихкод товара из накладной умной камеры
    'return' => context.t5('Возврат', 'Кайтаруу', 'Qaytarish', 'Return', 'İade'), // 2026-12-18 (аудит 18.12): возврат, сохранённый без связи
    _ => k,
  };

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final at = DateTime.tryParse(_catalogAt ?? '');
    return Scaffold(
      appBar: ScreenTitle(
        l.sync,
        subtitle: at == null
            ? null
            : l.catalogUpdated('${at.day.toString().padLeft(2, '0')}.${at.month.toString().padLeft(2, '0')} ${TimeOfDay.fromDateTime(at).format(context)}'),
      ),
      body: StreamBuilder<List<OutboxData>>(
        stream: _outbox,
        builder: (c, snap) {
          final me = OutboxMeta.ownerOf(ref.read(sessionProvider));
          // 2026-10-29 (полная изоляция аккаунтов): чужая очередь здесь не показывается (о ней — плашка), отправленное чужое — тоже
          final rows = (snap.data ?? [])
              .where((r) => r.status != OutboxMeta.dropped && OutboxMeta.belongsTo(r, me, legacyOwner: _legacyOwner))
              .take(100)
              .toList();
          if (rows.isEmpty) {
            return EmptyState(icon: Icons.cloud_done_outlined, text: l.nothingToSend); // 2026-11-13 (аудит UX мобилки, п. 5)
          }
          final list = ListView.separated(
            padding: const EdgeInsets.all(16),
            itemCount: rows.length,
            separatorBuilder: (_, _) => const SizedBox(height: 8),
            itemBuilder: (c, i) {
              final r = rows[i];
              // 2026-10-22 (мобилка, деньги, К-6): запись другого аккаунта — ждёт входа своим логином, не отправляется.
              final foreignOwner = r.status == 'sent' || OutboxMeta.belongsTo(r, me, legacyOwner: _legacyOwner) ? null : (OutboxMeta.ownerOfRow(r) ?? _legacyOwner ?? '');
              final (color, label) = switch (r.status) {
                // 2026-10-26 (живой аудит, П1/П2, С-7): цвет текста статуса — из палитры (в тёмной теме светлее, контраст AA)
                'sent' => (pal.success, l.sent),
                _ when foreignOwner != null => (pal.warn, l.otherAccount),
                'failed' => (pal.danger, l.notAccepted),
                _ => (pal.warn, l.waitsForNetwork),
              };
              return Panel(
                child: Row(
                  children: [
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            '${_kind(context, r.kind)}${r.serverNumber != null ? ' №${r.serverNumber}' : ''}',
                            style: const TextStyle(fontWeight: FontWeight.w700),
                          ),
                          Text(
                            r.summary,
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                            style: TextStyle(fontSize: 12.5, color: pal.textSoft),
                          ),
                          if (foreignOwner != null) Text(l.otherAccountHint(foreignOwner), style: TextStyle(fontSize: 12, color: color)),
                          if (r.status != 'sent' && r.lastError != null) Text(r.lastError!, style: TextStyle(fontSize: 12, color: color)),
                        ],
                      ),
                    ),
                    Column(
                      crossAxisAlignment: CrossAxisAlignment.end,
                      children: [
                        if (r.kind == 'sale') Text('${money(r.total)} ${l.som}', style: const TextStyle(fontWeight: FontWeight.w800)),
                        if (r.kind == 'return') Text('−${money(r.total)} ${l.som}', style: const TextStyle(fontWeight: FontWeight.w800)), // 2026-12-18: сумма возврата
                        Text(
                          label,
                          style: TextStyle(fontSize: 11.5, fontWeight: FontWeight.w700, color: color),
                        ),
                        if (r.status == 'failed' && foreignOwner == null)
                          TextButton(
                            onPressed: () async {
                              await ref.read(databaseProvider).retryFailed(r.id);
                              await _now();
                            },
                            child: Text(l.sendAgain),
                          ),
                        // 2026-10-22 (мобилка, деньги): не принятое сервером можно снять — не уйдёт и не держит смену.
                        if (r.status == 'failed' && foreignOwner == null)
                          TextButton(
                            style: TextButton.styleFrom(foregroundColor: pal.danger),
                            onPressed: () async {
                              final ok = await showDialog<bool>(
                                context: context,
                                builder: (c) => AlertDialog(
                                  content: Text(
                                    r.kind == 'sale'
                                        ? l.dropRowAsk
                                        : r.kind == 'return'
                                        ? context.t5(
                                            'Сервер ОТКАЗАЛ в этом возврате — он не проведён. Снять запись? Деньги покупателю уже выданы: оформите возврат на сайте или у владельца.',
                                            'Сервер бул кайтарууну четке какты — ал өткөрүлгөн жок. Жазууну алып салабызбы? Акча сатып алуучуга берилген: кайтарууну сайтта же ээсинде өткөрүңүз.',
                                            'Server bu qaytarishni RAD ETDI — u o\'tkazilmagan. Yozuv olib tashlansinmi? Pul xaridorga berilgan: qaytarishni saytda yoki egasida rasmiylashtiring.',
                                            'The server REFUSED this return — it was not processed. Remove the entry? The money was already paid out: process the return on the website or with the owner.',
                                            'Sunucu bu iadeyi REDDETTİ — işlenmedi. Kayıt kaldırılsın mı? Para müşteriye verildi: iadeyi sitede veya işletme sahibiyle işleyin.',
                                          )
                                        : l.dropRowAskStock,
                                  ),
                                  actions: [
                                    TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
                                    FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.dropRow)),
                                  ],
                                ),
                              );
                              if (ok == true) await OutboxMeta.drop(ref.read(databaseProvider), r);
                            },
                            child: Text(l.dropRow),
                          ),
                      ],
                    ),
                  ],
                ),
              );
            },
          );
          // 2026-11-01 (аудит 10 из 10, М-08): чеки старше 5 суток ещё в очереди — через 7 суток сервер их не примет без владельца
          return StreamBuilder<int>(
            stream: _stale,
            builder: (c, st) {
              final stale = st.data ?? 0;
              if (stale == 0) return list;
              return Column(
                children: [
                  Container(
                    width: double.infinity,
                    margin: const EdgeInsets.fromLTRB(16, 8, 16, 0),
                    padding: const EdgeInsets.all(12),
                    decoration: BoxDecoration(color: pal.dangerSoft, borderRadius: BorderRadius.circular(12)),
                    child: Text(l.staleSalesBanner(stale), style: TextStyle(color: pal.danger, fontWeight: FontWeight.w700, fontSize: 13)),
                  ),
                  Expanded(child: list),
                ],
              );
            },
          );
        },
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 6, 16, 12),
          child: FilledButton(
            onPressed: _busy ? null : _now,
            child: _busy ? const CircularProgressIndicator(color: T.navy) : Text(l.sendNow),
          ),
        ),
      ),
    );
  }
}
