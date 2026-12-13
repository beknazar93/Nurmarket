import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show SystemNavigator;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/session_store.dart' show Session;
import '../../core/link/phone_link_server.dart' show PhoneLinkHostInfo, PhoneLinkWire;
import '../../core/link/phone_scanner_gate.dart';
import '../../core/link/phone_scanner_host.dart';
import '../../core/mode/mode_provider.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../home/home_screen.dart' show openShiftFlow;
import '../profile/printer_settings.dart' show PrinterSettingsScreen;
import '../marketplace/paid_tool_ui.dart';
import 'terminal_mode.dart';

/// 2026-12-13 (режим кассы, пакет А; ТЗ 4.1): оболочка режима — без нижней панели и бокового меню, сверху полоса 48 dp: компания, кассир, смена,
/// «Не отправлено N» и меню (смена, X-отчёт, внесение/изъятие, возврат, отложенные, чеки, долги, принтер, весы, настройки, выйти из режима).
/// Внутри — адрес `/sale` (экран продажи терминала) или другой экран вкладок (чеки, склад); на нём слева кнопка «К продаже».
class TerminalShell extends ConsumerStatefulWidget {
  final Widget child;
  final String location;
  const TerminalShell({super.key, required this.child, required this.location});

  @override
  ConsumerState<TerminalShell> createState() => _TerminalShellState();
}

class _TerminalShellState extends ConsumerState<TerminalShell> with WidgetsBindingObserver {
  DateTime? _lastBack;
  bool _foreground = true; // 2026-12-13: «Телефон как сканер» принимает запросы только на переднем плане

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _toSaleFromHome();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    // режим кассы закрыт (выход из режима, сужение окна, выход из аккаунта) — порт «Телефона как сканера» закрывается
    PhoneScannerHost.instance.configure(shellActive: false, foreground: _foreground, gateOpen: false);
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    final fg = state == AppLifecycleState.resumed || state == AppLifecycleState.inactive; // inactive — кратко (шторка, системное окно)
    if (fg == _foreground) return;
    _foreground = fg;
    _syncPhoneScanner();
  }

  /// 2026-12-13: условия работы «Телефона как сканера» (режим кассы на экране, передний план, тариф) и сведения для ответа hello.
  void _syncPhoneScanner() {
    final session = ref.read(sessionProvider);
    final shift = ref.read(shiftProvider);
    final company = session?.companyName ?? '';
    PhoneScannerHost.instance.configure(
      shellActive: true,
      foreground: _foreground,
      gateOpen: session != null && PhoneScannerGate.tariffOpen(ref.read(planInfoProvider), FuncModules.snapshot),
      info: PhoneLinkHostInfo(kassa: company.isEmpty ? 'NurCRM' : company, company8: PhoneLinkWire.company8(company), shiftOpen: shift.isOpen),
    );
  }

  @override
  void didUpdateWidget(TerminalShell old) {
    super.didUpdateWidget(old);
    _toSaleFromHome();
  }

  /// «Главной» в режиме кассы нет: вход ведёт на /home — сразу на продажу.
  void _toSaleFromHome() {
    if (!widget.location.startsWith('/home')) return;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) context.go('/sale');
    });
  }

  bool get _onSale => widget.location.startsWith('/sale');

  void _onBack(bool didPop, Object? result) {
    if (didPop) return;
    if (!_onSale) {
      context.go('/sale');
      return;
    }
    final now = DateTime.now();
    final last = _lastBack;
    if (last != null && now.difference(last) < const Duration(seconds: 2)) {
      SystemNavigator.pop();
      return;
    }
    _lastBack = now;
    toast(context, context.l.exitPressAgain);
  }

  /// 2026-12-13: пункт меню на адрес [route] — только если сессии он открыт ([Session.canRoute]) и режим его не прячет ([ModeProfile.hidesRoute]).
  /// [procure] — ещё и право на закупки (массовая загрузка создаёт и приходует товары).
  bool _allowed(Session? s, String route, {bool procure = false}) {
    if (s == null || !s.canRoute(route) || ref.read(modeProfileProvider).hidesRoute(route)) return false;
    return !procure || s.canProcure;
  }

  /// Весы — экран другого пакета: пункт показывается, когда маршрут `/scales` зарегистрирован.
  bool _hasScales(BuildContext context) {
    try {
      return !GoRouter.of(context).configuration.findMatch(Uri.parse('/scales')).isError;
    } catch (_) {
      return false;
    }
  }

  @override
  Widget build(BuildContext context) {
    final p = context.pal;
    final l = context.l;
    final session = ref.watch(sessionProvider);
    final shift = ref.watch(shiftProvider);
    final pending = ref.watch(pendingCountProvider).value ?? 0;
    final photos = ref.watch(terminalPhotosProvider);
    final isAdmin = session?.isAdmin ?? false;
    ref.watch(planInfoProvider);
    _syncPhoneScanner(); // идемпотентно: порт открывается/закрывается только при смене условий
    final top = MediaQuery.viewPaddingOf(context).top;
    String two(int x) => x.toString().padLeft(2, '0');
    final opened = shift.shift?.openedAt?.toLocal();
    // 2026-12-13 (T2 Mini): после запуска, пока сервер не ответил, полоса писала «Смена закрыта» и предлагала открыть вторую
    final checking = !shift.isOpen && shift.loading;
    final shiftText = shift.isOpen
        ? '${context.t5('Смена открыта', 'Смена ачык', 'Smena ochiq', 'Shift open', 'Vardiya açık')}${opened == null ? '' : ' ${context.t5('с', 'дан', 'dan', 'since', '')} ${two(opened.hour)}:${two(opened.minute)}'}'
        : checking
        ? context.t5('Проверяем смену…', 'Смена текшерилүүдө…', 'Smena tekshirilmoqda…', 'Checking shift…', 'Vardiya kontrol ediliyor…')
        : context.t5('Смена закрыта', 'Смена жабык', 'Smena yopiq', 'Shift closed', 'Vardiya kapalı');
    final unsent = pending > 0;

    final items = <(String, IconData, String)>[
      if (!checking)
        shift.isOpen
          ? ('closeShift', Icons.lock_outline_rounded, context.t5('Закрыть смену', 'Сменаны жабуу', 'Smenani yopish', 'Close shift', 'Vardiyayı kapat'))
          : ('openShift', Icons.lock_open_rounded, l.openShift),
      ('xReport', Icons.assignment_outlined, context.t5('X-отчёт', 'X-отчёт', 'X-hisobot', 'X report', 'X raporu')),
      ('cash', Icons.swap_vert_rounded, context.t5('Внесение / изъятие', 'Салуу / алуу', "Kiritish / yechish", 'Cash in / out', 'Para giriş / çıkış')),
      ('return', Icons.undo_rounded, context.t5('Возврат', 'Кайтаруу', 'Qaytarish', 'Return', 'İade')),
      ('held', Icons.pause_circle_outline_rounded, l.heldChecks),
      ('checks', Icons.receipt_long_outlined, l.tabChecks),
      ('debts', Icons.person_outline_rounded, context.t5('Долги', 'Карыздар', 'Qarzlar', 'Debts', 'Borçlar')),
      // 2026-12-13 (закупки и массовая загрузка в режиме кассы): пункты видны по правам на маршрут и режиму (в Простом режиме скрыты)
      if (_allowed(session, '/admin/purchases')) ('purchases', Icons.shopping_basket_outlined, context.t5('Закупки', 'Сатып алуулар', 'Xaridlar', 'Purchases', 'Alışlar')),
      if (_allowed(session, '/stock/import', procure: true)) ('bulkImport', Icons.upload_file_rounded, context.t5('Массовая загрузка', 'Жалпы жүктөө', 'Ommaviy yuklash', 'Bulk import', 'Toplu yükleme')),
      ('printer', Icons.print_outlined, context.t5('Принтер', 'Принтер', 'Printer', 'Printer', 'Yazıcı')),
      if (_hasScales(context)) ('scales', Icons.scale_rounded, context.t5('Весы', 'Таразы', 'Tarozi', 'Scales', 'Terazi')),
      // 2026-12-13: телефон как сканер штрихкодов (терминал принимает коды с телефонов по Wi-Fi/LAN)
      ('phoneScanner', Icons.phone_android_rounded, context.t5('Телефон как сканер', 'Телефон сканер катары', 'Telefon skaner sifatida', 'Phone as a scanner', 'Tarayıcı olarak telefon')),
      // 2026-12-13 (проверка на T2 Mini): в режиме кассы главной нет — Маркетплейс и «Управление» открываются отсюда
      if (_allowed(session, '/admin/marketplace'))
        ('marketplace', Icons.storefront_outlined, context.t5('Маркетплейс', 'Маркетплейс', 'Marketpleys', 'Marketplace', 'Marketplace')),
      if (_allowed(session, '/admin')) ('admin', Icons.dashboard_customize_outlined, context.t5('Управление', 'Башкаруу', 'Boshqaruv', 'Management', 'Yönetim')),
      ('settings', Icons.settings_outlined, l.profileTitle),
    ];

    Future<void> onMenu(String v) async {
      switch (v) {
        case 'openShift':
          await openShiftFlow(context, ref);
        case 'closeShift' || 'xReport':
          context.push('/close-shift');
        case 'cash':
          context.push('/cash');
        case 'return' || 'checks':
          context.go('/checks'); // возврат начинается с поиска чека
        case 'held':
          context.push('/held');
        case 'debts':
          context.push('/debts');
        case 'purchases':
          context.push('/admin/purchases');
        case 'bulkImport':
          openGated(context, '/stock/import'); // 2026-12-13: «Массовая загрузка» — отдельный модуль, как на кассе
        case 'printer':
          Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const PrinterSettingsScreen()));
        case 'scales':
          context.push('/scales');
        case 'phoneScanner':
          context.push('/phone-scanner');
        case 'marketplace':
          context.push('/admin/marketplace');
        case 'admin':
          context.push('/admin');
        case 'settings':
          context.push('/profile');
        case 'photos':
          await ref.read(terminalPhotosProvider.notifier).set(!photos);
        case 'exit':
          await ref.read(terminalModeProvider.notifier).set(false);
      }
    }

    return PopScope(
      canPop: false,
      onPopInvokedWithResult: _onBack,
      child: Scaffold(
        // клавиатура (системная, по касанию поля поиска) не сжимает чек и «Оплатить»: поле поиска вверху остаётся видно
        resizeToAvoidBottomInset: false,
        body: Column(
          children: [
            Container(
              key: const Key('terminalTopBar'),
              height: 48 + top,
              padding: EdgeInsets.fromLTRB(8, top, 4, 0),
              decoration: BoxDecoration(color: p.panel, border: Border(bottom: BorderSide(color: p.border))),
              child: Row(
                children: [
                  if (!_onSale)
                    TextButton.icon(
                      key: const Key('terminalToSale'),
                      style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                      onPressed: () => context.go('/sale'),
                      icon: const Icon(Icons.arrow_back_rounded),
                      label: Text(l.tabSale),
                    ),
                  Expanded(
                    child: Text(
                      [if ((session?.companyName ?? '').isNotEmpty) session!.companyName, if ((session?.userName ?? '').isNotEmpty) session!.userName].join(' · '),
                      key: const Key('terminalWho'),
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 14),
                    ),
                  ),
                  // 2026-12-13 (снимок T2 Mini): Expanded, иначе меню висело посреди полосы, а справа было пусто
                  Expanded(
                    flex: 2,
                    child: Text(shiftText, key: const Key('terminalShift'), maxLines: 1, overflow: TextOverflow.ellipsis, textAlign: TextAlign.end, style: TextStyle(fontSize: 13, color: shift.isOpen ? p.success : (checking ? p.textSoft : p.warn), fontWeight: FontWeight.w700)),
                  ),
                  const SizedBox(width: 8),
                  InkWell(
                    key: const Key('terminalUnsent'),
                    borderRadius: BorderRadius.circular(10),
                    onTap: () => context.push('/sync'),
                    child: ConstrainedBox(
                      constraints: const BoxConstraints(minHeight: 48, minWidth: 48, maxWidth: 190),
                      child: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          Icon(unsent ? Icons.cloud_upload_outlined : Icons.cloud_done_outlined, size: 20, color: unsent ? p.warn : p.success),
                          const SizedBox(width: 4),
                          Flexible(
                            child: Text(
                              unsent ? context.t5('Не отправлено: $pending', 'Жөнөтүлгөн жок: $pending', 'Yuborilmagan: $pending', 'Not sent: $pending', 'Gönderilmedi: $pending') : context.t5('Отправлено', 'Жөнөтүлдү', 'Yuborildi', 'Sent', 'Gönderildi'),
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w800, color: unsent ? p.warn : p.success),
                            ),
                          ),
                          const SizedBox(width: 4),
                        ],
                      ),
                    ),
                  ),
                  PopupMenuButton<String>(
                    key: const Key('terminalMenu'),
                    icon: const Icon(Icons.menu_rounded),
                    onSelected: onMenu,
                    itemBuilder: (c) => [
                      for (final (v, icon, title) in items)
                        PopupMenuItem(
                          value: v,
                          child: Row(children: [Icon(icon, size: 20), const SizedBox(width: 12), Flexible(child: v == 'bulkImport' ? PaidLockLabel(route: '/stock/import', child: Text(title)) : Text(title))]),
                        ),
                      const PopupMenuDivider(),
                      CheckedPopupMenuItem(value: 'photos', checked: photos, child: Text(context.t5('Фото на плитках', 'Плиткалардагы сүрөттөр', 'Plitkalarda rasmlar', 'Photos on tiles', 'Karolarda fotoğraflar'))),
                      if (isAdmin)
                        PopupMenuItem(
                          value: 'exit',
                          child: Row(children: [const Icon(Icons.logout_rounded, size: 20), const SizedBox(width: 12), Flexible(child: Text(context.t5('Выйти из режима', 'Режимден чыгуу', 'Rejimdan chiqish', 'Leave this mode', 'Moddan çık')))]),
                        ),
                    ],
                  ),
                ],
              ),
            ),
            // 2026-12-13: в режиме кассы главной нет — предупреждение о 30 днях «Старта» здесь, только на продаже и при пустом чеке
            if (_onSale && ref.watch(cartProvider.select((x) => x.lines.isEmpty))) const Padding(padding: EdgeInsets.symmetric(horizontal: 12), child: PaidGraceNotice()),
            Expanded(child: MediaQuery.removePadding(context: context, removeTop: true, child: widget.child)),
          ],
        ),
      ),
    );
  }
}

/// Одно окно «Похоже, это кассовый терминал…» — один раз на устройство (признак `mode.terminal.asked`), только если дисплей годится и режим выключен.
/// Кассир тоже может принять предложение (режим — вид рабочего места, а не права).
Future<void> maybeOfferTerminalMode(BuildContext context, WidgetRef ref) async {
  if (ref.read(terminalModeProvider)) return;
  if (!TerminalScreenRule.displayFits(terminalDisplayDp(context))) return;
  final db = ref.read(databaseProvider);
  if (await TerminalModeController.wasAsked(db) || !context.mounted) return;
  await TerminalModeController.markAsked(db); // спрашиваем один раз, что бы ни ответили
  if (!context.mounted) return;
  final yes = await showDialog<bool>(
    context: context,
    barrierDismissible: false,
    builder: (c) => AlertDialog(
      title: Text(c.t5('Режим кассы как на компьютере', 'Компьютердегидей касса режими', 'Kompyuterdagidek kassa rejimi', 'Register mode like on a computer', 'Bilgisayardaki gibi kasa modu')),
      content: Text(
        c.t5(
          'Похоже, это кассовый терминал. Включить режим кассы как на компьютере?',
          'Бул кассалык терминал окшойт. Компьютердегидей касса режимин күйгүзөбүзбү?',
          "Bu kassa terminaliga o'xshaydi. Kompyuterdagidek kassa rejimini yoqamizmi?",
          'This looks like a register terminal. Turn on the computer-style register mode?',
          'Bu bir kasa terminaline benziyor. Bilgisayardaki gibi kasa modu açılsın mı?',
        ),
      ),
      actions: [
        TextButton(key: const Key('terminalOfferNo'), style: TextButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(c, false), child: Text(c.t5('Не сейчас', 'Азыр эмес', 'Hozir emas', 'Not now', 'Şimdi değil'))),
        FilledButton(key: const Key('terminalOfferYes'), style: FilledButton.styleFrom(minimumSize: const Size(96, 48)), onPressed: () => Navigator.pop(c, true), child: Text(c.t5('Включить', 'Күйгүзүү', 'Yoqish', 'Turn on', 'Aç'))),
      ],
    ),
  );
  if (yes == true) await ref.read(terminalModeProvider.notifier).set(true);
}
