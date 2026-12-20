// 2026-12-19 (аудит 19.12, оптимизация): снимок и распознавание: системная/живая камера, ожидание, ИИ. Вынесено из smart_camera.dart без изменения кода (part of — общая область имён).
part of 'smart_camera.dart';

/// 13.10, доски Т9–Т10 и владелец: «умная камера при продаже в телефоне где?». Снимок системной камерой (без штрихкода),
/// товары узнаёт ИИ (VisionService), дальше — в чек (продажа) или в приёмку (полка, накладная, этикетки).
/// 14.10, владелец: «умная камера в виде сканера, а не фото» — видоискатель как у сканера (LiveShotPage) вместо
/// системной камеры: кадр с живого изображения, «Авто» — сам через 2 секунды.
Future<Uint8List?> takeProductPhoto(BuildContext context, String mode) {
  final l = context.l;
  final hint = switch (mode) {
    'shelf' => l.liveHintShelf,
    'invoice' => l.liveHintInvoice,
    'labels' => l.liveHintLabels,
    _ => l.liveHintSale,
  };
  // 2026-10-22: под подсказкой — что будет после снимка
  // 2026-10-30 (оптимизация, п. 5): обычный снимок — high (1280×720); накладная и полка — veryHigh (мелкий текст)
  // 2026-12-16 (аудит 16.12): накладная — тоже high (veryHigh грузил слабые телефоны); veryHigh остаётся только у полки
  final preset = mode == 'shelf' ? ResolutionPreset.veryHigh : ResolutionPreset.high;
  return LiveShotPage.open(context, title: l.smartCam, hint: hint, next: l.liveNextList, preset: preset);
}

/// 2026-12-05 (владелец: «увеличь скорость узнавания товара по виду»): всё, что не зависит от снимка, — пока открывается камера и
/// кассир наводит: ключ и право на ИИ, соединение с Google, индекс сверки с каталогом (на 15 000 товаров строится заметно),
/// выученные названия, а в продаже — обученные эталоны. Ничего не ждёт и ничего не показывает.
void warmRecognition(WidgetRef ref, {bool references = true}) {
  final vision = ref.read(visionProvider);
  final db = ref.read(databaseProvider);
  vision.prepare();
  unawaited(_warmCatalog(db, vision.api));
  if (references) unawaited(RefCache.warm(db));
}

Future<void> _warmCatalog(AppDatabase db, ApiClient api) async {
  await CatalogMatcher.warm(db);
  if (api.session == null) return;
  try {
    final before = CamAliases.version;
    await CamAliases.ensure(db, api);
    // с сервера пришли новые названия — индекс перестраивается сейчас, а не после снимка
    if (CamAliases.version != before) await CatalogMatcher.warm(db);
  } catch (_) {}
}

/// Ключа ИИ нет ни на сервере, ни на телефоне — предлагаем вставить (как поле ключа в настройках кассы).
Future<bool> ensureAiKey(BuildContext context, WidgetRef ref) async {
  final vision = ref.read(visionProvider);
  // 2026-12-05: ключ и право уже известны — камера открывается сразу, перечитываются они параллельно ([VisionService.readyNow])
  if (vision.readyNow) {
    await showAiNoticeOnce(context, ref);
    return true;
  }
  // 2026-10-26 (владелец: ИИ — не больше 2 сотрудникам): без права на ИИ — понятное сообщение «доступен только …», а не «нет ключа»;
  // с правом — один раз короткое пояснение про общий лимит.
  try {
    if (await vision.key() != null) {
      if (context.mounted) await showAiNoticeOnce(context, ref);
      return true;
    }
  } on AiAccessDenied catch (e) {
    if (context.mounted) toast(context, e.message, error: true);
    return false;
  }
  if (!context.mounted) return false;
  final l = context.l;
  // 2026-11-05 (М5-31): ключа нет — поле «вставьте ключ» только владельцу и администратору; кассиру — «ИИ не настроен — попросите владельца»
  final who = ref.read(sessionProvider);
  if (who != null && !who.isAdmin) {
    toast(context, l.aiAskOwner, error: true);
    return false;
  }
  final ctrl = TextEditingController();
  final ok = await showDialog<bool>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(l.smartCam),
      content: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Text(l.aiKeyNeeded),
          const SizedBox(height: 10),
          TextField(
            controller: ctrl,
            decoration: InputDecoration(labelText: l.aiKeyLabel),
            obscureText: true,
          ),
        ],
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(c, false), child: Text(MaterialLocalizations.of(c).cancelButtonLabel)),
        FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(MaterialLocalizations.of(c).okButtonLabel)),
      ],
    ),
  );
  if (ok != true || ctrl.text.trim().isEmpty) return false;
  await vision.saveKey(ctrl.text);
  return true;
}

/// Снимок → распознавание → совпадения в каталоге; ожидание — окно «Узнаю товар…».
/// [onEscape] — см. [recognizeBytes] (2026-11-20: «Ввести вручную» / «Сфотографировать ближе» в окне ожидания накладной).
/// [onRefine] — 2026-12-05, см. [recognizeBytes].
Future<List<SeenMatch>?> photoAndRecognize(
  BuildContext context,
  WidgetRef ref,
  String mode, {
  void Function(RecognizeEscape escape)? onEscape,
  InvoiceAiOptions? ai,
  void Function(Future<List<SeenMatch>> refined)? onRefine,
}) async {
  if (!await ensureAiKey(context, ref) || !context.mounted) return null;
  warmRecognition(ref, references: mode == 'sale' || mode == 'shelf'); // 2026-12-05: пока открыта камера
  final jpeg = await takeProductPhoto(context, mode);
  if (jpeg == null || !context.mounted) return null;
  return recognizeBytes(context, ref, jpeg, mode, onEscape: onEscape, ai: ai, onRefine: onRefine);
}

/// 2026-10-27: штрихкод со снимка (сканер читает файл, камеру не занимает) — до ИИ. Для проверок подменяется.
@visibleForTesting
Future<String?> Function(Uint8List jpeg) shotBarcodeReader = _readShotBarcode;

Future<String?> _readShotBarcode(Uint8List jpeg) async {
  File? tmp;
  final scanner = MobileScannerController(autoStart: false);
  try {
    final dir = await getTemporaryDirectory();
    tmp = File('${dir.path}${Platform.pathSeparator}shot_${DateTime.now().microsecondsSinceEpoch}.jpg');
    await tmp.writeAsBytes(jpeg, flush: true);
    final r = await scanner.analyzeImage(tmp.path);
    // 2026-11-05 (М5-24): на снимке несколько разных кодов — это пачка товаров, ответ даёт ИИ; один код — сразу товар
    final codes = {for (final b in r?.barcodes ?? const <Barcode>[]) if ((b.rawValue ?? '').trim().isNotEmpty) b.rawValue!.trim()};
    return codes.length == 1 ? codes.first : null;
  } finally {
    await scanner.dispose();
    try {
      await tmp?.delete();
    } catch (_) {}
  }
}

/// 2026-11-20 (владелец: «очень долго думает при скане накладной», 62 с): что выбрал кассир в окне ожидания, когда разбор затянулся.
enum RecognizeEscape { manual, retake }

/// Как закончилось окно ожидания: ответ, «Отмена», «Повторить» или выход в другой путь ([RecognizeEscape]).
class _WaitEnd {
  final List<SeenMatch>? matches;
  final String? action; // cancel | retry | manual | retake
  const _WaitEnd(this.matches, this.action);
}

/// Распознать готовые байты (снимок с камеры, фото из галереи, PDF из файла): окно «Узнаю…», ИИ, сопоставление.
/// 2026-10-27 (владелец: «на фото существующий товар не находит»): полка — штрихкод со снимка читается ДО ИИ (код есть в базе —
/// товар готов без запроса к Gemini); эталоны обучения сверяются на полке и в продаже (были только в продаже); накладная и
/// ценники — документ, а не вид упаковки, эталоны там не нужны. [mime] — 'application/pdf' для PDF; [page]/[pages] — «Фото 2 из 3».
/// 2026-11-20: окно показывает этапы («Сжимаю фото» → «Читаю накладную» → «Ищу товары в каталоге»); «Отмена» обрывает запрос к ИИ;
/// через 20 с — «Повторить» (и для накладной «Ввести вручную» / «Сфотографировать ближе» через [onEscape]: кто вызвал, тот и
/// открывает ручной ввод или камеру; null — этих кнопок нет).
Future<List<SeenMatch>?> recognizeBytes(
  BuildContext context,
  WidgetRef ref,
  Uint8List bytes,
  String mode, {
  String mime = 'image/jpeg',
  int? page,
  int? pages,
  void Function(RecognizeEscape escape)? onEscape,
  InvoiceAiOptions? ai,
  // 2026-12-05: только 'sale': список отдаётся сразу после первого ответа ИИ, а сверка с эталонами досылается через [onRefine]
  // (окончательный список). null — как раньше, ждём окончательный.
  void Function(Future<List<SeenMatch>> refined)? onRefine,
}) async {
  final l = context.l;
  final vision = ref.read(visionProvider);
  final invoice = mode == 'invoice';
  final canManual = invoice && onEscape != null && (ref.read(apiProvider).session?.canRoute('/admin/receive') ?? false);
  // 2026-11-05 (М5-23): окно ожидания не «глухое» — идут секунды, через 6 с «ИИ думает дольше обычного…», есть «Отмена».
  while (true) {
    if (!context.mounted) return null;
    final stage = ValueNotifier(RecognizeStage.compress);
    final token = CancelToken();
    final ended = Completer<_WaitEnd>();
    var dialogOpen = true;
    void closeWait() {
      if (!dialogOpen) return;
      dialogOpen = false;
      if (context.mounted) Navigator.of(context, rootNavigator: true).pop();
    }

    void finish(String action) {
      if (ended.isCompleted) return;
      ended.complete(_WaitEnd(null, action));
      token.cancel(); // запрос к ИИ обрывается, а не дожидается ответа и не тратит лимит
      closeWait();
    }

    unawaited(
      showDialog<void>(
        context: context,
        barrierDismissible: false,
        builder: (c) => RecognizeWait(
          pageNote: pages != null && pages > 1 && page != null ? l.camPageOf(page, pages) : null,
          invoice: invoice,
          stage: stage,
          onCancel: () => finish('cancel'),
          onRetry: () => finish('retry'),
          onManual: canManual ? () => finish('manual') : null,
          onCloser: invoice && onEscape != null ? () => finish('retake') : null,
        ),
      ),
    );
    try {
      final end = await Future.any<_WaitEnd>([
        _recognizeWork(ref, bytes, mode, mime, stage, token, ai, onRefine).then((m) => _WaitEnd(m, null)),
        ended.future,
      ]);
      closeWait();
      switch (end.action) {
        case 'retry':
          continue;
        case 'manual':
          onEscape?.call(RecognizeEscape.manual);
          return null;
        case 'retake':
          onEscape?.call(RecognizeEscape.retake);
          return null;
        case 'cancel':
          return null;
      }
      return end.matches;
    } on VisionException catch (e) {
      closeWait();
      if (context.mounted) {
        if (e.noKey) {
          // 2026-10-27: ключ Google отклонил — он уже помечен на 30 минут (ротация ключей); НЕ стираем и не помечаем «навсегда»
          // (раньше saveKey('') навсегда выключал общий облачный ключ на этом телефоне и ломал чат Советника)
          toast(context, l.aiKeyNeeded, error: true);
        } else {
          toast(context, aiErrorText(context, e), error: true);
        }
      }
      return null;
    } finally {
      if (identical(vision.cancelToken, token)) {
        vision.cancelToken = null;
        vision.onStage = null;
        vision.invoiceGroup = false;
        vision.aiCommand = '';
      }
      stage.dispose();
    }
  }
}

/// Сам разбор снимка (без окна ожидания): штрихкод со снимка и ИИ → сопоставление с каталогом.
/// 2026-12-05 (скорость «по виду»): штрихкод со снимка больше не задерживает ИИ — ему дано [shotCodeHeadStart], дальше оба идут
/// одновременно; нашёлся товар по коду — запрос к ИИ обрывается. Итог тот же, что был: товар по коду важнее ответа ИИ, и
/// ошибка ИИ не отменяет товар, найденный по коду.
Future<List<SeenMatch>?> _recognizeWork(
  WidgetRef ref,
  Uint8List bytes,
  String mode,
  String mime,
  ValueNotifier<RecognizeStage> stage,
  CancelToken token,
  InvoiceAiOptions? ai,
  void Function(Future<List<SeenMatch>> refined)? onRefine,
) async {
  final isImage = mime.startsWith('image/');
  // 2026-11-05 (М5-24): штрихкод читается и в продаже — на снимке с видимым кодом товар находится за миллисекунды, без запроса к ИИ
  final byCode = (mode == 'shelf' || mode == 'sale') && isImage ? _shotCode(ref, bytes) : null;
  if (byCode != null) {
    try {
      final quick = await byCode.timeout(shotCodeHeadStart);
      if (quick.found != null) return [quick.found!];
    } on TimeoutException {
      // код ещё читается (или сервер ищет товар) — ИИ спрашиваем, не дожидаясь
    }
  }
  if (token.isCancelled) return null;
  // свой «стоп» запроса к ИИ: его обрывает и «Отмена» в окне ожидания, и товар, найденный по коду
  final aiToken = CancelToken();
  unawaited(token.whenCancel.then((_) {
    if (!aiToken.isCancelled) aiToken.cancel();
  }));
  final done = Completer<List<SeenMatch>?>();
  unawaited(byCode?.then((c) {
    if (c.found == null || done.isCompleted) return;
    done.complete([c.found!]);
    aiToken.cancel();
  }));
  unawaited(_recognizeAi(ref, bytes, mode, mime, stage, token, aiToken, ai, byCode, early: onRefine != null).then((r) async {
    final c = await byCode;
    if (done.isCompleted) return;
    if (c?.found != null) {
      done.complete([c!.found!]);
      return;
    }
    if (r?.refined != null) onRefine?.call(r!.refined!);
    done.complete(r?.matches);
  }, onError: (Object e, StackTrace s) async {
    final c = await byCode;
    if (done.isCompleted) return;
    if (c?.found != null) {
      done.complete([c!.found!]);
    } else {
      done.completeError(e, s);
    }
  }));
  return done.future;
}

/// 2026-12-05: сколько ждать штрихкод со снимка, прежде чем параллельно спросить ИИ (обычно код читается быстрее — тогда запроса
/// к ИИ нет вовсе, как и раньше).
@visibleForTesting
Duration shotCodeHeadStart = const Duration(milliseconds: 600);

/// Штрихкод снимка и товар по нему. Не бросает: не прочитался или не нашёлся — [found] пуст.
Future<({String? code, SeenMatch? found})> _shotCode(WidgetRef ref, Uint8List bytes) async {
  final db = ref.read(databaseProvider);
  final api = ref.read(apiProvider);
  String? code;
  try {
    code = await shotBarcodeReader(bytes).timeout(const Duration(seconds: 3));
    if (code == null) return (code: null, found: null);
    final hit = await CodeLookup.find(db, api, code, allowWeightLabel: false);
    final p = hit.product;
    if (p == null) return (code: code, found: null);
    return (code: code, found: SeenMatch(SeenItem(name: p.name, barcode: code, count: hit.qty?.round().clamp(1, 999) ?? 1), [(p, 1.0)]));
  } catch (_) {
    return (code: code, found: null);
  }
}

/// Разбор ИИ и сверка с каталогом. [aiToken] обрывает запрос к ИИ; [token] — «Отмена» окна. [early] — отдать первый список, не
/// дожидаясь сверки с эталонами (тогда она в [refined]).
Future<({List<SeenMatch> matches, Future<List<SeenMatch>>? refined})?> _recognizeAi(
  WidgetRef ref,
  Uint8List bytes,
  String mode,
  String mime,
  ValueNotifier<RecognizeStage> stage,
  CancelToken token,
  CancelToken aiToken,
  InvoiceAiOptions? ai,
  Future<({String? code, SeenMatch? found})>? byCode, {
  required bool early,
}) async {
  final vision = ref.read(visionProvider);
  final isImage = mime.startsWith('image/');
  // 2026-11-20: этапы и «Отмена» — через поля сервиса (см. [VisionService.onStage]); ставятся непосредственно перед вызовом
  void prepareService() {
    vision.onStage = (s) {
      if (!aiToken.isCancelled) stage.value = s;
    };
    vision.cancelToken = aiToken;
  }

  /// штрихкод снимка не нашёл товара, но на снимке один товар — код достаётся его карточке
  Future<List<SeenItem>> withCode(List<SeenItem> seen) async {
    if (!aiToken.isCancelled) stage.value = RecognizeStage.match;
    final code = (await byCode)?.code;
    if (code == null || seen.length != 1 || seen.first.barcode.isNotEmpty) return seen;
    final s0 = seen.first;
    return [SeenItem(name: s0.name, nameRu: s0.nameRu, brand: s0.brand, size: s0.size, barcode: code, count: s0.count, labelPrice: s0.labelPrice)];
  }

  // 2026-12-05: «по виду» (поиск на складе) — тот же путь, что в продаже: обученные эталоны сверяются одновременно с ответом ИИ,
  // а тяжёлая вторая сверка по фото NurCRM при уверенном ответе не делается (раньше она шла здесь всегда и после всего).
  if (mode == 'sale' && isImage) {
    final first = Completer<({List<SeenMatch> matches, bool done})>();
    var latest = const <SeenMatch>[];
    prepareService();
    final run = recognizeSaleShot(ref, bytes, (m, done) {
      latest = m;
      if (!first.isCompleted && (done || (early && m.any((x) => x.candidates.isNotEmpty)))) first.complete((matches: m, done: done));
    }, adjust: withCode);
    vision.cancelToken = token; // распознавание свой «стоп» уже взяло; поле возвращается окну ожидания — оно его и снимает
    final all = run.then((_) => latest);
    final r = await Future.any([first.future, all.then((m) => (matches: m, done: true))]);
    if (token.isCancelled) return null;
    return (matches: r.matches, refined: r.done ? null : all);
  }

  // 2026-11-20 (владелец: «объединять вкусы в один товар»): накладная — группировка вариантов и «Своя команда ИИ»
  final group = mode == 'invoice' && ai != null && ai.merge;
  prepareService();
  vision.invoiceGroup = group;
  vision.aiCommand = mode == 'invoice' ? (ai?.command ?? '') : '';
  final reading = vision.recognize(bytes, mode: mode, mime: mime);
  vision.cancelToken = token;
  var seen = await reading;
  if (aiToken.isCancelled) return null;
  if (group) seen = groupInvoiceItems(seen);
  var matches = await vision.match(await withCode(seen));
  // 14.10, владелец: обученные товары (3 фото + штрихкод) — точное совпадение с эталонами, первыми в списке.
  if (isImage && mode == 'shelf') matches = mergeExact(await exactMatches(ref, bytes, matches), matches);
  return (matches: matches, refined: null);
}

/// Секунд, после которых окно ожидания предлагает действия («Повторить» и др.), а не только «Отмена».
const recognizeSlowAfter = 20;

/// 2026-11-05 (М5-23): окно «Узнаю товар…» с секундами и кнопкой «Отмена»; системная «Назад» тоже отменяет.
/// 2026-11-20: этапы разбора (три отрезка и подпись) и, когда прошло [recognizeSlowAfter] с, кнопки «Повторить» / «Ввести вручную» /
/// «Сфотографировать ближе» (последние две — если переданы).
class RecognizeWait extends StatefulWidget {
  /// Номер страницы («Фото 2 из 3»), если их несколько.
  final String? pageNote;
  final bool invoice;
  final ValueListenable<RecognizeStage> stage;
  final VoidCallback onCancel;
  final VoidCallback? onRetry;
  final VoidCallback? onManual;
  final VoidCallback? onCloser;

  /// Только для проверок: часы (секунды на экране считаются от них).
  @visibleForTesting
  final DateTime Function()? now;
  const RecognizeWait({super.key, this.pageNote, this.invoice = false, required this.stage, required this.onCancel, this.onRetry, this.onManual, this.onCloser, this.now});
  @override
  State<RecognizeWait> createState() => _RecognizeWaitState();
}

class _RecognizeWaitState extends State<RecognizeWait> {
  DateTime _now() => (widget.now ?? DateTime.now)();
  late final DateTime _started;
  Timer? _tick;
  final _sec = ValueNotifier<int>(0); // 2026-12-19: секунды ожидания — в ValueNotifier, не setState (перерисовка только при смене числа)

  @override
  void initState() {
    super.initState();
    _started = _now();
    _tick = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted) _sec.value = _now().difference(_started).inSeconds;
    });
  }

  @override
  void dispose() {
    _tick?.cancel();
    _sec.dispose();
    super.dispose();
  }

  String _stageText(AppLocalizations l, RecognizeStage s) => switch (s) {
    RecognizeStage.compress => l.recStageCompress,
    RecognizeStage.read => widget.invoice ? l.recStageReadInvoice : l.recognizing,
    RecognizeStage.match => l.recStageMatch,
  };

  Widget _bigButton(String label, VoidCallback onTap, {bool filled = false}) {
    final style = (filled ? FilledButton.styleFrom : OutlinedButton.styleFrom)(minimumSize: const Size.fromHeight(48));
    return Padding(
      padding: const EdgeInsets.only(top: 8),
      child: filled
          ? FilledButton(style: style, onPressed: onTap, child: Text(label, textAlign: TextAlign.center))
          : OutlinedButton(style: style, onPressed: onTap, child: Text(label, textAlign: TextAlign.center)),
    );
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return ValueListenableBuilder<int>(valueListenable: _sec, builder: (context, sec, _) => _dialog(context, l, pal, sec));
  }

  Widget _dialog(BuildContext context, AppLocalizations l, Palette pal, int sec) {
    final slow = sec >= recognizeSlowAfter && widget.onRetry != null;
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) widget.onCancel();
      },
      child: AlertDialog(
        scrollable: true,
        content: ValueListenableBuilder<RecognizeStage>(
          valueListenable: widget.stage,
          builder: (context, stage, _) => Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Row(
                children: [
                  const SizedBox(width: 28, height: 28, child: CircularProgressIndicator(strokeWidth: 3)),
                  const SizedBox(width: 16),
                  Expanded(
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(_stageText(l, stage), key: const Key('rec_stage'), style: const TextStyle(fontWeight: FontWeight.w700)),
                        if (widget.pageNote != null) Text(widget.pageNote!, style: TextStyle(color: pal.textSoft, fontSize: 12)),
                        const SizedBox(height: 4),
                        Text(l.recStepOf(stage.index + 1, RecognizeStage.values.length), style: TextStyle(color: pal.textSoft, fontSize: 12)),
                        Text(sec >= 6 ? '${l.aiSlow} · ${l.aiElapsed(sec)}' : l.aiElapsed(sec), style: TextStyle(color: pal.textSoft, fontSize: 12)),
                      ],
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 12),
              // три отрезка — три этапа; пройденные и текущий закрашены
              Row(
                children: [
                  for (var i = 0; i < RecognizeStage.values.length; i++) ...[
                    if (i > 0) const SizedBox(width: 4),
                    Expanded(
                      child: Container(
                        key: Key('rec_seg_$i'),
                        height: 4,
                        decoration: BoxDecoration(
                          color: i <= stage.index ? Theme.of(context).colorScheme.primary : pal.textSoft.withValues(alpha: .25),
                          borderRadius: BorderRadius.circular(2),
                        ),
                      ),
                    ),
                  ],
                ],
              ),
              if (slow) ...[
                const SizedBox(height: 14),
                Text(l.recSlowAsk, key: const Key('rec_slow'), style: const TextStyle(fontWeight: FontWeight.w600)),
                _bigButton(l.retry, widget.onRetry!, filled: true),
                if (widget.onManual != null) _bigButton(l.recManual, widget.onManual!),
                if (widget.onCloser != null) _bigButton(l.recRetakeCloser, widget.onCloser!),
              ],
            ],
          ),
        ),
        actions: [TextButton(style: TextButton.styleFrom(minimumSize: const Size(48, 48)), onPressed: widget.onCancel, child: Text(l.cancel))],
      ),
    );
  }
}
