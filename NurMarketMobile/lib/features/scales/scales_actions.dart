import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FilteringTextInputFormatter, LengthLimitingTextInputFormatter;

import '../../core/scales/plu_planner.dart' show ScaleSentPlu;
import '../../core/scales/scale_erase.dart';
import '../../core/scales/scale_log.dart';
import '../../core/scales/scale_store.dart';
import '../../core/util/ui.dart';

// 2026-12-13 (весы всех марок кассы ПК): два отдельных экрана для действий, которые ИЗМЕНЯЮТ то, что уже на весах, — как «Стереть старые ячейки» (Rongta, Штрих-ПРИНТ) и клавиши быстрого
// доступа (Штрих-ПРИНТ) в окне «Весы» кассы ПК. Обычная отправка товаров (и автоотправка) этого НЕ делает никогда. Здесь любое действие на весах — только после отдельного окна
// подтверждения со СПИСКОМ: что будет стёрто или перезаписано. «Стереть всё», очистка базы весов и сброс файлов Масса-К на телефоне не предусмотрены.

/// Загрузить и сохранить один профиль по номеру (на экранах действий список профилей не держим — чтобы не затереть чужие правки).
typedef ScaleProfileLoader = Future<ScaleProfile?> Function();
typedef ScaleProfileSaver = Future<void> Function(ScaleProfile updated);

String _name(String n) => n.trim().isEmpty ? '—' : n.trim();

// ---------------------------------------------------------------------- стирание старых ячеек

class ScaleEraseScreen extends StatefulWidget {
  final ScaleProfileLoader load;
  final ScaleProfileSaver save;

  /// Номера ячеек, где сейчас лежит товар каталога, — их не стираем никогда.
  final Set<int> protectedSlots;
  final ScaleErase erase;
  const ScaleEraseScreen({super.key, required this.load, required this.save, required this.protectedSlots, this.erase = const ScaleErase()});
  @override
  State<ScaleEraseScreen> createState() => _ScaleEraseScreenState();
}

class _ScaleEraseScreenState extends State<ScaleEraseScreen> {
  ScaleProfile? _profile;
  final Set<int> _checked = {};
  final _custom = TextEditingController();
  String? _error;
  String? _result;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    unawaited(_reload());
  }

  @override
  void dispose() {
    _custom.dispose();
    super.dispose();
  }

  Future<void> _reload() async {
    final p = await widget.load();
    if (!mounted) return;
    setState(() {
      _profile = p;
      _checked
        ..clear()
        ..addAll((p?.staleSlots.keys ?? const <int>[]).where((s) => !widget.protectedSlots.contains(s)));
    });
  }

  bool get _isRongta => _profile?.brand == ScaleBrand.rongta;

  /// Что выбрано: отмеченные старые ячейки + свои номера (только Rongta, как в кассе ПК: «5, 10-20, 33»).
  ScaleErasePlan? _plan() {
    final p = _profile;
    if (p == null) return null;
    final requested = <int>{..._checked};
    final text = _custom.text.trim();
    if (_isRongta && text.isNotEmpty) {
      final parsed = <int>[];
      final problem = ScaleErase.parseSlots(text, parsed);
      if (problem != ScaleSlotListProblem.none) {
        _error = problem == ScaleSlotListProblem.outOfRange
            ? context.t5('Номер ячейки — от 1 до ${ScaleErase.rongtaMaxSlot}.', 'Уячанын номери — 1ден ${ScaleErase.rongtaMaxSlot}ге чейин.', 'Katak raqami — 1 dan ${ScaleErase.rongtaMaxSlot} gacha.', 'A slot number is 1 to ${ScaleErase.rongtaMaxSlot}.', 'Hücre numarası 1 ile ${ScaleErase.rongtaMaxSlot} arasında.')
            : context.t5('Номера — через запятую, диапазоны через тире: 5, 10-20, 33.', 'Номерлер — үтүр менен, диапазон сызыкча менен: 5, 10-20, 33.', 'Raqamlar — vergul bilan, diapazon chiziqcha bilan: 5, 10-20, 33.', 'Numbers separated by commas, ranges with a dash: 5, 10-20, 33.', 'Numaralar virgülle, aralıklar tireyle: 5, 10-20, 33.');
        return null;
      }
      requested.addAll(parsed);
    }
    _error = null;
    return ScaleErase.plan(requested, widget.protectedSlots, max: _isRongta ? ScaleErase.rongtaMaxSlot : 999999);
  }

  Future<void> _go() async {
    final profile = _profile;
    if (profile == null || _busy) return;
    final plan = _plan();
    if (plan == null) {
      setState(() {});
      return;
    }
    if (plan.slots.isEmpty) {
      setState(() => _error = context.t5('Нет ячеек для очистки.', 'Тазалоо үчүн уячалар жок.', 'Tozalash uchun kataklar yo‘q.', 'No slots to clear.', 'Temizlenecek hücre yok.'));
      return;
    }
    final names = profile.staleSlots;
    final list = plan.slots.take(12).map((s) => '$s — ${_name(names[s] ?? '')}').join('\n');
    final ok = await confirmAsk(
      context,
      title: context.t5('Стереть ячеек: ${plan.slots.length}?', 'Уяча тазалансынбы: ${plan.slots.length}?', 'Kataklar tozalansinmi: ${plan.slots.length}?', 'Clear ${plan.slots.length} slots?', '${plan.slots.length} hücre temizlensin mi?'),
      message: context.t5(
        'Весы «${profile.name}»: ячейки ${ScaleErase.formatSlots(plan.slots)} будут очищены — товары в них пропадут с весов, отменить нельзя.\n$list${plan.slots.length > 12 ? '\n…' : ''}',
        '«${profile.name}» тарасы: ${ScaleErase.formatSlots(plan.slots)} уячалары тазаланат — алардагы товарлар таразадан жок болот, кайтаруу мүмкүн эмес.\n$list${plan.slots.length > 12 ? '\n…' : ''}',
        '«${profile.name}» tarozisi: ${ScaleErase.formatSlots(plan.slots)} kataklari tozalanadi — ulardagi tovarlar tarozidan yo‘qoladi, qaytarib bo‘lmaydi.\n$list${plan.slots.length > 12 ? '\n…' : ''}',
        'Scale “${profile.name}”: slots ${ScaleErase.formatSlots(plan.slots)} will be cleared — the products in them disappear from the scale, this cannot be undone.\n$list${plan.slots.length > 12 ? '\n…' : ''}',
        '«${profile.name}» tartısı: ${ScaleErase.formatSlots(plan.slots)} hücreleri temizlenecek — içindeki ürünler tartıdan kaybolur, geri alınamaz.\n$list${plan.slots.length > 12 ? '\n…' : ''}',
      ),
      ok: context.t5('Стереть', 'Тазалоо', 'Tozalash', 'Clear', 'Temizle'),
    );
    if (!ok || !mounted) return;
    setState(() {
      _busy = true;
      _result = null;
    });
    final r = profile.brand == ScaleBrand.rongta ? await widget.erase.eraseRongta(profile, plan.slots) : await widget.erase.eraseShtrikh(profile, plan.slots);
    // что весы подтвердили — больше не «старое» и не «на весах»
    final fresh = await widget.load() ?? profile;
    final done = r.erased.toSet();
    final updated = fresh.copyWith(
      staleSlots: ScaleErase.forget(fresh.staleSlots, done),
      sent: {for (final e in fresh.sent.entries) if (!done.contains(e.value.plu)) e.key: e.value},
    );
    await widget.save(updated);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _profile = updated;
      _checked.removeAll(done);
      _custom.clear();
      _result = r.ok
          ? context.t5('Очищено ячеек: ${r.erased.length}.', 'Тазаланган уячалар: ${r.erased.length}.', 'Tozalangan kataklar: ${r.erased.length}.', 'Slots cleared: ${r.erased.length}.', 'Temizlenen hücre: ${r.erased.length}.')
          : context.t5('Очищено: ${r.erased.length}. Остановились на ячейке ${r.failedSlot} (${r.error}) — остальные не тронуты.', 'Тазаланды: ${r.erased.length}. ${r.failedSlot} уячасында токтоду (${r.error}) — калгандары тийилген жок.', 'Tozalandi: ${r.erased.length}. ${r.failedSlot} katakda to‘xtadi (${r.error}) — qolganlariga tegilmadi.', 'Cleared: ${r.erased.length}. Stopped at slot ${r.failedSlot} (${r.error}) — the rest are untouched.', 'Temizlendi: ${r.erased.length}. ${r.failedSlot}. hücrede durdu (${r.error}) — kalanlara dokunulmadı.');
    });
  }

  @override
  Widget build(BuildContext context) {
    final p = _profile;
    final stale = (p?.staleSlots.keys.toList() ?? <int>[])..sort();
    return Scaffold(
      appBar: ScreenTitle(context.t5('Старые ячейки на весах', 'Таразадагы эски уячалар', 'Tarozidagi eski kataklar', 'Old slots on the scale', 'Tartıdaki eski hücreler'), subtitle: p?.name),
      bottomNavigationBar: p == null
          ? null
          : SafeArea(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 10),
                child: FilledButton(
                  key: const Key('scalesEraseGo'),
                  style: FilledButton.styleFrom(minimumSize: const Size(double.infinity, 48), backgroundColor: context.pal.danger),
                  onPressed: _busy ? null : _go,
                  child: _busy ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white)) : Text(context.t5('Стереть выбранные…', 'Тандалгандарды тазалоо…', 'Tanlanganlarni tozalash…', 'Clear the selected…', 'Seçilenleri temizle…'), maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
              ),
            ),
      body: SafeArea(
        top: false,
        child: p == null
            ? const Center(child: CircularProgressIndicator())
            : MaxWidthBody(
                maxWidth: 640,
                child: ListView(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
                  children: [
                    Text(
                      context.t5(
                        'Когда у товара меняется PLU, прежняя ячейка остаётся на весах. Здесь её можно очистить — но только вам, после подтверждения со списком. Ячейки, где сейчас лежит товар каталога, не трогаются никогда.',
                        'Товардун PLU өзгөргөндө мурунку уяча таразада калат. Бул жерден аны тазалоого болот — бирок өзүңүз, тизме менен ырастагандан кийин гана. Каталогдогу товар турган уячаларга эч качан тийилбейт.',
                        'Tovarning PLU o‘zgarsa, oldingi katak tarozida qoladi. Bu yerda uni tozalash mumkin — lekin faqat o‘zingiz, ro‘yxat bilan tasdiqlagandan keyin. Katalogdagi tovar turgan kataklarga hech qachon tegilmaydi.',
                        'When a product changes its PLU, the old slot stays on the scale. Here you can clear it — only by you, after a confirmation with a list. Slots that now hold a catalog product are never touched.',
                        'Bir ürünün PLU’su değişince eski hücre tartıda kalır. Burada temizleyebilirsiniz — yalnızca siz, listeyle onaydan sonra. Şu an katalog ürünü bulunan hücrelere asla dokunulmaz.',
                      ),
                      style: TextStyle(color: context.pal.textSoft, fontSize: 13, height: 1.35),
                    ),
                    const SizedBox(height: 10),
                    if (stale.isEmpty)
                      Text(context.t5('Старых ячеек нет.', 'Эски уячалар жок.', 'Eski kataklar yo‘q.', 'No old slots.', 'Eski hücre yok.'), style: const TextStyle(fontWeight: FontWeight.w700)),
                    for (final s in stale)
                      CheckboxListTile(
                        key: Key('scalesStale_$s'),
                        contentPadding: EdgeInsets.zero,
                        controlAffinity: ListTileControlAffinity.leading,
                        dense: true,
                        value: _checked.contains(s),
                        onChanged: widget.protectedSlots.contains(s) ? null : (v) => setState(() => v == true ? _checked.add(s) : _checked.remove(s)),
                        title: Text('$s — ${_name(p.staleSlots[s] ?? '')}', maxLines: 2, overflow: TextOverflow.ellipsis),
                        subtitle: widget.protectedSlots.contains(s) ? Text(context.t5('в ячейке сейчас товар каталога — не трогаем', 'уячада азыр каталогдогу товар — тийбейбиз', 'katakda hozir katalog tovari — tegilmaydi', 'holds a catalog product now — not touched', 'şu an katalog ürünü var — dokunulmaz')) : null,
                      ),
                    if (_isRongta) ...[
                      const SizedBox(height: 10),
                      TextField(
                        key: const Key('scalesEraseCustom'),
                        controller: _custom,
                        keyboardType: TextInputType.text,
                        inputFormatters: [FilteringTextInputFormatter.allow(RegExp(r'[0-9,;\- ]'))],
                        decoration: InputDecoration(
                          labelText: context.t5('Свои номера ячеек', 'Уячалардын өз номерлери', 'Kataklarning o‘z raqamlari', 'Your own slot numbers', 'Kendi hücre numaralarınız'),
                          helperText: context.t5('Список и диапазоны: 5, 10-20, 33', 'Тизме жана диапазондор: 5, 10-20, 33', 'Ro‘yxat va diapazonlar: 5, 10-20, 33', 'A list and ranges: 5, 10-20, 33', 'Liste ve aralıklar: 5, 10-20, 33'),
                          helperMaxLines: 2,
                          isDense: true,
                        ),
                      ),
                    ],
                    if (_error != null) Padding(padding: const EdgeInsets.only(top: 10), child: Text(_error!, key: const Key('scalesEraseError'), style: TextStyle(color: context.pal.danger, fontSize: 13))),
                    if (_result != null) Padding(padding: const EdgeInsets.only(top: 10), child: Text(_result!, key: const Key('scalesEraseResult'), style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13.5))),
                  ],
                ),
              ),
      ),
    );
  }
}

// ---------------------------------------------------------------------- клавиши (Штрих-ПРИНТ)

class ScaleHotkeysScreen extends StatefulWidget {
  final ScaleProfileLoader load;
  final ScaleProfileSaver save;
  final ScaleErase erase;
  const ScaleHotkeysScreen({super.key, required this.load, required this.save, this.erase = const ScaleErase()});
  @override
  State<ScaleHotkeysScreen> createState() => _ScaleHotkeysScreenState();
}

class _ScaleHotkeysScreenState extends State<ScaleHotkeysScreen> {
  ScaleProfile? _profile;
  final Map<String, TextEditingController> _fields = {};
  String? _error;
  String? _result;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    unawaited(_reload());
  }

  @override
  void dispose() {
    for (final c in _fields.values) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _reload() async {
    final p = await widget.load();
    if (!mounted) return;
    setState(() {
      _profile = p;
      for (final id in p?.sent.keys ?? const <String>[]) {
        _fields.putIfAbsent(id, () => TextEditingController(text: p!.hotkeys[id]?.toString() ?? ''));
      }
    });
  }

  /// Разбор полей: клавиша 1…255, у разных товаров разные. null — ошибка уже показана.
  Map<String, int>? _read() {
    final p = _profile;
    if (p == null) return null;
    final keys = <String, int>{};
    final used = <int, String>{};
    for (final e in _fields.entries) {
      final t = e.value.text.trim();
      if (t.isEmpty) continue;
      final k = int.tryParse(t);
      if (k == null || k < 1 || k > 255) {
        _error = context.t5('Номер клавиши — от 1 до 255.', 'Баскыч номери — 1ден 255ке чейин.', 'Tugma raqami — 1 dan 255 gacha.', 'A key number is 1 to 255.', 'Tuş numarası 1 ile 255 arasında.');
        return null;
      }
      if (used.containsKey(k)) {
        _error = context.t5('Клавиша $k назначена двум товарам.', '$k баскычы эки товарга берилген.', '$k tugma ikki tovarga berilgan.', 'Key $k is assigned to two products.', '$k tuşu iki ürüne atanmış.');
        return null;
      }
      used[k] = e.key;
      keys[e.key] = k;
    }
    _error = null;
    return keys;
  }

  Future<void> _saveKeys() async {
    final keys = _read();
    if (keys == null) {
      setState(() {});
      return;
    }
    final fresh = await widget.load() ?? _profile!;
    final updated = fresh.copyWith(hotkeys: keys);
    await widget.save(updated);
    if (!mounted) return;
    setState(() {
      _profile = updated;
      _result = context.t5('Клавиши сохранены в телефоне (на весы ещё не записаны).', 'Баскычтар телефондо сакталды (таразага али жазыла элек).', 'Tugmalar telefonda saqlandi (taroziga hali yozilmagan).', 'The keys are saved on the phone (not written to the scale yet).', 'Tuşlar telefonda kaydedildi (tartıya henüz yazılmadı).');
    });
  }

  Future<void> _write() async {
    if (_busy) return;
    final keys = _read();
    if (keys == null) {
      setState(() {});
      return;
    }
    final fresh = await widget.load() ?? _profile!;
    if (!mounted) return;
    final profile = fresh.copyWith(hotkeys: keys);
    final plan = ScaleErase.planHotkeys(profile, {for (final e in profile.sent.entries) e.key: e.value.name});
    if (plan.conflicts.isNotEmpty || plan.entries.isEmpty) {
      setState(() => _error = context.t5('Нет клавиш для записи: назначьте клавишу товарам, которые весы уже приняли.', 'Жазууга баскычтар жок: таразага кабыл алынган товарларга баскыч бериңиз.', 'Yozish uchun tugma yo‘q: tarozi qabul qilgan tovarlarga tugma bering.', 'No keys to write: assign a key to products the scale has already accepted.', 'Yazılacak tuş yok: tartının kabul ettiği ürünlere tuş atayın.'));
      return;
    }
    final list = plan.entries.take(15).map((e) => context.t5('клавиша ${e.key} → PLU ${e.plu} «${_name(e.name)}»', '${e.key}-баскыч → PLU ${e.plu} «${_name(e.name)}»', '${e.key}-tugma → PLU ${e.plu} «${_name(e.name)}»', 'key ${e.key} → PLU ${e.plu} “${_name(e.name)}”', '${e.key}. tuş → PLU ${e.plu} «${_name(e.name)}»')).join('\n');
    final ok = await confirmAsk(
      context,
      title: context.t5('Записать клавиш: ${plan.entries.length}?', 'Баскычтар жазылсынбы: ${plan.entries.length}?', 'Tugmalar yozilsinmi: ${plan.entries.length}?', 'Write ${plan.entries.length} keys?', '${plan.entries.length} tuş yazılsın mı?'),
      message: context.t5(
        'На весах «${profile.name}» эти клавиши будут ПЕРЕЗАПИСАНЫ — прежнее назначение клавиш пропадёт:\n$list${plan.entries.length > 15 ? '\n…' : ''}',
        '«${profile.name}» таразасында бул баскычтар КАЙРА ЖАЗЫЛАТ — мурунку дайындоо жок болот:\n$list${plan.entries.length > 15 ? '\n…' : ''}',
        '«${profile.name}» tarozisida bu tugmalar QAYTA YOZILADI — oldingi tayinlash yo‘qoladi:\n$list${plan.entries.length > 15 ? '\n…' : ''}',
        'On the scale “${profile.name}” these keys will be OVERWRITTEN — the previous assignment is lost:\n$list${plan.entries.length > 15 ? '\n…' : ''}',
        '«${profile.name}» tartısında bu tuşlar ÜZERİNE YAZILACAK — önceki atama kaybolur:\n$list${plan.entries.length > 15 ? '\n…' : ''}',
      ),
      ok: context.t5('Записать', 'Жазуу', 'Yozish', 'Write', 'Yaz'),
    );
    if (!ok || !mounted) return;
    setState(() {
      _busy = true;
      _result = null;
    });
    await widget.save(profile);
    final r = await widget.erase.writeHotkeys(profile, plan.entries);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _profile = profile;
      _result = r.ok
          ? context.t5('Записано клавиш: ${r.written.length}.', 'Жазылган баскычтар: ${r.written.length}.', 'Yozilgan tugmalar: ${r.written.length}.', 'Keys written: ${r.written.length}.', 'Yazılan tuş: ${r.written.length}.')
          : context.t5('Записано: ${r.written.length}. Остановились на клавише ${r.failedKey} (${r.error}) — остальные не тронуты.', 'Жазылды: ${r.written.length}. ${r.failedKey}-баскычта токтоду (${r.error}) — калгандары тийилген жок.', 'Yozildi: ${r.written.length}. ${r.failedKey}-tugmada to‘xtadi (${r.error}) — qolganlariga tegilmadi.', 'Written: ${r.written.length}. Stopped at key ${r.failedKey} (${r.error}) — the rest are untouched.', 'Yazıldı: ${r.written.length}. ${r.failedKey}. tuşta durdu (${r.error}) — kalanlara dokunulmadı.');
    });
  }

  @override
  Widget build(BuildContext context) {
    final p = _profile;
    final items = (p?.sent.entries.toList() ?? <MapEntry<String, ScaleSentPlu>>[])..sort((a, b) => a.value.plu.compareTo(b.value.plu));
    return Scaffold(
      appBar: ScreenTitle(context.t5('Клавиши весов', 'Тараза баскычтары', 'Tarozi tugmalari', 'Scale keys', 'Tartı tuşları'), subtitle: p?.name),
      bottomNavigationBar: p == null
          ? null
          : SafeArea(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 10),
                child: Row(
                  children: [
                    Expanded(child: OutlinedButton(key: const Key('scalesKeysSave'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: _busy ? null : _saveKeys, child: Text(context.t5('Сохранить', 'Сактоо', 'Saqlash', 'Save', 'Kaydet'), maxLines: 1, overflow: TextOverflow.ellipsis))),
                    const SizedBox(width: 10),
                    Expanded(child: FilledButton(key: const Key('scalesKeysWrite'), style: FilledButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: _busy ? null : _write, child: Text(context.t5('Записать…', 'Жазуу…', 'Yozish…', 'Write…', 'Yaz…'), maxLines: 1, overflow: TextOverflow.ellipsis))),
                  ],
                ),
              ),
            ),
      body: SafeArea(
        top: false,
        child: p == null
            ? const Center(child: CircularProgressIndicator())
            : MaxWidthBody(
                maxWidth: 640,
                child: ListView(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
                  children: [
                    Text(
                      context.t5(
                        'Клавиша быстрого доступа вызывает товар по PLU. Назначить можно товарам, которые весы уже приняли. «Записать» перезаписывает назначение клавиш на весах — после подтверждения со списком.',
                        'Тез жетүү баскычы товарды PLU боюнча чакырат. Таразага кабыл алынган товарларга берүүгө болот. «Жазуу» таразадагы баскыч дайындоосун кайра жазат — тизме менен ырастагандан кийин.',
                        'Tez kirish tugmasi tovarni PLU bo‘yicha chaqiradi. Tarozi qabul qilgan tovarlarga berish mumkin. «Yozish» tarozidagi tugma tayinlashni qayta yozadi — ro‘yxat bilan tasdiqlagandan keyin.',
                        'A quick-access key calls a product by PLU. You can assign keys to products the scale has already accepted. “Write” overwrites the key assignment on the scale — after a confirmation with a list.',
                        'Hızlı erişim tuşu ürünü PLU ile çağırır. Tartının kabul ettiği ürünlere atanabilir. «Yaz» tartıdaki tuş atamasının üzerine yazar — listeyle onaydan sonra.',
                      ),
                      style: TextStyle(color: context.pal.textSoft, fontSize: 13, height: 1.35),
                    ),
                    const SizedBox(height: 10),
                    if (items.isEmpty)
                      Text(context.t5('На весы пока ничего не отправлено.', 'Таразага азырынча эч нерсе жөнөтүлгөн жок.', 'Taroziga hozircha hech narsa yuborilmagan.', 'Nothing has been sent to the scale yet.', 'Tartıya henüz bir şey gönderilmedi.'), style: const TextStyle(fontWeight: FontWeight.w700)),
                    for (final e in items)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 10),
                        child: Row(
                          children: [
                            Expanded(child: Text('PLU ${e.value.plu} — ${_name(e.value.name)}', maxLines: 2, overflow: TextOverflow.ellipsis)),
                            const SizedBox(width: 10),
                            SizedBox(
                              width: 96,
                              child: TextField(
                                key: Key('scalesKey_${e.key}'),
                                controller: _fields[e.key],
                                keyboardType: TextInputType.number,
                                inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(3)],
                                decoration: InputDecoration(labelText: context.t5('Клавиша', 'Баскыч', 'Tugma', 'Key', 'Tuş'), isDense: true),
                              ),
                            ),
                          ],
                        ),
                      ),
                    if (_error != null) Padding(padding: const EdgeInsets.only(top: 6), child: Text(_error!, key: const Key('scalesKeysError'), style: TextStyle(color: context.pal.danger, fontSize: 13))),
                    if (_result != null) Padding(padding: const EdgeInsets.only(top: 6), child: Text(_result!, key: const Key('scalesKeysResult'), style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13.5))),
                  ],
                ),
              ),
      ),
    );
  }
}

/// Журнал: действие подтверждено человеком (для разбора, что и когда уходило на весы).
void logConfirmedAction(ScaleProfile p, String text) => ScaleExchangeLog.add(p.ip, p.port, '--', text);
