import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show Clipboard, ClipboardData;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/mode/mode_provider.dart';
import '../../core/mode/plan_info.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/scales/scale_check.dart';
import '../../core/scales/scale_secrets.dart';
import '../../core/scales/scale_log.dart';
import '../../core/scales/scale_net_scan.dart';
import '../../core/scales/scale_sender.dart';
import '../../core/scales/scale_store.dart';
import '../../core/scales/scales_gate.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/ui.dart';
import 'scale_auto_send_runner.dart';
import 'scale_edit_screen.dart';
import 'scales_send_screen.dart';
import 'scales_texts.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): экран «Весы» — список весов (марка, IP, порт), «Найти в сети», «Проверить связь»,
// «Отправить товары». Тариф и роль — ScalesGate (как касса ПК). Сами протоколы — lib/core/scales/*; отправка — scales_send_screen.dart.
// Маршрут /scales; из режима кассы — пункт меню «Весы», с телефона — Профиль → «Весы».

final scaleStoreProvider = Provider((ref) => ScaleStore(ref.watch(databaseProvider), secrets: const SecureScaleSecrets()));

Future<List<FoundScale>> _defaultScan({void Function(int done, int total)? onProgress, ScaleCancel? cancel}) => ScaleNetScan.scan(onProgress: onProgress, cancel: cancel);

/// Сетевые операции экрана «Весы» в одном месте — тесты подменяют их заглушками (на настоящие весы ничего не уходит).
class ScaleServices {
  final ScaleSender sender;
  final ScaleChecker checker;
  final Future<List<FoundScale>> Function({void Function(int done, int total)? onProgress, ScaleCancel? cancel}) scan;
  const ScaleServices({this.sender = const ScaleSender(), this.checker = const ScaleChecker(), this.scan = _defaultScan});
}

final scaleServicesProvider = Provider((ref) => const ScaleServices());

class ScalesScreen extends ConsumerStatefulWidget {
  const ScalesScreen({super.key});
  @override
  ConsumerState<ScalesScreen> createState() => _ScalesScreenState();
}

class _ScalesScreenState extends ConsumerState<ScalesScreen> {
  List<ScaleProfile>? _profiles;
  String? _checkingId;
  final Map<String, List<String>> _checkLines = {};
  bool _scanning = false;
  int _scanDone = 0, _scanTotal = 0;
  ScaleCancel? _scanCancel;
  List<FoundScale>? _found;

  String get _owner => OutboxMeta.ownerOf(ref.read(sessionProvider));

  @override
  void initState() {
    super.initState();
    ref.read(scaleAutoSendProvider); // 2026-12-13: автоотправка (выключена по умолчанию у каждых весов) начинает работать, как только открыт экран «Весы»; полный запуск при старте — в app.dart
    unawaited(_load());
    // модули обновляются не чаще раза в 6 часов — цена и «включён ли модуль» берутся с сервера (ничего не выдумываем)
    unawaited(
      FuncModules.refreshIfStale(ref.read(apiProvider), ref.read(databaseProvider), _owner).then((_) {
        if (mounted) setState(() {});
      }),
    );
  }

  @override
  void dispose() {
    _scanCancel?.cancel();
    super.dispose();
  }

  Future<void> _load() async {
    final list = await ref.read(scaleStoreProvider).load(_owner);
    if (mounted) setState(() => _profiles = list);
  }

  Future<void> _save(List<ScaleProfile> list) async {
    await ref.read(scaleStoreProvider).save(_owner, list);
    if (mounted) setState(() => _profiles = list);
  }

  // ------------------------------------------------------------------ действия

  Future<void> _goMarketplace() async {
    await context.push('/admin/marketplace?module=${ScalesGate.moduleId}');
    if (!mounted) return;
    await FuncModules.refresh(ref.read(apiProvider), ref.read(databaseProvider), _owner);
    if (mounted) setState(() {});
  }

  /// Окно «подключите модуль»: цена ТОЛЬКО с сервера.
  Future<void> _lockedDialog(String title, String body) async {
    final price = ScalesGate.serverPrice(FuncModules.snapshot);
    final canConnect = ref.read(sessionProvider)?.isAdmin ?? false;
    final go = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
        scrollable: true,
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(body),
            const SizedBox(height: 10),
            Text(_priceLine(c, price), style: TextStyle(color: c.pal.textSoft)),
          ],
        ),
        actions: [
          TextButton(style: TextButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(c, false), child: Text(c.l.cancel)),
          if (canConnect)
            FilledButton(
              key: const Key('scalesConnect'),
              style: FilledButton.styleFrom(minimumSize: const Size(64, 48)),
              onPressed: () => Navigator.pop(c, true),
              child: Text(c.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
            ),
        ],
      ),
    );
    if (go == true && mounted) await _goMarketplace();
  }

  static String _priceLine(BuildContext c, double? price) {
    if (price == null) {
      return c.t5('Цену покажет Маркетплейс (с сервера).', 'Баасын Маркетплейс көрсөтөт (серверден).', 'Narxni Marketpleys ko‘rsatadi (serverdan).', 'The price is shown in the Marketplace (from the server).', 'Fiyatı Marketplace gösterir (sunucudan).');
    }
    final text = price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2);
    return c.t5('Цена с сервера: $text сом в месяц.', 'Серверден баасы: айына $text сом.', 'Serverdagi narx: oyiga $text so‘m.', 'Price from the server: $text som per month.', 'Sunucudaki fiyat: ayda $text som.');
  }

  String _noIpText() => context.t5('Укажите IP весов (кнопка «Изменить»).', 'Таразанын IP’син көрсөтүңүз («Өзгөртүү» баскычы).', 'Tarozi IP’sini kiriting («O‘zgartirish» tugmasi).', 'Enter the scale IP (the “Edit” button).', 'Tartının IP’sini girin («Düzenle» düğmesi).');

  Future<void> _add({ScaleProfile? preset}) async {
    final profiles = _profiles ?? const <ScaleProfile>[];
    final plan = ref.read(planInfoProvider);
    final modules = FuncModules.snapshot;
    if (!ScalesGate.canAdd(plan, modules, profiles.length)) {
      await _lockedDialog(
        context.t5('Несколько весов — модуль «Этикетки и весы»', 'Бир нече тараза — «Этикеткалар жана тараза» модулу', 'Bir nechta tarozi — «Yorliqlar va tarozi» moduli', 'Several scales — the “Labels and scales” module', 'Birden çok tartı — «Etiketler ve tartı» modülü'),
        context.t5(
          'На «Старте» одни весы работают без подключения. Вторые и следующие весы подключаются модулем «Этикетки и весы».',
          '«Старт» тарифинде бир тараза туташтырбай эле иштейт. Экинчи жана кийинки таразалар «Этикеткалар жана тараза» модулу менен туташтырылат.',
          '«Start» tarifida bitta tarozi ulanmasdan ishlaydi. Ikkinchi va keyingi tarozilar «Yorliqlar va tarozi» moduli bilan ulanadi.',
          'On “Start” one scale works without connecting. The second and further scales are connected by the “Labels and scales” module.',
          '«Start» tarifesinde tek tartı bağlamadan çalışır. İkinci ve sonraki tartılar «Etiketler ve tartı» modülüyle bağlanır.',
        ),
      );
      return;
    }
    final number = profiles.length + 1;
    final base =
        preset ??
        ScaleProfile.fresh(
          id: ScaleStore.newId(),
          name: context.t5('Весы $number', 'Тараза $number', 'Tarozi $number', 'Scale $number', 'Tartı $number'),
          brand: ScaleBrand.rongta,
        );
    final made = await Navigator.of(context).push<ScaleProfile>(MaterialPageRoute(builder: (_) => ScaleEditScreen(profile: base, isNew: true)));
    if (made == null || !mounted) return;
    await _save([...profiles, made]);
  }

  Future<void> _edit(ScaleProfile p) async {
    final made = await Navigator.of(context).push<ScaleProfile>(MaterialPageRoute(builder: (_) => ScaleEditScreen(profile: p, isNew: false)));
    if (made == null || !mounted) return;
    await _save([for (final x in _profiles!) x.id == p.id ? made : x]);
  }

  Future<void> _remove(ScaleProfile p) async {
    final ok = await confirmAsk(
      context,
      title: context.t5('Убрать «${p.name}» из списка?', '«${p.name}» тизмеден алынсынбы?', '«${p.name}» ro‘yxatdan olib tashlansinmi?', 'Remove “${p.name}” from the list?', '«${p.name}» listeden kaldırılsın mı?'),
      message: context.t5(
        'Товары на самих весах останутся как есть — с них ничего не стирается.',
        'Таразанын өзүндөгү товарлар өзгөрүүсүз калат — андан эч нерсе өчүрүлбөйт.',
        'Tarozining o‘zidagi tovarlar o‘z holicha qoladi — undan hech narsa o‘chirilmaydi.',
        'The goods on the scale itself stay as they are — nothing is erased from it.',
        'Tartının kendisindeki ürünler olduğu gibi kalır — ondan hiçbir şey silinmez.',
      ),
      ok: context.t5('Убрать', 'Алып салуу', 'Olib tashlash', 'Remove', 'Kaldır'),
    );
    if (!ok || !mounted) return;
    await _save([
      for (final x in _profiles!)
        if (x.id != p.id) x,
    ]);
  }

  Future<void> _check(ScaleProfile p) async {
    if (!p.hasAddress) {
      toast(context, _noIpText(), error: true);
      return;
    }
    setState(() {
      _checkingId = p.id;
      _checkLines.remove(p.id);
    });
    final result = await ref.read(scaleServicesProvider).checker.check(p);
    if (!mounted) return;
    final lines = scaleCheckLines(context, p, result);
    final updated = p.copyWith(checkedAt: DateTime.now().millisecondsSinceEpoch, checkOk: result.ok);
    _checkingId = null;
    _checkLines[p.id] = lines;
    await _save([for (final x in _profiles!) x.id == p.id ? updated : x]);
  }

  Future<void> _scan() async {
    final cancel = ScaleCancel();
    setState(() {
      _scanning = true;
      _scanDone = 0;
      _scanTotal = 0;
      _found = null;
      _scanCancel = cancel;
    });
    List<FoundScale> found;
    try {
      found = await ref.read(scaleServicesProvider).scan(
        cancel: cancel,
        onProgress: (d, t) {
          if (mounted) {
            setState(() {
              _scanDone = d;
              _scanTotal = t;
            });
          }
        },
      );
    } catch (_) {
      found = const [];
    }
    if (!mounted) return;
    setState(() {
      _scanning = false;
      _found = found;
      _scanCancel = null;
    });
  }

  Future<void> _addFound(FoundScale f) async {
    final profiles = _profiles ?? const <ScaleProfile>[];
    final number = profiles.length + 1;
    await _add(
      preset: ScaleProfile.fresh(
        id: ScaleStore.newId(),
        name: context.t5('Весы $number', 'Тараза $number', 'Tarozi $number', 'Scale $number', 'Tartı $number'),
        brand: f.brandGuess,
        ip: f.ip,
      ),
    );
  }

  Future<void> _openSend(ScaleProfile p, int index) async {
    final plan = ref.read(planInfoProvider);
    final modules = FuncModules.snapshot;
    if (!ScalesGate.canSendTo(plan, modules, index)) {
      await _lockedDialog(
        context.t5('Отправка на эти весы — модуль «Этикетки и весы»', 'Бул таразага жөнөтүү — «Этикеткалар жана тараза» модулу', 'Bu taroziga yuborish — «Yorliqlar va tarozi» moduli', 'Sending to this scale — the “Labels and scales” module', 'Bu tartıya gönderim — «Etiketler ve tartı» modülü'),
        context.t5(
          'На «Старте» товары отправляются на одни весы бесплатно. Для вторых и следующих весов подключите модуль; настройки весов сохранены.',
          '«Старт» тарифинде товарлар бир таразага акысыз жөнөтүлөт. Экинчи жана кийинки таразалар үчүн модулду туташтырыңыз; тараза жөндөөлөрү сакталган.',
          '«Start» tarifida tovarlar bitta taroziga bepul yuboriladi. Ikkinchi va keyingi tarozilar uchun modulni ulang; tarozi sozlamalari saqlangan.',
          'On “Start” goods are sent to one scale for free. For the second and further scales connect the module; the scale settings are kept.',
          '«Start» tarifesinde ürünler bir tartıya ücretsiz gönderilir. İkinci ve sonraki tartılar için modülü bağlayın; tartı ayarları korunur.',
        ),
      );
      return;
    }
    if (!p.hasAddress) {
      toast(context, _noIpText(), error: true);
      return;
    }
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => ScalesSendScreen(profileId: p.id)));
    if (mounted) await _load();
  }

  Future<void> _showLog() async {
    await showDialog<void>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(c.t5('Журнал обмена с весами', 'Тараза менен алмашуу журналы', 'Tarozi bilan almashuv jurnali', 'Scale exchange log', 'Tartı iletişim günlüğü'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
        content: SizedBox(
          width: double.maxFinite,
          height: 320,
          child: SingleChildScrollView(
            child: SelectableText(
              ScaleExchangeLog.lines.isEmpty ? c.t5('Пока пусто.', 'Азырынча бош.', 'Hozircha bo‘sh.', 'Empty so far.', 'Şimdilik boş.') : ScaleExchangeLog.text(),
              style: const TextStyle(fontFamily: 'monospace', fontSize: 11.5),
            ),
          ),
        ),
        actions: [
          TextButton(
            onPressed: () async {
              await Clipboard.setData(ClipboardData(text: ScaleExchangeLog.text()));
              if (c.mounted) toast(c, c.t5('Скопировано', 'Көчүрүлдү', 'Nusxalandi', 'Copied', 'Kopyalandı'));
            },
            child: Text(c.t5('Скопировать', 'Көчүрүү', 'Nusxalash', 'Copy', 'Kopyala')),
          ),
          TextButton(onPressed: () => Navigator.pop(c), child: Text(c.t5('Закрыть', 'Жабуу', 'Yopish', 'Close', 'Kapat'))),
        ],
      ),
    );
  }

  // ------------------------------------------------------------------ вид

  @override
  Widget build(BuildContext context) {
    final session = ref.watch(sessionProvider);
    final plan = ref.watch(planInfoProvider);
    final modules = FuncModules.snapshot;
    final access = ScalesGate.access(session: session, plan: plan, modules: modules);
    final title = context.t5('Весы', 'Таразалар', 'Tarozilar', 'Scales', 'Tartılar');
    return Scaffold(
      appBar: ScreenTitle(title, subtitle: context.t5('Отправка товаров на весы по сети', 'Товарларды таразага тармак аркылуу жөнөтүү', 'Tovarlarni taroziga tarmoq orqali yuborish', 'Sending goods to scales over the network', 'Ürünleri tartıya ağ üzerinden gönderme')),
      body: SafeArea(
        top: false,
        child: MaxWidthBody(
          child: switch (access) {
            ScalesAccess.noRole => _centerInfo(
              Icons.lock_outline_rounded,
              context.t5(
                'Настройка весов и отправка товаров на весы — владельцу и администратору.',
                'Таразаларды жөндөө жана товарларды жөнөтүү — ээсине жана администраторго.',
                'Tarozilarni sozlash va tovarlarni yuborish — egasi va administratorga.',
                'Setting up scales and sending goods to them is for the owner and the administrator.',
                'Tartıları ayarlamak ve ürün göndermek sahip ve yönetici içindir.',
              ),
            ),
            ScalesAccess.needsModule => _locked(),
            ScalesAccess.open => _body(plan, modules),
          },
        ),
      ),
    );
  }

  Widget _centerInfo(IconData icon, String text) => Center(
    child: Padding(
      padding: const EdgeInsets.all(28),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(icon, size: 48, color: context.pal.textSoft),
          const SizedBox(height: 12),
          Text(text, textAlign: TextAlign.center, style: TextStyle(color: context.pal.textSoft, height: 1.35)),
        ],
      ),
    ),
  );

  Widget _locked() {
    final price = ScalesGate.serverPrice(FuncModules.snapshot);
    final isAdmin = ref.watch(sessionProvider.select((s) => s?.isAdmin ?? false));
    final update = ScalesGate.needsUpdate(FuncModules.snapshot);
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        Panel(
          key: const Key('scalesLocked'),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Icon(Icons.lock_outline_rounded, color: context.pal.warn),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Text(
                      context.t5('Весы — модуль «Этикетки и весы»', 'Тараза — «Этикеткалар жана тараза» модулу', 'Tarozi — «Yorliqlar va tarozi» moduli', 'Scales — the “Labels and scales” module', 'Tartı — «Etiketler ve tartı» modülü'),
                      style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 10),
              Text(
                context.t5(
                  'На вашем тарифе отправка товаров на весы подключается отдельно. Взвешивание и чтение весовой этикетки при продаже работают бесплатно.',
                  'Тарифиңизде товарларды таразага жөнөтүү өзүнчө туташтырылат. Сатууда таразада тартуу жана салмак этикеткасын окуу акысыз иштейт.',
                  'Tarifingizda tovarlarni taroziga yuborish alohida ulanadi. Sotuvda tortish va tarozi yorlig‘ini o‘qish bepul ishlaydi.',
                  'On your plan sending goods to scales is connected separately. Weighing and reading a scale label at the sale work for free.',
                  'Tarifenizde ürünleri tartıya göndermek ayrıca bağlanır. Satışta tartım ve tartı etiketi okuma ücretsiz çalışır.',
                ),
                style: const TextStyle(height: 1.35),
              ),
              const SizedBox(height: 8),
              Text(_priceLine(context, price), style: TextStyle(color: context.pal.textSoft)),
              if (update != null) ...[
                const SizedBox(height: 8),
                Text(
                  context.t5('Обновите приложение до версии $update.', 'Колдонмону $update версиясына чейин жаңыртыңыз.', 'Ilovani $update versiyasigacha yangilang.', 'Update the app to version $update.', 'Uygulamayı $update sürümüne güncelleyin.'),
                  style: TextStyle(color: context.pal.danger),
                ),
              ],
              const SizedBox(height: 14),
              if (isAdmin)
                FilledButton(
                  key: const Key('scalesConnect'),
                  style: FilledButton.styleFrom(minimumSize: const Size(160, 48)),
                  onPressed: _goMarketplace,
                  child: Text(context.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
                ),
            ],
          ),
        ),
      ],
    );
  }

  Widget _body(PlanInfo plan, FuncModulesSnapshot? modules) {
    final profiles = _profiles;
    if (profiles == null) return const Center(child: CircularProgressIndicator());
    final startNotice = ScalesGate.isStart(plan) && !ScalesGate.multiOpen(plan, modules);
    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
      children: [
        if (startNotice)
          Padding(
            padding: const EdgeInsets.only(bottom: 10),
            child: Panel(
              key: const Key('scalesStartNotice'),
              color: context.pal.warnSoft,
              child: Text(
                '${context.t5(
                  'На «Старте» одни весы работают без подключения. Несколько весов — в модуле «Этикетки и весы».',
                  '«Старт» тарифинде бир тараза туташтырбай эле иштейт. Бир нече тараза — «Этикеткалар жана тараза» модулунда.',
                  '«Start» tarifida bitta tarozi ulanmasdan ishlaydi. Bir nechta tarozi — «Yorliqlar va tarozi» modulida.',
                  'On “Start” one scale works without connecting. Several scales are in the “Labels and scales” module.',
                  '«Start» tarifesinde tek tartı bağlamadan çalışır. Birden çok tartı «Etiketler ve tartı» modülündedir.',
                )} ${_priceLine(context, ScalesGate.serverPrice(modules))}',
                style: const TextStyle(height: 1.35),
              ),
            ),
          ),
        if (profiles.isEmpty)
          Panel(
            child: Column(
              children: [
                Icon(Icons.scale_rounded, size: 40, color: context.pal.textSoft),
                const SizedBox(height: 10),
                Text(
                  context.t5(
                    'Весов пока нет. Нажмите «Найти в сети» — программа найдёт весы (Rongta, TM-30F, CAS, Масса-К, Штрих-ПРИНТ) в той же сети (Wi-Fi или кабель LAN), или добавьте вручную по IP.',
                    'Тараза азырынча жок. «Тармактан табуу» баскычын басыңыз — программа ошол эле тармактагы (Wi-Fi же LAN кабель) таразаларды (Rongta, TM-30F, CAS, Масса-К, Штрих-ПРИНТ) табат, же IP боюнча кол менен кошуңуз.',
                    'Tarozi hozircha yo‘q. «Tarmoqdan topish» tugmasini bosing — dastur shu tarmoqdagi (Wi-Fi yoki LAN kabel) tarozilarni (Rongta, TM-30F, CAS, Massa-K, Shtrix-PRINT) topadi yoki IP bo‘yicha qo‘lda qo‘shing.',
                    'No scales yet. Press “Find in the network” — the app finds scales (Rongta, TM-30F, CAS, Massa-K, Shtrih-PRINT) on the same network (Wi-Fi or LAN cable), or add one by IP.',
                    'Henüz tartı yok. «Ağda bul» düğmesine basın — uygulama aynı ağdaki (Wi-Fi veya LAN kablosu) tartıları (Rongta, TM-30F, CAS, Massa-K, Shtrih-PRINT) bulur, ya da IP ile elle ekleyin.',
                  ),
                  textAlign: TextAlign.center,
                  style: TextStyle(color: context.pal.textSoft, height: 1.35),
                ),
              ],
            ),
          ),
        for (var i = 0; i < profiles.length; i++) ...[const SizedBox(height: 10), _profileCard(profiles[i], i, plan, modules)],
        const SizedBox(height: 14),
        Row(
          children: [
            Expanded(
              child: OutlinedButton.icon(
                key: const Key('scalesFind'),
                style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
                onPressed: _scanning ? null : _scan,
                icon: const Icon(Icons.lan_outlined),
                label: Text(context.t5('Найти в сети', 'Тармактан табуу', 'Tarmoqdan topish', 'Find in the network', 'Ağda bul'), maxLines: 1, overflow: TextOverflow.ellipsis),
              ),
            ),
            const SizedBox(width: 10),
            Expanded(
              child: FilledButton.icon(
                key: const Key('scalesAdd'),
                style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
                onPressed: () => _add(),
                icon: const Icon(Icons.add_rounded),
                label: Text(context.t5('Добавить', 'Кошуу', 'Qo‘shish', 'Add', 'Ekle'), maxLines: 1, overflow: TextOverflow.ellipsis),
              ),
            ),
          ],
        ),
        if (_scanning) ...[
          const SizedBox(height: 12),
          LinearProgressIndicator(value: _scanTotal == 0 ? null : _scanDone / _scanTotal),
          const SizedBox(height: 6),
          Row(
            children: [
              Expanded(
                child: Text(
                  context.t5('Ищем весы в сети: $_scanDone из $_scanTotal', 'Тармактан таразаларды издейбиз: $_scanTotal ичинен $_scanDone', 'Tarmoqdan tarozilarni qidiramiz: $_scanTotal dan $_scanDone', 'Searching the network: $_scanDone of $_scanTotal', 'Ağda aranıyor: $_scanDone / $_scanTotal'),
                  style: TextStyle(color: context.pal.textSoft, fontSize: 13),
                ),
              ),
              TextButton(onPressed: () => _scanCancel?.cancel(), child: Text(context.t5('Остановить', 'Токтотуу', 'To‘xtatish', 'Stop', 'Durdur'))),
            ],
          ),
        ],
        if (_found != null) _foundList(profiles),
        const SizedBox(height: 14),
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton.icon(onPressed: _showLog, icon: const Icon(Icons.article_outlined, size: 18), label: Text(context.t5('Журнал обмена', 'Алмашуу журналы', 'Almashuv jurnali', 'Exchange log', 'İletişim günlüğü'))),
        ),
      ],
    );
  }

  Widget _foundList(List<ScaleProfile> profiles) {
    final found = _found!;
    final known = {for (final p in profiles) p.ip.trim()};
    return Padding(
      padding: const EdgeInsets.only(top: 12),
      child: Panel(
        key: const Key('scalesFound'),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              found.isEmpty
                  ? context.t5(
                      'В этой сети весы не найдены. Проверьте, что это устройство и весы подключены к одному роутеру (Wi-Fi или кабель LAN), весы включены и не в меню настроек; или добавьте весы вручную по IP.',
                      'Бул тармактан тараза табылган жок. Бул түзмөк жана тараза бир роутерге (Wi-Fi же LAN кабель) туташканын, тараза күйүк жана жөндөө менюсунда эмес экенин текшериңиз; же IP боюнча кол менен кошуңуз.',
                      'Bu tarmoqda tarozi topilmadi. Bu qurilma va tarozi bitta routerga (Wi-Fi yoki LAN kabel) ulanganini, tarozi yoqilgan va sozlamalar menyusida emasligini tekshiring; yoki IP bo‘yicha qo‘lda qo‘shing.',
                      'No scales found in this network. Check that this device and the scale are connected to the same router (Wi-Fi or LAN cable), the scale is on and not in its settings menu; or add it by IP.',
                      'Bu ağda tartı bulunamadı. Bu cihazın ve tartının aynı yönlendiriciye (Wi-Fi veya LAN kablosu) bağlı olduğunu, tartının açık ve ayar menüsünde olmadığını kontrol edin; ya da IP ile ekleyin.',
                    )
                  : context.t5('Найдено устройств: ${found.length}', 'Табылган түзмөктөр: ${found.length}', 'Topilgan qurilmalar: ${found.length}', 'Devices found: ${found.length}', 'Bulunan cihaz: ${found.length}'),
              style: const TextStyle(fontWeight: FontWeight.w700),
            ),
            for (final f in found)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Row(
                  children: [
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(f.ip, style: const TextStyle(fontWeight: FontWeight.w800)),
                          Text(
                            _guessText(f),
                            style: TextStyle(color: context.pal.textSoft, fontSize: 12.5),
                          ),
                        ],
                      ),
                    ),
                    if (known.contains(f.ip))
                      Text(context.t5('уже в списке', 'тизмеде бар', 'ro‘yxatda bor', 'already listed', 'listede var'), style: TextStyle(color: context.pal.textSoft, fontSize: 12.5))
                    else
                      OutlinedButton(style: OutlinedButton.styleFrom(minimumSize: const Size(96, 44)), onPressed: () => _addFound(f), child: Text(context.t5('Добавить', 'Кошуу', 'Qo‘shish', 'Add', 'Ekle'))),
                  ],
                ),
              ),
          ],
        ),
      ),
    );
  }

  String _guessText(FoundScale f) => switch (f.guess) {
    ScaleGuess.shtrikh => context.t5('Штрих-ПРИНТ ответил на «тип устройства» (UDP ${f.brandGuess.defaultPort})', 'Штрих-ПРИНТ «түзмөк түрүнө» жооп берди (UDP ${f.brandGuess.defaultPort})', 'Shtrix-PRINT «qurilma turi»ga javob berdi (UDP ${f.brandGuess.defaultPort})', 'Shtrih-PRINT answered “device type” (UDP ${f.brandGuess.defaultPort})', 'Shtrih-PRINT «cihaz türü»ne yanıt verdi (UDP ${f.brandGuess.defaultPort})'),
    ScaleGuess.massak => context.t5('ответила как Масса-К (порт 5001)', 'Масса-К сыяктуу жооп берди (5001 порту)', 'Massa-K kabi javob berdi (5001 port)', 'answered like Massa-K (port 5001)', 'Massa-K gibi yanıt verdi (port 5001)'),
    ScaleGuess.cas => context.t5('порт 20304: похоже на CAS (не проверено на весах)', '20304 порту: CAS окшойт (таразада текшерилген эмес)', '20304 port: CAS ga o‘xshaydi (tarozida tekshirilmagan)', 'port 20304: looks like CAS (not verified on a scale)', 'port 20304: CAS’a benziyor (tartıda doğrulanmadı)'),
    ScaleGuess.rongta => context.t5('похоже на Rongta (порт 5001)', 'Rongta окшойт (5001 порту)', 'Rongta ga o‘xshaydi (5001 port)', 'looks like Rongta (port 5001)', 'Rongta’ya benziyor (port 5001)'),
    _ => context.t5('порт 4001: TM-30F или Rongta — марку выберете при добавлении', '4001 порту: TM-30F же Rongta — кошкондо маркасын тандайсыз', '4001 port: TM-30F yoki Rongta — qo‘shishda markani tanlaysiz', 'port 4001: TM-30F or Rongta — you pick the brand when adding', 'port 4001: TM-30F veya Rongta — eklerken markayı seçersiniz'),
  };

  String _autoSendLine(ScaleProfile p) {
    if (!p.autoSend) return '';
    if (p.autoSendAt == null) return context.t5('автоотправка: включена, ещё не было', 'автожөнөтүү: күйгүзүлгөн, азырынча болгон жок', 'avtoyuborish: yoqilgan, hali bo‘lmagan', 'auto-send: on, none yet', 'otomatik gönderim: açık, henüz yok');
    final t = DateTime.fromMillisecondsSinceEpoch(p.autoSendAt!);
    String two(int v) => v.toString().padLeft(2, '0');
    final when = '${two(t.day)}.${two(t.month)} ${two(t.hour)}:${two(t.minute)}';
    if (p.autoSendError.isNotEmpty) {
      return p.autoSendError == 'password'
          ? context.t5('автоотправка остановлена $when: пароль весов не подошёл — проверьте пароль и включите снова', 'автожөнөтүү $when токтотулду: таразанын сырсөзү туура келген жок — сырсөздү текшерип, кайра күйгүзүңүз', 'avtoyuborish $when to‘xtatildi: tarozi paroli mos kelmadi — parolni tekshirib, qayta yoqing', 'auto-send stopped $when: the scale password was refused — check it and turn it on again', 'otomatik gönderim $when durdu: tartı parolu reddedildi — kontrol edip yeniden açın')
          : context.t5('последняя автоотправка $when: не удалась, повтор позже', 'акыркы автожөнөтүү $when: болбоду, кийин кайра аракет', 'oxirgi avtoyuborish $when: bo‘lmadi, keyinroq qayta urinadi', 'last auto-send $when: failed, will retry later', 'son otomatik gönderim $when: başarısız, sonra yeniden denenecek');
    }
    return context.t5('последняя автоотправка: $when, товаров: ${p.autoSendCount}', 'акыркы автожөнөтүү: $when, товарлар: ${p.autoSendCount}', 'oxirgi avtoyuborish: $when, tovarlar: ${p.autoSendCount}', 'last auto-send: $when, products: ${p.autoSendCount}', 'son otomatik gönderim: $when, ürün: ${p.autoSendCount}');
  }

  Widget _profileCard(ScaleProfile p, int index, PlanInfo plan, FuncModulesSnapshot? modules) {
    final checking = _checkingId == p.id;
    final lines = _checkLines[p.id];
    final canSend = ScalesGate.canSendTo(plan, modules, index);
    String status;
    Color statusColor = context.pal.textSoft;
    if (p.checkedAt == null) {
      status = context.t5('связь ещё не проверяли', 'байланыш али текшерилген жок', 'aloqa hali tekshirilmagan', 'connection not checked yet', 'bağlantı henüz denenmedi');
    } else {
      final t = DateTime.fromMillisecondsSinceEpoch(p.checkedAt!);
      String two(int v) => v.toString().padLeft(2, '0');
      final when = '${two(t.day)}.${two(t.month)} ${two(t.hour)}:${two(t.minute)}';
      if (p.checkOk == true) {
        status = context.t5('связь есть · $when', 'байланыш бар · $when', 'aloqa bor · $when', 'connected · $when', 'bağlantı var · $when');
        statusColor = context.pal.success;
      } else {
        status = context.t5('связи нет · $when', 'байланыш жок · $when', 'aloqa yo‘q · $when', 'no connection · $when', 'bağlantı yok · $when');
        statusColor = context.pal.danger;
      }
    }
    return Panel(
      key: Key('scale_${p.id}'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Icon(Icons.scale_rounded, color: context.pal.textSoft),
              const SizedBox(width: 10),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(p.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                    Text(
                      '${scaleBrandName(context, p.brand)} · ${p.ip.isEmpty ? '—' : p.ip}:${p.port}',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(color: context.pal.textSoft, fontSize: 13),
                    ),
                  ],
                ),
              ),
              PopupMenuButton<String>(
                key: Key('scaleMenu_${p.id}'),
                tooltip: context.t5('Ещё', 'Дагы', 'Yana', 'More', 'Daha'),
                onSelected: (v) => v == 'edit' ? _edit(p) : _remove(p),
                itemBuilder: (c) => [
                  PopupMenuItem(value: 'edit', child: Text(c.t5('Изменить', 'Өзгөртүү', 'O‘zgartirish', 'Edit', 'Düzenle'))),
                  PopupMenuItem(value: 'remove', child: Text(c.t5('Убрать из списка', 'Тизмеден алып салуу', 'Ro‘yxatdan olib tashlash', 'Remove from the list', 'Listeden kaldır'))),
                ],
              ),
            ],
          ),
          const SizedBox(height: 6),
          Text(status, style: TextStyle(color: statusColor, fontSize: 13, fontWeight: FontWeight.w600)),
          Text(
            p.sent.isEmpty
                ? context.t5('на весы ещё ничего не отправлено с этого телефона', 'бул телефондон таразага али эч нерсе жөнөтүлгөн жок', 'bu telefondan taroziga hali hech narsa yuborilmagan', 'nothing sent to this scale from this phone yet', 'bu telefondan tartıya henüz bir şey gönderilmedi')
                : context.t5('принято весами с этого телефона: ${p.sent.length}', 'бул телефондон таразага кабыл алынган: ${p.sent.length}', 'bu telefondan tarozi qabul qilgan: ${p.sent.length}', 'accepted by the scale from this phone: ${p.sent.length}', 'bu telefondan tartının kabul ettiği: ${p.sent.length}'),
            style: TextStyle(color: context.pal.textSoft, fontSize: 13),
          ),
          if (p.brand.unverified && !p.verified)
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Text(
                context.t5('не проверено на настоящих весах', 'чыныгы таразада текшерилген эмес', 'haqiqiy tarozida tekshirilmagan', 'not verified on real scales', 'gerçek tartıda doğrulanmadı'),
                key: Key('scaleUnverified_${p.id}'),
                style: TextStyle(color: context.pal.warn, fontSize: 13, fontWeight: FontWeight.w600),
              ),
            ),
          if (p.autoSend) Padding(padding: const EdgeInsets.only(top: 4), child: Text(_autoSendLine(p), key: Key('scaleAuto_${p.id}'), style: TextStyle(color: p.autoSendError.isEmpty ? context.pal.textSoft : context.pal.danger, fontSize: 13))),
          if (lines != null)
            for (final l in lines) Padding(padding: const EdgeInsets.only(top: 4), child: Text(l, style: const TextStyle(fontSize: 13, height: 1.3))),
          if (!canSend)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Text(
                context.t5('Отправка на эти весы — в модуле «Этикетки и весы».', 'Бул таразага жөнөтүү — «Этикеткалар жана тараза» модулунда.', 'Bu taroziga yuborish — «Yorliqlar va tarozi» modulida.', 'Sending to this scale needs the “Labels and scales” module.', 'Bu tartıya gönderim «Etiketler ve tartı» modülündedir.'),
                style: TextStyle(color: context.pal.warn, fontSize: 13),
              ),
            ),
          const SizedBox(height: 12),
          Row(
            children: [
              Expanded(
                child: OutlinedButton(
                  key: Key('scaleCheck_${p.id}'),
                  style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
                  onPressed: checking ? null : () => _check(p),
                  child: checking
                      ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))
                      : Text(context.t5('Проверить связь', 'Байланышты текшерүү', 'Aloqani tekshirish', 'Check connection', 'Bağlantıyı dene'), maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: FilledButton(
                  key: Key('scaleSend_${p.id}'),
                  style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
                  onPressed: () => _openSend(p, index),
                  child: Text(context.t5('Отправить товары', 'Товарларды жөнөтүү', 'Tovarlarni yuborish', 'Send goods', 'Ürünleri gönder'), maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
