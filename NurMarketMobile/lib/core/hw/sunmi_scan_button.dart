import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../providers.dart';
import '../theme/tokens.dart';
import '../util/route_top.dart';
import '../util/ui.dart';
import 'sunmi_camera.dart';

/// 2026-12-13 («Скан sunmi не работает», T2 Mini): кнопка «Сканировать» на экране продажи — запасной путь через штатный экран сканера Sunmi
/// (com.sunmi.sunmiqrcodescanner). Видна только на аппарате Sunmi, где этот экран установлен. Пока камера-сканер включена, раз в 3 секунды
/// спрашивает её состояние: если камера не работает (нет разрешения, не найдена, занята) — один раз показывает понятную подсказку,
/// а на кнопке появляется оранжевая точка.
class SunmiScanButton extends ConsumerStatefulWidget {
  const SunmiScanButton({super.key});

  @override
  ConsumerState<SunmiScanButton> createState() => _SunmiScanButtonState();
}

class _SunmiScanButtonState extends ConsumerState<SunmiScanButton> {
  SunmiCamInfo? _info;
  bool _camOn = false;
  bool _problem = false;
  String? _hinted;
  Timer? _tick;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    unawaited(_init());
  }

  Future<void> _init() async {
    final info = await SunmiCam.info();
    if (!mounted || info == null || !info.isSunmi) return;
    SunmiCamSettings? s;
    try {
      s = await SunmiCam.load(ref.read(databaseProvider));
    } catch (_) {
      s = null;
    }
    if (!mounted) return;
    setState(() {
      _info = info;
      _camOn = s?.enabled ?? false;
    });
    if (_camOn) _tick = Timer.periodic(const Duration(seconds: 3), (_) => _poll());
  }

  @override
  void dispose() {
    _tick?.cancel();
    super.dispose();
  }

  Future<void> _poll() async {
    final st = await SunmiCam.status();
    if (!mounted || st == null) return;
    // «пауза» (поверх экрана продажи другой экран) и «выключено» — не сбой
    final problem = st.problem && !st.held;
    if (problem != _problem) setState(() => _problem = problem);
    // 2026-12-13 (T2 Mini): подсказка — один раз, только на самой продаже и когда не помог ни один из четырёх способов запуска камеры;
    // промежуточное «открывается» её не сбрасывает (раньше выскакивала заново при каждой попытке и поверх других экранов)
    final giveUp = problem && (st.reconnects >= 4 || st.state == 'noPermission' || st.state == 'noCamera');
    if (giveUp && _hinted != st.state && routeOnTop(context)) {
      _hinted = st.state;
      toast(context, _hint(context, st), error: true);
    } else if (st.ok) {
      _hinted = null;
    }
  }

  static String _hint(BuildContext c, SunmiCamStatus st) {
    if (st.state == 'noPermission') {
      return c.t5(
        'Камера сканера не работает: нет разрешения. Разрешите камеру для NurCRM в настройках аппарата или нажмите «Сканировать»',
        'Сканер камерасы иштебей жатат: уруксат жок. Аппараттын жөндөөлөрүндө NurCRM үчүн камерага уруксат бериңиз же «Сканерлөө» баскычын басыңыз',
        "Skaner kamerasi ishlamayapti: ruxsat yo'q. Qurilma sozlamalarida NurCRM uchun kameraga ruxsat bering yoki «Skanerlash» tugmasini bosing",
        'The scanner camera is not working: no permission. Allow the camera for NurCRM in the device settings or press "Scan"',
        'Tarayıcı kamerası çalışmıyor: izin yok. Cihaz ayarlarında NurCRM için kameraya izin verin veya «Tara» düğmesine basın',
      );
    }
    if (st.state == 'noCamera') {
      return c.t5(
        'Камера сканера не найдена. Кабель к компьютеру отключает сканер, USB-порты и LAN на T2 Mini — отсоедините его. Или нажмите «Сканировать»',
        'Сканер камерасы табылган жок. Компьютерге кабель T2 Mini\'де сканерди, USB-порттор менен LAN\'ды өчүрөт — аны ажыратыңыз. Же «Сканерлөө» баскычын басыңыз',
        "Skaner kamerasi topilmadi. Kompyuterga kabel T2 Mini'da skaner, USB-portlar va LAN'ni o'chiradi — uni ajrating. Yoki «Skanerlash» tugmasini bosing",
        'The scanner camera was not found. A cable to a computer turns off the scanner, USB ports and LAN on the T2 Mini — unplug it. Or press "Scan"',
        'Tarayıcı kamerası bulunamadı. Bilgisayara kablo T2 Mini\'de tarayıcıyı, USB portlarını ve LAN\'ı kapatır — çıkarın. Veya «Tara» düğmesine basın',
      );
    }
    return c.t5(
      'Камера сканера занята или не отвечает. Подключаемся заново. Можно нажать «Сканировать»',
      'Сканер камерасы бош эмес же жооп бербей жатат. Кайра туташып жатабыз. «Сканерлөө» баскычын басса болот',
      "Skaner kamerasi band yoki javob bermayapti. Qayta ulanmoqdamiz. «Skanerlash» tugmasini bosish mumkin",
      'The scanner camera is busy or not responding. Reconnecting. You can press "Scan"',
      'Tarayıcı kamerası meşgul veya yanıt vermiyor. Yeniden bağlanılıyor. «Tara» düğmesine basabilirsiniz',
    );
  }

  Future<void> _scan() async {
    if (_busy) return;
    _busy = true;
    try {
      await SunmiCam.scanWithSunmiScreen();
    } on PlatformException catch (e) {
      if (!mounted) return;
      toast(
        context,
        e.code == 'noSunmiScanner'
            ? context.t5(
                'На этом аппарате нет экрана сканера Sunmi',
                'Бул аппаратта Sunmi сканер экраны жок',
                "Bu qurilmada Sunmi skaner ekrani yo'q",
                'This device has no Sunmi scanner screen',
                'Bu cihazda Sunmi tarayıcı ekranı yok',
              )
            : context.t5('Не получилось открыть сканер Sunmi', 'Sunmi сканерин ачуу мүмкүн болгон жок', "Sunmi skanerini ochib bo'lmadi", 'Could not open the Sunmi scanner', 'Sunmi tarayıcısı açılamadı'),
        error: true,
      );
    } finally {
      _busy = false;
    }
  }

  @override
  Widget build(BuildContext context) {
    final info = _info;
    if (info == null || !info.sunmiScanner) return const SizedBox.shrink();
    final p = context.pal;
    final label = context.t5('Сканировать', 'Сканерлөө', 'Skanerlash', 'Scan', 'Tara');
    return Padding(
      padding: const EdgeInsets.only(left: 8),
      child: Material(
        color: p.heroBg,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12), side: BorderSide(color: p.heroBorder)),
        child: InkWell(
          key: const Key('sunmiScanButton'),
          borderRadius: BorderRadius.circular(12),
          onTap: _scan,
          child: Tooltip(
            message: label,
            child: SizedBox(
              width: 48,
              height: 48,
              child: Stack(
                alignment: Alignment.center,
                children: [
                  const Icon(Icons.center_focus_strong_rounded, color: T.accent),
                  if (_problem) Positioned(right: 10, top: 10, child: Container(width: 9, height: 9, decoration: BoxDecoration(color: p.warn, shape: BoxShape.circle))),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
