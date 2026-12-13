import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/hw/camera_scan_rules.dart';
import '../../core/hw/hw_scanner.dart';
import '../../core/hw/sunmi_camera.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';

// 2026-12-13 («Скан sunmi не работает», T2 Mini): настройка «Встроенный сканер Sunmi» — окно SCAN под табло это USB-камера, она работает как постоянный
// сканер на экране продажи. Строка в «Профиле» (только на аппарате Sunmi) и экран проверки: живая картинка камеры, список камер, поворот/зеркало, последний
// код, кадров в секунду и «Скопировать сведения» — их владелец присылает, если сканер не заработал. Саму камеру ведёт lib/core/hw/sunmi_camera.dart.

String sunmiScannerStatusText(BuildContext c, SunmiCamStatus? st, {required bool enabled}) {
  if (!enabled) return c.t5('Выключен', 'Өчүк', "O'chiq", 'Off', 'Kapalı');
  if (st == null) return c.t5('Включён', 'Күйгүзүлгөн', 'Yoqilgan', 'On', 'Açık');
  switch (st.state) {
    case 'ok':
      return c.t5('Камера работает', 'Камера иштеп жатат', 'Kamera ishlayapti', 'The camera is working', 'Kamera çalışıyor');
    case 'opening':
      return c.t5('Камера подключается…', 'Камера туташууда…', 'Kamera ulanmoqda…', 'The camera is connecting…', 'Kamera bağlanıyor…');
    case 'noPermission':
      return c.t5('Нет разрешения на камеру', 'Камерага уруксат жок', "Kameraga ruxsat yo'q", 'No camera permission', 'Kamera izni yok');
    case 'noCamera':
      return c.t5('Камера не найдена', 'Камера табылган жок', 'Kamera topilmadi', 'Camera not found', 'Kamera bulunamadı');
    case 'busy':
      return c.t5('Камера занята', 'Камера бош эмес', 'Kamera band', 'The camera is busy', 'Kamera meşgul');
    case 'noFrames':
      return c.t5('Камера не присылает картинку', 'Камера сүрөт жөнөтпөйт', 'Kamera tasvir yubormayapti', 'The camera sends no picture', 'Kamera görüntü göndermiyor');
    case 'error':
      return c.t5('Сбой камеры', 'Камера бузулду', 'Kamera xatosi', 'Camera error', 'Kamera hatası');
    default:
      return c.t5('Ожидание (экран продажи закрыт)', 'Күтүүдө (сатуу экраны жабык)', "Kutish (sotuv ekrani yopiq)", 'Idle (the sale screen is closed)', 'Beklemede (satış ekranı kapalı)');
  }
}

/// Строка «Встроенный сканер Sunmi» для «Профиля»: только на аппарате Sunmi (иначе пусто).
class SunmiScannerTile extends ConsumerStatefulWidget {
  const SunmiScannerTile({super.key});

  @override
  ConsumerState<SunmiScannerTile> createState() => _SunmiScannerTileState();
}

class _SunmiScannerTileState extends ConsumerState<SunmiScannerTile> {
  SunmiCamSettings? _s;

  @override
  void initState() {
    super.initState();
    unawaited(_load());
  }

  Future<void> _load() async {
    SunmiCamSettings? s;
    try {
      s = await SunmiCam.load(ref.read(databaseProvider));
    } catch (_) {
      s = null;
    }
    if (mounted && s != null) setState(() => _s = s);
  }

  @override
  Widget build(BuildContext context) {
    final s = _s;
    if (s == null) return const SizedBox.shrink();
    final pal = context.pal;
    return ListTile(
      key: const Key('sunmiScannerTile'),
      leading: Container(
        width: 36,
        height: 36,
        decoration: BoxDecoration(color: pal.window, borderRadius: BorderRadius.circular(10)),
        child: const Icon(Icons.center_focus_strong_rounded, size: 20),
      ),
      title: Text(
        context.t5('Встроенный сканер Sunmi', 'Sunmi орнотулган сканери', "Sunmi o'rnatilgan skaneri", 'Sunmi built-in scanner', 'Sunmi dahili tarayıcı'),
        style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5),
      ),
      subtitle: Text(sunmiScannerStatusText(context, null, enabled: s.enabled), style: TextStyle(fontSize: 12, color: pal.textSoft)),
      trailing: const Icon(Icons.chevron_right_rounded),
      onTap: () async {
        await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const SunmiScannerScreen()));
        if (mounted) unawaited(_load());
      },
    );
  }
}

class SunmiScannerScreen extends ConsumerStatefulWidget {
  const SunmiScannerScreen({super.key});

  @override
  ConsumerState<SunmiScannerScreen> createState() => _SunmiScannerScreenState();
}

class _SunmiScannerScreenState extends ConsumerState<SunmiScannerScreen> {
  SunmiCamInfo? _info;
  SunmiCamSettings _s = const SunmiCamSettings(enabled: true);
  SunmiCamStatus? _st;
  int? _texture;
  String _accepted = '';
  bool _ready = false;
  bool _used = false;
  Timer? _tick;
  StreamSubscription<String>? _sub;

  @override
  void initState() {
    super.initState();
    unawaited(_init());
  }

  Future<void> _init() async {
    final info = await SunmiCam.info();
    SunmiCamSettings? s;
    try {
      s = await SunmiCam.load(ref.read(databaseProvider));
    } catch (_) {
      s = null;
    }
    if (!mounted) return;
    setState(() {
      _info = info;
      if (s != null) _s = s;
      _ready = true;
    });
    if (info == null || !info.isSunmi) return;
    // проверка: камера нужна этому экрану, что бы ни стояло под ним
    HwScanner.start();
    _sub = HwScanner.codes.listen((c) {
      if (mounted) setState(() => _accepted = c);
    });
    SunmiCam.setForced(true);
    _used = true;
    await SunmiCam.addUser(this, _s);
    final t = await SunmiCam.attachPreview();
    if (mounted) setState(() => _texture = t);
    _tick = Timer.periodic(const Duration(seconds: 1), (_) => _poll());
    unawaited(_poll());
  }

  Future<void> _poll() async {
    final st = await SunmiCam.status();
    if (mounted && st != null) setState(() => _st = st);
  }

  @override
  void dispose() {
    _tick?.cancel();
    _sub?.cancel();
    if (_used) {
      unawaited(SunmiCam.detachPreview());
      SunmiCam.setForced(false);
      unawaited(SunmiCam.removeUser(this));
    }
    super.dispose();
  }

  Future<void> _apply(SunmiCamSettings s) async {
    setState(() => _s = s);
    await SunmiCam.save(ref.read(databaseProvider), s);
    if (_used) await SunmiCam.addUser(this, s); // сменилась камера или зеркало — Kotlin переоткроет
  }

  Future<void> _copy() async {
    final text = SunmiCam.report(info: _info, status: _st, settings: _s, lastAccepted: _accepted);
    await Clipboard.setData(ClipboardData(text: text));
    if (!mounted) return;
    toast(
      context,
      context.t5(
        'Сведения скопированы. Вставьте их в сообщение разработчику',
        'Маалыматтар көчүрүлдү. Аларды иштеп чыгуучуга билдирүүгө чаптаңыз',
        "Ma'lumotlar nusxalandi. Ularni dasturchiga xabarga qo'ying",
        'Details copied. Paste them into a message to the developer',
        'Bilgiler kopyalandı. Geliştiriciye mesajınıza yapıştırın',
      ),
    );
  }

  Future<void> _sunmiScreen() async {
    try {
      final n = await SunmiCam.scanWithSunmiScreen();
      if (!mounted || n > 0) return;
      toast(context, context.t5('Код не прочитан', 'Код окулган жок', "Kod o'qilmadi", 'No code read', 'Kod okunamadı'));
    } on PlatformException catch (_) {
      if (!mounted) return;
      toast(
        context,
        context.t5('На этом аппарате нет экрана сканера Sunmi', 'Бул аппаратта Sunmi сканер экраны жок', "Bu qurilmada Sunmi skaner ekrani yo'q", 'This device has no Sunmi scanner screen', 'Bu cihazda Sunmi tarayıcı ekranı yok'),
        error: true,
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    final title = context.t5('Встроенный сканер Sunmi', 'Sunmi орнотулган сканери', "Sunmi o'rnatilgan skaneri", 'Sunmi built-in scanner', 'Sunmi dahili tarayıcı');
    final info = _info;
    if (!_ready || info == null || !info.isSunmi) {
      return Scaffold(
        appBar: ScreenTitle(title),
        body: Center(
          child: _ready
              ? Padding(
                  padding: const EdgeInsets.all(24),
                  child: Text(
                    context.t5('Только на терминалах Sunmi', 'Sunmi терминалдарында гана', 'Faqat Sunmi terminallarida', 'Only on Sunmi terminals', 'Yalnızca Sunmi terminallerinde'),
                    style: TextStyle(color: pal.textSoft),
                  ),
                )
              : const CircularProgressIndicator(),
        ),
      );
    }
    final st = _st;
    final label = TextStyle(fontSize: 12, color: pal.textSoft);
    return Scaffold(
      appBar: ScreenTitle(title),
      body: MaxWidthBody(
        child: ListView(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 16),
          children: [
            Panel(
              padding: EdgeInsets.zero,
              child: SwitchListTile(
                key: const Key('sunmiScannerSwitch'),
                value: _s.enabled,
                onChanged: (v) => _apply(_s.copyWith(enabled: v)),
                title: Text(
                  context.t5('Камера окна SCAN как сканер', 'SCAN терезесинин камерасы сканер катары', "SCAN oynasi kamerasi skaner sifatida", 'The SCAN window camera as a scanner', 'SCAN penceresi kamerası tarayıcı olarak'),
                  style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5),
                ),
                subtitle: Text(
                  context.t5(
                    'Поднесите товар к окну SCAN под табло — он сам попадёт в чек, без нажатий',
                    'Товарды табло астындагы SCAN терезесине жакындатыңыз — ал өзү чекке түшөт, басуусуз',
                    "Tovarni tablo ostidagi SCAN oynasiga yaqinlashtiring — u o'zi chekka tushadi, bosishsiz",
                    'Hold the item to the SCAN window under the display — it goes into the receipt by itself, no taps',
                    'Ürünü ekranın altındaki SCAN penceresine tutun — dokunmadan fişe kendisi girer',
                  ),
                  style: label,
                ),
              ),
            ),
            const SizedBox(height: 12),
            Panel(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(context.t5('Что видит камера', 'Камера эмнени көрөт', "Kamera nimani ko'radi", 'What the camera sees', 'Kamera ne görüyor'), style: label),
                  const SizedBox(height: 8),
                  _preview(st),
                  const SizedBox(height: 8),
                  Wrap(
                    spacing: 8,
                    runSpacing: 4,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      for (final c in info.cameras)
                        ChoiceChip(
                          key: Key('sunmiCam${c.id}'),
                          label: Text(
                            '${context.t5('Камера', 'Камера', 'Kamera', 'Camera', 'Kamera')} №${c.id} · ${c.facing == 'front' ? context.t5('спереди', 'алдыда', 'old', 'front', 'ön') : context.t5('сзади', 'арты', 'orqa', 'back', 'arka')}',
                          ),
                          selected: (_s.cameraId < 0 ? 0 : _s.cameraId) == c.id,
                          onSelected: (_) => _apply(_s.copyWith(cameraId: c.id)),
                        ),
                      OutlinedButton.icon(
                        key: const Key('sunmiRotate'),
                        onPressed: () => _apply(_s.copyWith(rotation: (_s.rotation + 90) % 360)),
                        icon: const Icon(Icons.rotate_90_degrees_cw_rounded, size: 18),
                        label: Text('${context.t5('Поворот', 'Буруу', 'Burish', 'Rotate', 'Döndür')} ${_s.rotation}°'),
                      ),
                      FilterChip(
                        key: const Key('sunmiMirror'),
                        label: Text(context.t5('Зеркало', 'Күзгү', "Ko'zgu", 'Mirror', 'Ayna')),
                        selected: _s.mirror,
                        onSelected: (v) => _apply(_s.copyWith(mirror: v)),
                      ),
                    ],
                  ),
                ],
              ),
            ),
            const SizedBox(height: 12),
            Panel(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(context.t5('Состояние', 'Абалы', 'Holati', 'Status', 'Durum'), style: label),
                  const SizedBox(height: 4),
                  Text(sunmiScannerStatusText(context, st, enabled: true), key: const Key('sunmiScannerStatus'), style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600)),
                  if (st != null) ...[
                    const SizedBox(height: 8),
                    _line(context.t5('Кадр', 'Кадр', 'Kadr', 'Frame', 'Kare'), st.width == 0 ? '—' : '${st.width}×${st.height}, ${context.t5('камера', 'камера', 'kamera', 'camera', 'kamera')} №${st.cameraId}'),
                    _line(
                      context.t5('Кадров в секунду', 'Секундасына кадр', 'Soniyasiga kadr', 'Frames per second', 'Saniyede kare'),
                      '${st.camFps.toStringAsFixed(1)} / ${context.t5('разбор', 'талдоо', 'tahlil', 'decode', 'çözme')} ${st.decodeFps.toStringAsFixed(1)}',
                    ),
                    _line(
                      context.t5('Последний код', 'Акыркы код', 'Oxirgi kod', 'Last code', 'Son kod'),
                      st.lastCode.isEmpty ? '—' : '${st.lastCode} (${CamFormat.name(st.lastFormat)}, ${(st.lastAgoMs / 1000).toStringAsFixed(1)} ${context.t5('с назад', 'с мурун', 's oldin', 's ago', 'sn önce')})',
                    ),
                    _line(context.t5('Принят в чек', 'Чекке кабыл алынды', 'Chekka qabul qilindi', 'Accepted into the receipt', 'Fişe alındı'), _accepted.isEmpty ? '—' : _accepted),
                    _line(context.t5('Переподключений', 'Кайра туташуулар', 'Qayta ulanishlar', 'Reconnects', 'Yeniden bağlanma'), '${st.reconnects}'),
                  ],
                  const SizedBox(height: 12),
                  if (st != null && !st.permission) ...[
                    SizedBox(
                      width: double.infinity,
                      child: FilledButton.tonal(
                        key: const Key('sunmiPermission'),
                        onPressed: () async {
                          await SunmiCam.requestPermission();
                          await SunmiCam.openAppSettings();
                        },
                        child: Text(context.t5('Разрешить камеру', 'Камерага уруксат берүү', 'Kameraga ruxsat berish', 'Allow the camera', 'Kameraya izin ver')),
                      ),
                    ),
                    const SizedBox(height: 8),
                  ],
                  SizedBox(
                    width: double.infinity,
                    child: FilledButton.tonal(
                      key: const Key('sunmiCopy'),
                      onPressed: _copy,
                      child: Text(context.t5('Скопировать сведения', 'Маалыматты көчүрүү', "Ma'lumotni nusxalash", 'Copy details', 'Bilgileri kopyala')),
                    ),
                  ),
                  if (info.sunmiScanner) ...[
                    const SizedBox(height: 8),
                    SizedBox(
                      width: double.infinity,
                      child: OutlinedButton(
                        key: const Key('sunmiScreenScan'),
                        onPressed: _sunmiScreen,
                        child: Text(context.t5('Сканировать (экран Sunmi)', 'Сканерлөө (Sunmi экраны)', 'Skanerlash (Sunmi ekrani)', 'Scan (Sunmi screen)', 'Tara (Sunmi ekranı)')),
                      ),
                    ),
                  ],
                ],
              ),
            ),
            const SizedBox(height: 12),
            Text(
              context.t5(
                'Кабель к компьютеру отключает сканер, USB-порты и LAN на T2 Mini. Для проверки работайте без этого кабеля.',
                'Компьютерге кабель T2 Mini\'де сканерди, USB-порттор менен LAN\'ды өчүрөт. Текшерүүдө бул кабелсиз иштеңиз.',
                "Kompyuterga kabel T2 Mini'da skaner, USB-portlar va LAN'ni o'chiradi. Tekshirishda bu kabelsiz ishlang.",
                'A cable to a computer turns off the scanner, USB ports and LAN on the T2 Mini. Test without that cable.',
                'Bilgisayara kablo T2 Mini\'de tarayıcıyı, USB portlarını ve LAN\'ı kapatır. Denerken bu kablo olmadan çalışın.',
              ),
              style: label,
            ),
          ],
        ),
      ),
    );
  }

  Widget _line(String k, String v) => Padding(
    padding: const EdgeInsets.only(bottom: 2),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SizedBox(width: 150, child: Text(k, style: TextStyle(fontSize: 12.5, color: context.pal.textSoft))),
        Expanded(child: Text(v, style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600))),
      ],
    ),
  );

  Widget _preview(SunmiCamStatus? st) {
    final t = _texture;
    final w = (st?.width ?? 0) > 0 ? st!.width.toDouble() : 640.0;
    final h = (st?.height ?? 0) > 0 ? st!.height.toDouble() : 480.0;
    final turns = (_s.rotation ~/ 90) % 4;
    final ratio = turns.isOdd ? h / w : w / h;
    Widget inner = t == null || st == null || !st.ok
        ? Center(child: Text(sunmiScannerStatusText(context, st, enabled: true), style: const TextStyle(color: Colors.white70, fontSize: 13), textAlign: TextAlign.center))
        : RotatedBox(
            quarterTurns: turns,
            child: Transform.flip(flipX: _s.mirror, child: AspectRatio(aspectRatio: w / h, child: Texture(textureId: t))),
          );
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxHeight: 260),
        child: AspectRatio(
          aspectRatio: ratio,
          child: ClipRRect(borderRadius: BorderRadius.circular(10), child: ColoredBox(color: Colors.black, child: inner)),
        ),
      ),
    );
  }
}
