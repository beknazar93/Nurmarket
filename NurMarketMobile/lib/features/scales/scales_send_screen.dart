import 'dart:async';

import 'package:drift/drift.dart' show OrderingTerm;
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart' show ApiException;
import '../../core/mode/mode_provider.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/scales/plu_planner.dart';
import '../../core/scales/scale_auto_send.dart';
import '../../core/scales/scale_erase.dart';
import '../../core/scales/scale_label_check.dart';
import '../../core/scales/scale_log.dart';
import '../../core/scales/scale_sender.dart';
import '../../core/scales/scale_store.dart';
import '../../core/scales/scales_gate.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/ui.dart';
import 'scales_actions.dart';
import 'scales_screen.dart' show scaleServicesProvider, scaleStoreProvider;
import 'scales_texts.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): выбор товаров и отправка на весы — фильтр «Весовые / Штучные / Все», «Не на весах»,
// «Добавить все», проверка перед отправкой, прогресс и результат ПО КАЖДОМУ товару. «Принят весами» — только по подтверждению весов; при обрыве
// остальные остаются «не отправлены», «Повторить» шлёт только их (повтор безопасен). Ничего на весах не стирается.

enum _Kind { weighed, piece, all }

class ScalesSendScreen extends ConsumerStatefulWidget {
  final String profileId;
  const ScalesSendScreen({super.key, required this.profileId});
  @override
  ConsumerState<ScalesSendScreen> createState() => _ScalesSendScreenState();
}

class _ScalesSendScreenState extends ConsumerState<ScalesSendScreen> {
  ScaleProfile? _profile;
  int _index = 0;
  List<ScaleProduct> _products = const [];
  Map<String, ScaleProduct> _byId = const {};
  Set<int> _usedPlu = {};
  bool _loaded = false;

  _Kind _kind = _Kind.weighed;
  bool _onlyNotOnScale = false;
  final _search = TextEditingController();
  List<ScaleProduct> _visible = const [];
  final Set<String> _selected = {};
  List<ScalePreflightIssue> _issues = const [];
  bool _showIssues = false;

  bool _running = false;
  int _done = 0, _total = 0;
  ScaleCancel? _cancel;
  Map<String, ScaleItemResult> _results = {};
  ScaleSendReport? _report;

  String get _owner => OutboxMeta.ownerOf(ref.read(sessionProvider));

  @override
  void initState() {
    super.initState();
    ScaleSendLock.acquire(); // пока экран открыт, автоотправка не мешает (как окно «Весы» кассы ПК)
    unawaited(_load());
  }

  @override
  void dispose() {
    ScaleSendLock.release();
    _cancel?.cancel();
    _search.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final db = ref.read(databaseProvider);
    final profiles = await ref.read(scaleStoreProvider).load(_owner);
    final i = profiles.indexWhere((p) => p.id == widget.profileId);
    final rows = await (db.select(db.products)
          ..where((p) => p.isService.equals(false))
          ..orderBy([(p) => OrderingTerm.asc(p.name)]))
        .get();
    final list = [
      for (final r in rows)
        ScaleProduct(id: r.id, name: r.name, price: r.price, weighed: r.isWeight, plu: int.tryParse((r.plu ?? '').trim())),
    ];
    if (!mounted) return;
    setState(() {
      _profile = i < 0 ? null : profiles[i];
      _index = i < 0 ? 0 : i;
      _products = list;
      _byId = {for (final p in list) p.id: p};
      _usedPlu = {
        for (final p in list)
          if (p.plu != null && p.plu! > 0) p.plu!,
      };
      _loaded = true;
      _applyFilter();
    });
  }

  // ------------------------------------------------------------------ фильтр и выбор

  bool _onScale(ScaleProduct p) {
    final sent = _profile?.sent[p.id];
    if (sent == null || p.plu == null) return false;
    return sent.sig == ScalePluPlanner.signature(p, p.plu!, _profile!.pricePoint);
  }

  void _applyFilter() {
    final q = _search.text.trim().toLowerCase();
    _visible = [
      for (final p in _products)
        if ((_kind == _Kind.all || (_kind == _Kind.weighed ? p.weighed : !p.weighed)) &&
            (!_onlyNotOnScale || !_onScale(p)) &&
            (q.isEmpty || p.name.toLowerCase().contains(q) || (p.plu != null && '${p.plu}' == q)))
          p,
    ];
  }

  void _recheck() {
    final selected = [
      for (final p in _products)
        if (_selected.contains(p.id)) p,
    ];
    final profile = _profile;
    _issues = profile == null ? const [] : ScaleSender.issuesFor(profile, selected);
  }

  void _toggle(String id) {
    setState(() {
      if (!_selected.remove(id)) _selected.add(id);
      _recheck();
    });
  }

  void _selectAll() => setState(() {
    _selected.addAll(_visible.map((p) => p.id));
    _recheck();
  });

  void _clearAll() => setState(() {
    _selected.clear();
    _recheck();
  });

  // ------------------------------------------------------------------ PLU

  /// «Присвоить PLU»: товарам без PLU — наименьшие свободные номера (как сайт и касса ПК); номер записывается в карточку товара на сервере.
  Future<void> _assignPlu() async {
    final ids = [
      for (final i in _issues)
        if (i.kind == ScalePreflightKind.noPlu && i.productId != null) i.productId!,
    ];
    if (ids.isEmpty) return;
    final ok = await confirmAsk(
      context,
      title: context.t5('Присвоить PLU: ${ids.length}', 'PLU берүү: ${ids.length}', 'PLU berish: ${ids.length}', 'Assign PLU: ${ids.length}', 'PLU ata: ${ids.length}'),
      message: context.t5(
        'Товарам без PLU запишется свободный номер в карточку товара на сервере (как на сайте). Он станет номером ячейки на весах и кодом в штрихкоде этикетки.',
        'PLU жок товарларга сервердеги товар карточкасына бош номер жазылат (сайттагыдай). Ал таразадагы уячанын номери жана этикетканын штрих-кодундагы код болот.',
        'PLU yo‘q tovarlarga serverdagi tovar kartochkasiga bo‘sh raqam yoziladi (saytdagidek). U tarozidagi katak raqami va yorliq shtrix-kodidagi kod bo‘ladi.',
        'Products without a PLU get a free number written into the product card on the server (like on the website). It becomes the scale slot number and the code in the label barcode.',
        'PLU’su olmayan ürünlerin sunucudaki ürün kartına boş bir numara yazılır (site gibi). Tartıdaki hücre numarası ve etiket barkodundaki kod olur.',
      ),
      ok: context.t5('Присвоить', 'Берүү', 'Berish', 'Assign', 'Ata'),
      danger: false,
    );
    if (!ok || !mounted) return;
    final api = ref.read(apiProvider);
    final db = ref.read(databaseProvider);
    final used = {..._usedPlu};
    var assigned = 0;
    var failed = 0;
    for (final id in ids) {
      var done = false;
      for (var attempt = 0; attempt < 20 && !done; attempt++) {
        final next = ScalePluPlanner.assignMissing([id], used).values.firstOrNull;
        if (next == null) break;
        try {
          await api.patch('api/main/products/$id/', body: {'plu': next});
          await db.setProductPlu(id, '$next');
          used.add(next);
          final p = _byId[id];
          if (p != null) {
            final updated = ScaleProduct(id: p.id, name: p.name, price: p.price, weighed: p.weighed, plu: next);
            _products = [for (final x in _products) x.id == id ? updated : x];
            _byId = {..._byId, id: updated};
          }
          ScaleExchangeLog.add('сервер', 0, '--', 'PLU $next записан товару «${_byId[id]?.name}»');
          assigned++;
          done = true;
        } on ApiException catch (e) {
          // номер занят товаром, которого нет на телефоне (удалён/скрыт), — следующий; другая ошибка — стоп
          if (e.message.toLowerCase().contains('plu')) {
            used.add(next);
          } else {
            break;
          }
        } catch (_) {
          break;
        }
      }
      if (!done) failed++;
    }
    if (!mounted) return;
    setState(() {
      _usedPlu = used;
      _applyFilter();
      _recheck();
    });
    toast(
      context,
      failed == 0
          ? context.t5('PLU присвоен: $assigned', 'PLU берилди: $assigned', 'PLU berildi: $assigned', 'PLU assigned: $assigned', 'PLU atandı: $assigned')
          : context.t5('PLU присвоен: $assigned, не удалось: $failed', 'PLU берилди: $assigned, болгон жок: $failed', 'PLU berildi: $assigned, bo‘lmadi: $failed', 'PLU assigned: $assigned, failed: $failed', 'PLU atandı: $assigned, olmadı: $failed'),
      error: failed > 0,
    );
  }

  // ------------------------------------------------------------------ отправка

  /// Записи «что на весах» сохраняются по очереди: частые сохранения по ходу отправки не затирают друг друга (читаем-меняем-пишем).
  Future<void> _saveChain = Future<void>.value();

  Future<void> _saveSent(Map<String, ScaleSentPlu> add) {
    final next = _saveChain.then((_) => _saveSentNow(add));
    _saveChain = next.catchError((Object _) {});
    return next;
  }

  Future<void> _saveSentNow(Map<String, ScaleSentPlu> add) async {
    if (add.isEmpty) return;
    final store = ref.read(scaleStoreProvider);
    final profiles = await store.load(_owner);
    final i = profiles.indexWhere((p) => p.id == widget.profileId);
    if (i < 0) return;
    // записали товар в ячейку — она больше не «старая»
    final updated = profiles[i].copyWith(sent: {...profiles[i].sent, ...add}, staleSlots: ScaleErase.forget(profiles[i].staleSlots, add.values.map((e) => e.plu)));
    profiles[i] = updated;
    await store.save(_owner, profiles);
    if (mounted) setState(() => _profile = updated);
  }

  Future<void> _send({List<ScaleProduct>? subset}) async {
    final profile = _profile;
    if (profile == null || _running) return;
    final list = subset ?? [for (final p in _products) if (_selected.contains(p.id)) p];
    if (list.isEmpty) {
      toast(context, context.t5('Отметьте товары для отправки.', 'Жөнөтө турган товарларды белгилеңиз.', 'Yuboriladigan tovarlarni belgilang.', 'Tick the goods to send.', 'Gönderilecek ürünleri işaretleyin.'), error: true);
      return;
    }
    if (!await _confirmUnverified(profile, list.length)) return;
    if (!mounted) return;
    final before = profile.sent; // что было записано до этой отправки — по нему видно, у кого сменился PLU
    final cancel = ScaleCancel();
    final pending = <String, ScaleSentPlu>{};
    setState(() {
      _running = true;
      _cancel = cancel;
      _done = 0;
      _total = list.length;
      _report = null;
      _results = {for (final p in list) p.id: const ScaleItemResult(ScaleItemState.waiting)};
    });
    ScaleSendReport? report;
    try {
      report = await ref.read(scaleServicesProvider).sender.send(
        profile,
        list,
        cancel: cancel,
        onConfirmed: (id, sent) {
          pending[id] = sent;
          // сохраняем по ходу: если приложение закроют, принятое весами не потеряется
          if (pending.length >= 10) {
            final chunk = Map<String, ScaleSentPlu>.of(pending);
            pending.clear();
            unawaited(_saveSent(chunk));
          }
        },
        onProgress: (done, total, items) {
          if (!mounted) return;
          setState(() {
            _done = done;
            _total = total;
            _results = Map.of(items);
          });
        },
      );
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
    }
    if (pending.isNotEmpty) await _saveSent(Map.of(pending));
    if (report != null) {
      await _saveSent(report.confirmed);
      await _rememberStale(report, before);
    }
    if (!mounted) return;
    setState(() {
      _running = false;
      _cancel = null;
      if (report != null) {
        _report = report;
        _results = Map.of(report.items);
        _done = report.okCount;
      }
      _applyFilter();
    });
  }

  /// 2026-12-13: марки, не проверенные на настоящих весах (CAS всегда, Масса-К пока не отмечено «проверено» и не стоит «не спрашивать»), — перед отправкой отдельное подтверждение,
  /// как в кассе ПК: «Протокол в кассе пока НЕ ПРОВЕРЕН на живых весах».
  Future<bool> _confirmUnverified(ScaleProfile profile, int count) async {
    final ask = profile.brand == ScaleBrand.cas || (profile.brand == ScaleBrand.massak && !(profile.verified && profile.skipConfirm));
    if (!ask) return true;
    final name = scaleBrandName(context, profile.brand);
    return confirmAsk(
      context,
      title: context.t5('Отправка на весы $name', '$name таразасына жөнөтүү', '$name taroziga yuborish', 'Sending to the $name scale', '$name tartısına gönderim'),
      message: context.t5(
        'Протокол $name на настоящих весах пока НЕ ПРОВЕРЕН. Телефон запишет $count товар(ов) карточками на ${profile.ip}:${profile.port} (память весов не стирается). После отправки посмотрите товар на весах (название, цена), напечатайте пробную этикетку и считайте её на кассе.',
        '$name протоколу чыныгы таразада АЗЫРЫНЧА ТЕКШЕРИЛГЕН ЭМЕС. Телефон ${profile.ip}:${profile.port} дарегине $count товарды карточкалар менен жазат (тараза эс тутуму өчүрүлбөйт). Жөнөткөндөн кийин товарды таразада караңыз (аталышы, баасы), сынак этикетка басып, кассада окуңуз.',
        '$name protokoli haqiqiy tarozida HALI TEKSHIRILMAGAN. Telefon $count ta tovarni kartochkalar sifatida ${profile.ip}:${profile.port} manziliga yozadi (tarozi xotirasi o‘chirilmaydi). Yuborgandan keyin tovarni tarozida ko‘ring (nomi, narxi), sinov yorlig‘ini chop etib, kassada o‘qing.',
        'The $name protocol is NOT YET VERIFIED on real scales. The phone will write $count product(s) as cards to ${profile.ip}:${profile.port} (the scale memory is not erased). After sending, look at the product on the scale (name, price), print a trial label and scan it at the till.',
        '$name protokolü gerçek tartılarda HENÜZ DOĞRULANMADI. Telefon $count ürünü kartlar olarak ${profile.ip}:${profile.port} adresine yazacak (tartı belleği silinmez). Gönderdikten sonra ürüne tartıda bakın (ad, fiyat), deneme etiketi basıp kasada okutun.',
      ),
      ok: context.t5('Отправить', 'Жөнөтүү', 'Yuborish', 'Send', 'Gönder'),
      danger: false,
    );
  }

  /// Старые ячейки переехавших товаров запоминаются (Rongta, Штрих-ПРИНТ): стереть их можно отдельным действием после подтверждения; сами по себе они не стираются.
  Future<void> _rememberStale(ScaleSendReport report, Map<String, ScaleSentPlu> before) async {
    final profile = _profile;
    if (profile == null || !ScaleErase.canErase(profile.brand) || report.moves.isEmpty) return;
    final store = ref.read(scaleStoreProvider);
    final profiles = await store.load(_owner);
    final i = profiles.indexWhere((p) => p.id == widget.profileId);
    if (i < 0) return;
    final updated = profiles[i].copyWith(staleSlots: ScaleErase.rememberStale(profiles[i].staleSlots, report.moves, before));
    profiles[i] = updated;
    await store.save(_owner, profiles);
    if (mounted) setState(() => _profile = updated);
  }

  Future<ScaleProfile?> _loadProfile() async {
    final profiles = await ref.read(scaleStoreProvider).load(_owner);
    final i = profiles.indexWhere((p) => p.id == widget.profileId);
    return i < 0 ? null : profiles[i];
  }

  Future<void> _saveProfile(ScaleProfile updated) async {
    final store = ref.read(scaleStoreProvider);
    final profiles = await store.load(_owner);
    await store.save(_owner, [for (final p in profiles) p.id == updated.id ? updated : p]);
  }

  Future<void> _openErase() async {
    // ячейки, где сейчас лежит товар каталога, не стираем никогда
    final protectedSlots = {for (final p in _products) if (p.plu != null && p.plu! > 0) p.plu!};
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => ScaleEraseScreen(load: _loadProfile, save: _saveProfile, protectedSlots: protectedSlots)));
    final p = await _loadProfile();
    if (mounted) setState(() => _profile = p ?? _profile);
  }

  Future<void> _openHotkeys() async {
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => ScaleHotkeysScreen(load: _loadProfile, save: _saveProfile)));
    final p = await _loadProfile();
    if (mounted) setState(() => _profile = p ?? _profile);
  }

  List<ScaleProduct> get _retryList => [
    for (final p in _products)
      if (_results[p.id]?.needsResend ?? false) p,
  ];

  // ------------------------------------------------------------------ вид

  String _resultSummary(ScaleSendReport r) {
    final total = r.items.length;
    final parts = <String>[
      context.t5(
        'Принято весами: ${r.okCount} из $total',
        'Тараза кабыл алды: $total ичинен ${r.okCount}',
        'Tarozi qabul qildi: $total dan ${r.okCount}',
        'Accepted by the scale: ${r.okCount} of $total',
        'Tartının kabul ettiği: ${r.okCount} / $total',
      ),
    ];
    if (r.failedCount > 0) parts.add(context.t5('не принято: ${r.failedCount}', 'кабыл алынбады: ${r.failedCount}', 'qabul qilinmadi: ${r.failedCount}', 'not accepted: ${r.failedCount}', 'kabul edilmedi: ${r.failedCount}'));
    if (r.waitingCount > 0) parts.add(context.t5('не дошли: ${r.waitingCount}', 'жеткен жок: ${r.waitingCount}', 'yetib bormadi: ${r.waitingCount}', 'not reached: ${r.waitingCount}', 'ulaşmadı: ${r.waitingCount}'));
    if (r.skippedCount > 0) parts.add(context.t5('не отправлены (ошибка данных): ${r.skippedCount}', 'жөнөтүлгөн жок (маалымат катасы): ${r.skippedCount}', 'yuborilmadi (ma’lumot xatosi): ${r.skippedCount}', 'not sent (data error): ${r.skippedCount}', 'gönderilmedi (veri hatası): ${r.skippedCount}'));
    var text = parts.join(' · ');
    if (r.stopReason != ScaleItemReason.none && !r.allOk) text += '. ${scaleReasonText(context, r.stopReason)}';
    if (r.moves.isNotEmpty) {
      text +=
          '. ${context.t5(
            'У ${r.moves.length} товаров сменился PLU: в старых ячейках весов остались прежние товары — касса ничего не стирает.',
            '${r.moves.length} товардун PLU өзгөрдү: таразанын эски уячаларында мурунку товарлар калды — касса эч нерсе өчүрбөйт.',
            '${r.moves.length} ta tovarning PLU o‘zgardi: tarozining eski kataklarida oldingi tovarlar qoldi — kassa hech narsa o‘chirmaydi.',
            'PLU changed for ${r.moves.length} goods: the old scale slots still hold the previous goods — nothing is erased.',
            '${r.moves.length} ürünün PLU’su değişti: tartının eski hücrelerinde önceki ürünler kaldı — hiçbir şey silinmez.',
          )}';
    }
    return text;
  }

  @override
  Widget build(BuildContext context) {
    final profile = _profile;
    final title = profile?.name ?? context.t5('Весы', 'Тараза', 'Tarozi', 'Scale', 'Tartı');
    final ready = _loaded && profile != null;
    final plan = ref.watch(planInfoProvider);
    final canSend = ScalesGate.canSendTo(plan, FuncModules.snapshot, _index);
    return Scaffold(
      appBar: ScreenTitle(
        context.t5('Отправка на весы', 'Таразага жөнөтүү', 'Taroziga yuborish', 'Send to the scale', 'Tartıya gönder'),
        subtitle: title,
        actions: [
          if (ready && (ScaleErase.canErase(profile.brand) || profile.brand == ScaleBrand.shtrikh))
            PopupMenuButton<String>(
              key: const Key('scalesMore'),
              enabled: !_running,
              tooltip: context.t5('Ещё', 'Дагы', 'Yana', 'More', 'Daha'),
              onSelected: (v) => v == 'keys' ? _openHotkeys() : _openErase(),
              itemBuilder: (c) => [
                if (profile.brand == ScaleBrand.shtrikh) PopupMenuItem(value: 'keys', child: Text(c.t5('Клавиши весов…', 'Тараза баскычтары…', 'Tarozi tugmalari…', 'Scale keys…', 'Tartı tuşları…'))),
                if (ScaleErase.canErase(profile.brand)) PopupMenuItem(value: 'erase', child: Text(c.t5('Старые ячейки…', 'Эски уячалар…', 'Eski kataklar…', 'Old slots…', 'Eski hücreler…'))),
              ],
            ),
        ],
      ),
      // 2026-12-13: нижняя панель — настоящий `bottomNavigationBar`, чтобы плашки (SnackBar) вставали НАД ней и не закрывали «Отправить»
      bottomNavigationBar: ready ? MaxWidthBody(maxWidth: 900, shrinkHeight: true, child: _bottom(profile, canSend)) : null,
      body: SafeArea(
        top: false,
        bottom: false,
        child: !_loaded
            ? const Center(child: CircularProgressIndicator())
            : profile == null
            ? EmptyState(icon: Icons.scale_rounded, text: context.t5('Эти весы удалены из списка.', 'Бул тараза тизмеден алынды.', 'Bu tarozi ro‘yxatdan olib tashlangan.', 'This scale was removed from the list.', 'Bu tartı listeden kaldırıldı.'))
            : MaxWidthBody(maxWidth: 900, child: _content(profile, canSend)),
      ),
    );
  }

  Widget _content(ScaleProfile profile, bool canSend) {
    final labelProblem = profile.brand == ScaleBrand.rongta && profile.barcodeType == 7 ? ScaleLabelCheck.problem(department: profile.barcodePrefix, plu: 1) : null;
    // 2026-12-13: шапка (поиск, фильтры, счётчик) и список — одна прокрутка: на низком экране (альбомный телефон 360 dp) нижняя панель не вытесняет список
    return CustomScrollView(
      slivers: [
        SliverToBoxAdapter(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              if (!canSend)
                _banner(
                  context.t5(
                    'Отправка на эти весы — в модуле «Этикетки и весы» (на «Старте» бесплатны одни весы).',
                    'Бул таразага жөнөтүү — «Этикеткалар жана тараза» модулунда («Старт» тарифинде бир тараза акысыз).',
                    'Bu taroziga yuborish — «Yorliqlar va tarozi» modulida («Start» tarifida bitta tarozi bepul).',
                    'Sending to this scale is in the “Labels and scales” module (on “Start” one scale is free).',
                    'Bu tartıya gönderim «Etiketler ve tartı» modülündedir («Start» tarifesinde bir tartı ücretsiz).',
                  ),
                  error: true,
                ),
              if (labelProblem != null) _banner(_labelProblemText(labelProblem, profile.barcodePrefix)),
              if (profile.brand.unverified && !profile.verified) _banner(scaleVerifyNote(context, profile.brand)),
              if (!profile.networkModel) _banner(scaleReasonText(context, ScaleItemReason.modelNoNetwork), error: true),
              if (profile.brand == ScaleBrand.massak && _selected.any((id) => _byId[id]?.weighed == false)) _banner(scaleReasonText(context, ScaleItemReason.pieceNotSupported)),
              if (ScaleErase.canErase(profile.brand) && profile.staleSlots.isNotEmpty)
                InkWell(
                  key: const Key('scalesStaleBanner'),
                  onTap: _running ? null : _openErase,
                  child: _banner(
                    context.t5(
                      'На весах остались старые ячейки: ${profile.staleSlots.length} (у товаров сменился PLU). Сами они не стираются — нажмите, чтобы посмотреть список и стереть.',
                      'Таразада эски уячалар калды: ${profile.staleSlots.length} (товарлардын PLU өзгөргөн). Алар өзү өчпөйт — тизмени көрүп тазалоо үчүн басыңыз.',
                      'Tarozida eski kataklar qoldi: ${profile.staleSlots.length} (tovarlarning PLU o‘zgargan). Ular o‘zi o‘chmaydi — ro‘yxatni ko‘rish va tozalash uchun bosing.',
                      'Old slots are left on the scale: ${profile.staleSlots.length} (the products changed PLU). They are not erased by themselves — tap to see the list and clear them.',
                      'Tartıda eski hücreler kaldı: ${profile.staleSlots.length} (ürünlerin PLU’su değişti). Kendiliğinden silinmezler — listeyi görmek ve temizlemek için dokunun.',
                    ),
                  ),
                ),
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 0),
                child: TextField(
                  key: const Key('scalesSearch'),
                  controller: _search,
                  decoration: InputDecoration(
                    prefixIcon: const Icon(Icons.search_rounded),
                    hintText: context.t5('Название или PLU', 'Аталышы же PLU', 'Nomi yoki PLU', 'Name or PLU', 'Ad veya PLU'),
                    isDense: true,
                  ),
                  onChanged: (_) => setState(_applyFilter),
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
                child: Wrap(
                  spacing: 8,
                  runSpacing: 4,
                  children: [
                    for (final k in _Kind.values)
                      ChoiceChip(
                        key: Key('scalesKind_${k.name}'),
                        selected: _kind == k,
                        label: Text(switch (k) {
                          _Kind.weighed => context.t5('Весовые', 'Салмактуу', 'Vaznli', 'Weighed', 'Tartılı'),
                          _Kind.piece => context.t5('Штучные', 'Даана', 'Donalik', 'Piece', 'Adetli'),
                          _Kind.all => context.t5('Все', 'Баары', 'Hammasi', 'All', 'Tümü'),
                        }),
                        onSelected: (_) => setState(() {
                          _kind = k;
                          _applyFilter();
                        }),
                      ),
                    FilterChip(
                      key: const Key('scalesNotOn'),
                      selected: _onlyNotOnScale,
                      label: Text(context.t5('Не на весах', 'Таразада эмес', 'Tarozida emas', 'Not on the scale', 'Tartıda değil')),
                      onSelected: (v) => setState(() {
                        _onlyNotOnScale = v;
                        _applyFilter();
                      }),
                    ),
                  ],
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 6, 8, 0),
                child: Wrap(
                  crossAxisAlignment: WrapCrossAlignment.center,
                  spacing: 4,
                  children: [
                    Padding(
                      padding: const EdgeInsets.only(right: 8),
                      child: Text(
                        context.t5('Показано ${_visible.length} · отмечено ${_selected.length}', 'Көрсөтүлдү ${_visible.length} · белгиленди ${_selected.length}', 'Ko‘rsatildi ${_visible.length} · belgilandi ${_selected.length}', 'Shown ${_visible.length} · ticked ${_selected.length}', 'Gösterilen ${_visible.length} · işaretli ${_selected.length}'),
                        style: TextStyle(color: context.pal.textSoft, fontSize: 13),
                      ),
                    ),
                    TextButton(key: const Key('scalesAddAll'), onPressed: _running ? null : _selectAll, child: Text(context.t5('Добавить все', 'Баарын кошуу', 'Hammasini qo‘shish', 'Add all', 'Hepsini ekle'))),
                    TextButton(onPressed: _running || _selected.isEmpty ? null : _clearAll, child: Text(context.t5('Снять', 'Алып салуу', 'Bekor qilish', 'Clear', 'Temizle'))),
                  ],
                ),
              ),
            ],
          ),
        ),
        if (_visible.isEmpty)
          SliverFillRemaining(
            hasScrollBody: false,
            child: EmptyState(
              icon: Icons.inventory_2_outlined,
              text: _products.isEmpty
                  ? context.t5('Товаров на телефоне нет — откройте «Товары» и дождитесь загрузки каталога.', 'Телефондо товар жок — «Товарлар» бөлүмүн ачып, каталог жүктөлгөнчө күтүңүз.', 'Telefonda tovar yo‘q — «Tovarlar» bo‘limini ochib, katalog yuklanishini kuting.', 'There are no goods on the phone — open “Goods” and wait for the catalog to load.', 'Telefonda ürün yok — «Ürünler»i açıp kataloğun yüklenmesini bekleyin.')
                  : context.t5('Ничего не найдено. Измените фильтр или поиск.', 'Эч нерсе табылган жок. Чыпканы же издөөнү өзгөртүңүз.', 'Hech narsa topilmadi. Filtr yoki qidiruvni o‘zgartiring.', 'Nothing found. Change the filter or the search.', 'Bir şey bulunamadı. Filtreyi veya aramayı değiştirin.'),
            ),
          )
        else
          SliverList.builder(key: const Key('scalesProducts'), itemCount: _visible.length, itemBuilder: (c, i) => _row(_visible[i], profile)),
      ],
    );
  }

  String _labelProblemText(String code, int prefix) => switch (code) {
    'amount' => context.t5(
      'Префикс $prefix в компании читается как СУММА — этикетки с весов (тип 07, вес) продажа прочтёт неверно. Смените префикс весов или правила этикеток компании.',
      'Префикс $prefix компанияда СУММА катары окулат — таразанын этикеткаларын (07 түрү, салмак) сатуу туура эмес окуйт. Тараза префиксин же компаниянын этикетка эрежелерин өзгөртүңүз.',
      '$prefix prefiksi kompaniyada SUMMA sifatida o‘qiladi — tarozi yorliqlarini (07 tur, vazn) sotuv noto‘g‘ri o‘qiydi. Tarozi prefiksini yoki kompaniya yorliq qoidalarini o‘zgartiring.',
      'Prefix $prefix is read as AMOUNT in the company — the sale will read the scale labels (type 07, weight) wrongly. Change the scale prefix or the company label rules.',
      '$prefix öneki şirkette TUTAR olarak okunuyor — satış tartı etiketlerini (tür 07, ağırlık) yanlış okur. Tartı önekini veya şirket etiket kurallarını değiştirin.',
    ),
    'layout' => context.t5(
      'Раскладка этикеток компании — 6-значный код, а тип 07 печатает код из 5 цифр (PLU). Проверьте «раскладку этикеток» в настройках компании.',
      'Компаниянын этикетка жайгашуусу — 6 сандуу код, ал эми 07 түрү 5 сандуу кодду (PLU) басат. Компания жөндөөлөрүндөгү «этикетка жайгашуусун» текшериңиз.',
      'Kompaniya yorliq joylashuvi — 6 xonali kod, 07 tur esa 5 xonali kodni (PLU) chop etadi. Kompaniya sozlamalarida «yorliq joylashuvi»ni tekshiring.',
      'The company label layout is a 6-digit code, while type 07 prints a 5-digit code (PLU). Check the “label layout” in the company settings.',
      'Şirket etiket düzeni 6 haneli kod, tür 07 ise 5 haneli kod (PLU) basar. Şirket ayarlarında «etiket düzeni»ni kontrol edin.',
    ),
    _ => context.t5('Продажа может не прочитать этикетки этих весов — проверьте правила весовых этикеток компании.', 'Сатуу бул таразанын этикеткаларын окубай калышы мүмкүн — компаниянын салмак этикеткасынын эрежелерин текшериңиз.', 'Sotuv bu tarozi yorliqlarini o‘qimasligi mumkin — kompaniyaning vazn yorliqlari qoidalarini tekshiring.', 'The sale may not read the labels of this scale — check the company scale label rules.', 'Satış bu tartının etiketlerini okumayabilir — şirketin tartı etiketi kurallarını kontrol edin.'),
  };

  Widget _banner(String text, {bool error = false}) => Padding(
    padding: const EdgeInsets.fromLTRB(16, 4, 16, 4),
    child: Panel(color: error ? context.pal.dangerSoft : context.pal.warnSoft, padding: const EdgeInsets.all(10), child: Text(text, style: const TextStyle(fontSize: 13, height: 1.3))),
  );

  Widget _row(ScaleProduct p, ScaleProfile profile) {
    final checked = _selected.contains(p.id);
    final result = _results[p.id];
    String? status;
    Color? statusColor;
    if (result != null && !(result.state == ScaleItemState.waiting && !_running && result.reason == ScaleItemReason.none)) {
      final reason = scaleReasonText(context, result.reason, result.detail);
      status = result.state == ScaleItemState.ok ? scaleStateText(context, result.state) : '${scaleStateText(context, result.state)}${reason.isEmpty ? '' : ': $reason'}';
      statusColor = switch (result.state) {
        ScaleItemState.ok => context.pal.success,
        ScaleItemState.failed || ScaleItemState.skipped => context.pal.danger,
        ScaleItemState.partial => context.pal.warn,
        _ => context.pal.textSoft,
      };
    } else if (_onScale(p)) {
      status = context.t5('на весах', 'таразада', 'tarozida', 'on the scale', 'tartıda');
      statusColor = context.pal.success;
    } else if (profile.sent.containsKey(p.id)) {
      status = context.t5('изменён после отправки', 'жөнөтүлгөндөн кийин өзгөргөн', 'yuborilgandan keyin o‘zgargan', 'changed since sending', 'gönderimden sonra değişti');
      statusColor = context.pal.warn;
    }
    return InkWell(
      onTap: _running ? null : () => _toggle(p.id),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(8, 4, 16, 4),
        child: Row(
          children: [
            Checkbox(key: Key('scaleCheck_${p.id}'), value: checked, onChanged: _running ? null : (_) => _toggle(p.id)),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600)),
                  Text(
                    '${p.weighed ? context.t5('кг', 'кг', 'kg', 'kg', 'kg') : context.t5('шт', 'дана', 'dona', 'pcs', 'adet')} · ${money(p.price)} · ${p.plu == null ? context.t5('нет PLU', 'PLU жок', 'PLU yo‘q', 'no PLU', 'PLU yok') : 'PLU ${p.plu}'}',
                    style: TextStyle(color: p.plu == null ? context.pal.danger : context.pal.textSoft, fontSize: 12.5),
                  ),
                  if (status != null) Text(status, style: TextStyle(color: statusColor, fontSize: 12.5, fontWeight: FontWeight.w600)),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _bottom(ScaleProfile profile, bool canSend) {
    final blocking = _issues.where((i) => i.blocks).length;
    final warnings = _issues.where((i) => i.severity == ScalePreflightSeverity.warning).length;
    final report = _report;
    final retry = _running ? const <ScaleProduct>[] : _retryList;
    final fixable = _issues.where((i) => i.kind == ScalePreflightKind.noPlu).length;
    return Material(
      color: context.pal.panel,
      elevation: 6,
      child: SafeArea(
        top: false,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 10, 16, 10),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              if (_running) ...[
                LinearProgressIndicator(value: _total == 0 ? null : _done / _total),
                const SizedBox(height: 6),
                Text(
                  context.t5('Отправка: принято $_done из $_total…', 'Жөнөтүү: $_total ичинен $_done кабыл алынды…', 'Yuborish: $_total dan $_done qabul qilindi…', 'Sending: accepted $_done of $_total…', 'Gönderim: $_total içinden $_done kabul edildi…'),
                  key: const Key('scalesProgress'),
                  style: const TextStyle(fontWeight: FontWeight.w600),
                ),
                const SizedBox(height: 8),
                OutlinedButton(key: const Key('scalesStop'), style: OutlinedButton.styleFrom(minimumSize: const Size(double.infinity, 48)), onPressed: () => _cancel?.cancel(), child: Text(context.t5('Остановить', 'Токтотуу', 'To‘xtatish', 'Stop', 'Durdur'))),
              ] else ...[
                if (report != null)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Text(_resultSummary(report), key: const Key('scalesResult'), style: TextStyle(color: report.allOk ? context.pal.success : context.pal.danger, fontWeight: FontWeight.w600, height: 1.3)),
                  ),
                if (_issues.isNotEmpty)
                  InkWell(
                    key: const Key('scalesIssues'),
                    onTap: () => setState(() => _showIssues = !_showIssues),
                    child: Padding(
                      padding: const EdgeInsets.symmetric(vertical: 4),
                      child: Row(
                        children: [
                          Icon(blocking > 0 ? Icons.error_outline_rounded : Icons.info_outline_rounded, size: 18, color: blocking > 0 ? context.pal.danger : context.pal.warn),
                          const SizedBox(width: 6),
                          Expanded(
                            child: Text(
                              context.t5('Проверка: не уйдут $blocking, предупреждений $warnings', 'Текшерүү: кетпейт $blocking, эскертүү $warnings', 'Tekshiruv: ketmaydi $blocking, ogohlantirish $warnings', 'Check: $blocking will not go, warnings $warnings', 'Kontrol: $blocking gitmeyecek, uyarı $warnings'),
                              style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600),
                            ),
                          ),
                          Icon(_showIssues ? Icons.expand_less_rounded : Icons.expand_more_rounded),
                        ],
                      ),
                    ),
                  ),
                if (_showIssues && _issues.isNotEmpty)
                  ConstrainedBox(
                    constraints: const BoxConstraints(maxHeight: 150),
                    child: ListView(
                      shrinkWrap: true,
                      children: [
                        for (final i in _issues.take(40))
                          Padding(
                            padding: const EdgeInsets.only(bottom: 4),
                            child: Text('${i.name.isEmpty ? '' : '«${i.name}»: '}${scaleIssueText(context, i)}', style: TextStyle(fontSize: 12.5, color: i.blocks ? context.pal.danger : context.pal.textSoft, height: 1.25)),
                          ),
                        if (_issues.length > 40) Text('… +${_issues.length - 40}', style: TextStyle(fontSize: 12.5, color: context.pal.textSoft)),
                      ],
                    ),
                  ),
                if (fixable > 0)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 6),
                    child: OutlinedButton(
                      key: const Key('scalesAssignPlu'),
                      style: OutlinedButton.styleFrom(minimumSize: const Size(double.infinity, 44)),
                      onPressed: _assignPlu,
                      child: Text(context.t5('Присвоить PLU: $fixable', 'PLU берүү: $fixable', 'PLU berish: $fixable', 'Assign PLU: $fixable', 'PLU ata: $fixable')),
                    ),
                  ),
                if (retry.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 6),
                    child: OutlinedButton(
                      key: const Key('scalesRetry'),
                      style: OutlinedButton.styleFrom(minimumSize: const Size(double.infinity, 48)),
                      onPressed: canSend ? () => _send(subset: retry) : null,
                      child: Text(context.t5('Повторить неотправленные (${retry.length})', 'Жөнөтүлбөгөндөрдү кайталоо (${retry.length})', 'Yuborilmaganlarni takrorlash (${retry.length})', 'Retry the unsent (${retry.length})', 'Gönderilmeyenleri tekrarla (${retry.length})')),
                    ),
                  ),
                FilledButton(
                  key: const Key('scalesSend'),
                  style: FilledButton.styleFrom(minimumSize: const Size(double.infinity, 52)),
                  onPressed: canSend && _selected.isNotEmpty ? () => _send() : null,
                  child: Text(context.t5('Отправить на весы (${_selected.length})', 'Таразага жөнөтүү (${_selected.length})', 'Taroziga yuborish (${_selected.length})', 'Send to the scale (${_selected.length})', 'Tartıya gönder (${_selected.length})')),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}
