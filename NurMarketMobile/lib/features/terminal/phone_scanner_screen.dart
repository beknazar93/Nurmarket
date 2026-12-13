import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:qr_flutter/qr_flutter.dart';

import '../../core/link/phone_link_pairing.dart';
import '../../core/link/phone_scanner_gate.dart';
import '../../core/link/phone_scanner_host.dart';
import '../../core/mode/mode_provider.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/ui.dart';

// 2026-12-13 (просьба владельца «добавь возможность подключить телефон как сканер», режим кассы на терминале Sunmi): экран «Телефон как сканер» —
// включение приёма, QR сопряжения (5 минут, ключ только внутри QR, текстом не показывается), список подключённых телефонов с «Отключить», состояние
// и подсказка «телефон и терминал — в одной сети». Само приёмное устройство — core/link/phone_scanner_host.dart (сервер PhoneLink v1).
// Тариф и роль — PhoneScannerGate (как «Касса Плюс» в кассе ПК и ScalesGate): включает владелец и администратор, цена только с сервера.
// Вход: пункт «☰» режима кассы и строка в Профиле (только на устройстве в режиме кассы). Маршрут /phone-scanner.

class PhoneScannerScreen extends ConsumerStatefulWidget {
  /// Для тестов: подставной узел вместо общего.
  final PhoneScannerHost? host;
  const PhoneScannerScreen({super.key, this.host});

  @override
  ConsumerState<PhoneScannerScreen> createState() => _PhoneScannerScreenState();
}

class _PhoneScannerScreenState extends ConsumerState<PhoneScannerScreen> {
  PhoneScannerHost get host => widget.host ?? PhoneScannerHost.instance;
  Timer? _tick;
  bool _busy = false;

  String get _owner => OutboxMeta.ownerOf(ref.read(sessionProvider));

  @override
  void initState() {
    super.initState();
    unawaited(host.pairing.ensureLoaded());
    // обратный отсчёт окна сопряжения и «подключён» перерисовываются раз в секунду, пока окно открыто
    _tick = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted && (host.pairing.hasPending || host.pairing.pendingExpired || host.pairing.lastPairedAt != null)) setState(() {});
    });
    unawaited(
      FuncModules.refreshIfStale(ref.read(apiProvider), ref.read(databaseProvider), _owner).then((_) {
        if (mounted) setState(() {});
      }),
    );
  }

  @override
  void dispose() {
    _tick?.cancel();
    if (host.pairing.hasPending) scheduleMicrotask(host.cancelPairing); // ушли с экрана — окно сопряжения закрыто (не во время разборки дерева)
    super.dispose();
  }

  Future<void> _goMarketplace() async {
    await context.push('/admin/marketplace?module=${PhoneScannerGate.moduleId}');
    if (!mounted) return;
    await FuncModules.refresh(ref.read(apiProvider), ref.read(databaseProvider), _owner);
    if (mounted) setState(() {});
  }

  Future<void> _setEnabled(bool on) async {
    await host.setEnabled(on);
    if (mounted) setState(() {});
  }

  Future<void> _pair() async {
    if (_busy) return;
    setState(() => _busy = true);
    try {
      final ok = await host.beginPairing();
      if (!ok && mounted) {
        toast(
          context,
          context.t5(
            'Приём не работает: проверьте условия под переключателем',
            'Кабыл алуу иштебей жатат: которгучтун астындагы шарттарды текшериңиз',
            'Qabul ishlamayapti: tugma ostidagi shartlarni tekshiring',
            'Receiving is not running: check the conditions under the switch',
            'Alma çalışmıyor: anahtarın altındaki koşulları kontrol edin',
          ),
          error: true,
        );
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _revoke(PhoneLinkPhone p) async {
    final name = p.name.isEmpty ? _phoneWord(context) : p.name;
    final yes = await confirmAsk(
      context,
      title: context.t5('Отключить телефон?', 'Телефонду өчүрөбүзбү?', 'Telefonni uzamizmi?', 'Disconnect the phone?', 'Telefon bağlantısı kesilsin mi?'),
      message: context.t5(
        '«$name» больше не сможет отправлять коды на терминал. Подключить его можно заново по QR.',
        '«$name» терминалга код жөнөтө албай калат. Аны QR аркылуу кайра туташтырууга болот.',
        '«$name» terminalga kod yubora olmaydi. Uni QR orqali qayta ulash mumkin.',
        '“$name” will no longer send codes to the terminal. You can connect it again by QR.',
        '«$name» artık terminale kod gönderemez. QR ile yeniden bağlanabilir.',
      ),
      ok: context.t5('Отключить', 'Өчүрүү', 'Uzish', 'Disconnect', 'Bağlantıyı kes'),
    );
    if (yes && mounted) await host.pairing.revoke(p.id);
  }

  Future<void> _revokeAll() async {
    final yes = await confirmAsk(
      context,
      title: context.t5('Отключить все телефоны?', 'Бардык телефондорду өчүрөбүзбү?', 'Barcha telefonlarni uzamizmi?', 'Disconnect all phones?', 'Tüm telefonların bağlantısı kesilsin mi?'),
      ok: context.t5('Отключить все', 'Баарын өчүрүү', 'Hammasini uzish', 'Disconnect all', 'Hepsini kes'),
    );
    if (yes && mounted) await host.pairing.revokeAll();
  }

  static String _phoneWord(BuildContext c) => c.t5('Телефон', 'Телефон', 'Telefon', 'Phone', 'Telefon');

  // ------------------------------------------------------------------ вид

  @override
  Widget build(BuildContext context) {
    final session = ref.watch(sessionProvider);
    final plan = ref.watch(planInfoProvider);
    final modules = FuncModules.snapshot;
    final access = PhoneScannerGate.access(session: session, plan: plan, modules: modules);
    return Scaffold(
      appBar: ScreenTitle(
        context.t5('Телефон как сканер', 'Телефон сканер катары', 'Telefon skaner sifatida', 'Phone as a scanner', 'Tarayıcı olarak telefon'),
        subtitle: context.t5(
          'Камера телефона сканирует штрихкоды в чек терминала',
          'Телефондун камерасы штрих-коддорду терминалдын чегине сканерлейт',
          'Telefon kamerasi shtrix-kodlarni terminal chekiga skanerlaydi',
          'The phone camera scans barcodes into the terminal receipt',
          'Telefon kamerası barkodları terminal fişine tarar',
        ),
      ),
      body: SafeArea(
        top: false,
        child: switch (access) {
          PhoneScannerAccess.noRole => _centerInfo(
            Icons.lock_outline_rounded,
            context.t5(
              'Подключать телефоны к терминалу могут владелец и администратор.',
              'Телефондорду терминалга ээси жана администратор туташтырат.',
              'Telefonlarni terminalga egasi va administrator ulaydi.',
              'Connecting phones to the terminal is for the owner and the administrator.',
              'Telefonları terminale sahip ve yönetici bağlar.',
            ),
          ),
          PhoneScannerAccess.needsModule => _locked(),
          PhoneScannerAccess.open => ListenableBuilder(listenable: host, builder: (c, _) => _body(c)),
        },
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

  String _priceLine(double? price) {
    if (price == null) {
      return context.t5('Цену покажет Маркетплейс (с сервера).', 'Баасын Маркетплейс көрсөтөт (серверден).', 'Narxni Marketpleys ko‘rsatadi (serverdan).', 'The price is shown in the Marketplace (from the server).', 'Fiyatı Marketplace gösterir (sunucudan).');
    }
    final text = price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2);
    return context.t5('Цена с сервера: $text сом в месяц.', 'Серверден баасы: айына $text сом.', 'Serverdagi narx: oyiga $text so‘m.', 'Price from the server: $text som per month.', 'Sunucudaki fiyat: ayda $text som.');
  }

  Widget _locked() {
    final modules = FuncModules.snapshot;
    final price = PhoneScannerGate.serverPrice(modules);
    final update = PhoneScannerGate.needsUpdate(modules);
    return MaxWidthBody(
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Panel(
            key: const Key('phoneScannerLocked'),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Icon(Icons.lock_outline_rounded, color: context.pal.warn),
                    const SizedBox(width: 10),
                    Expanded(
                      child: Text(
                        context.t5('Телефон как сканер — модуль «Касса Плюс»', 'Телефон сканер катары — «Касса Плюс» модулу', 'Telefon skaner sifatida — «Kassa Plyus» moduli', 'Phone as a scanner — the “Kassa Plus” module', 'Tarayıcı olarak telefon — «Kasa Plus» modülü'),
                        style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 10),
                Text(
                  context.t5(
                    'На вашем тарифе приём кодов с телефонов подключается отдельно. Сканер терминала и камера самого терминала работают бесплатно.',
                    'Тарифиңизде телефондон код кабыл алуу өзүнчө туташтырылат. Терминалдын сканери жана терминалдын өз камерасы акысыз иштейт.',
                    'Tarifingizda telefonlardan kod qabul qilish alohida ulanadi. Terminal skaneri va terminalning o‘z kamerasi bepul ishlaydi.',
                    'On your plan receiving codes from phones is connected separately. The terminal scanner and its own camera work for free.',
                    'Tarifenizde telefonlardan kod alma ayrıca bağlanır. Terminal tarayıcısı ve kendi kamerası ücretsiz çalışır.',
                  ),
                  style: const TextStyle(height: 1.35),
                ),
                const SizedBox(height: 8),
                Text(_priceLine(price), style: TextStyle(color: context.pal.textSoft)),
                if (update != null) ...[
                  const SizedBox(height: 8),
                  Text(
                    context.t5('Обновите приложение до версии $update.', 'Колдонмону $update версиясына чейин жаңыртыңыз.', 'Ilovani $update versiyasigacha yangilang.', 'Update the app to version $update.', 'Uygulamayı $update sürümüne güncelleyin.'),
                    style: TextStyle(color: context.pal.danger),
                  ),
                ],
                const SizedBox(height: 14),
                FilledButton(
                  key: const Key('phoneScannerConnect'),
                  style: FilledButton.styleFrom(minimumSize: const Size(160, 48)),
                  onPressed: _goMarketplace,
                  child: Text(context.t5('Подключить', 'Туташтыруу', 'Ulash', 'Connect', 'Bağla')),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }

  Widget _body(BuildContext context) {
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final left = [_statePanel(), const SizedBox(height: 12), _phonesPanel()];
    final right = [_pairPanel()];
    if (wide) {
      return Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Expanded(child: ListView(key: const Key('phoneScannerLeft'), children: left)),
            const SizedBox(width: 16),
            Expanded(child: ListView(key: const Key('phoneScannerRight'), children: right)),
          ],
        ),
      );
    }
    return MaxWidthBody(
      child: ListView(key: const Key('phoneScannerList'), padding: const EdgeInsets.all(16), children: [...left, const SizedBox(height: 12), ...right]),
    );
  }

  String _stateText() {
    switch (host.state) {
      case PhoneScannerState.off:
        return context.t5('Выключено', 'Өчүк', 'O‘chiq', 'Off', 'Kapalı');
      case PhoneScannerState.running:
        return context.t5('Работает · порт ${host.port}', 'Иштеп жатат · порт ${host.port}', 'Ishlayapti · port ${host.port}', 'Running · port ${host.port}', 'Çalışıyor · bağlantı noktası ${host.port}');
      case PhoneScannerState.noPort:
        return context.t5(
          'Не удалось открыть порт: 47830–47839 заняты другой программой',
          'Порт ачылган жок: 47830–47839 башка программа ээлеп турат',
          'Port ochilmadi: 47830–47839 boshqa dastur band qilgan',
          'Could not open a port: 47830–47839 are used by another program',
          'Bağlantı noktası açılamadı: 47830–47839 başka bir program tarafından kullanılıyor',
        );
      case PhoneScannerState.waiting:
        if (!host.gateOpen) {
          return context.t5('Ждёт: тариф не открывает функцию', 'Күтүүдө: тариф функцияны ачпайт', 'Kutmoqda: tarif funksiyani ochmaydi', 'Waiting: the plan does not open the feature', 'Bekliyor: tarife özelliği açmıyor');
        }
        if (!host.foreground) {
          return context.t5('Ждёт: приложение свёрнуто', 'Күтүүдө: колдонмо жыйыштырылган', 'Kutmoqda: ilova yig‘ilgan', 'Waiting: the app is in the background', 'Bekliyor: uygulama arka planda');
        }
        return context.t5('Ждёт: нужен режим кассы на экране', 'Күтүүдө: экранда касса режими керек', 'Kutmoqda: ekranda kassa rejimi kerak', 'Waiting: register mode must be on screen', 'Bekliyor: ekranda kasa modu gerekli');
    }
  }

  Color _stateColor() => switch (host.state) {
    PhoneScannerState.running => context.pal.success,
    PhoneScannerState.noPort => context.pal.danger,
    PhoneScannerState.waiting => context.pal.warn,
    PhoneScannerState.off => context.pal.textSoft,
  };

  static String _kindName(BuildContext c, PhoneAddressKind k) => switch (k) {
    PhoneAddressKind.wifi => 'Wi-Fi',
    PhoneAddressKind.lan => c.t5('кабель (LAN)', 'кабель (LAN)', 'kabel (LAN)', 'cable (LAN)', 'kablo (LAN)'),
    PhoneAddressKind.hotspot => c.t5('точка доступа', 'кирүү чекити', 'kirish nuqtasi', 'hotspot', 'erişim noktası'),
  };

  Widget _statePanel() {
    final pal = context.pal;
    final addr = host.qrAddress;
    final knock = host.lastKnock;
    return Panel(
      key: const Key('phoneScannerState'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  context.t5('Принимать коды с телефонов', 'Телефондордон код кабыл алуу', 'Telefonlardan kod qabul qilish', 'Accept codes from phones', 'Telefonlardan kod kabul et'),
                  style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15),
                ),
              ),
              Switch(key: const Key('phoneScannerSwitch'), value: host.enabled, onChanged: _setEnabled),
            ],
          ),
          const SizedBox(height: 4),
          Row(
            children: [
              Icon(Icons.circle, size: 10, color: _stateColor()),
              const SizedBox(width: 8),
              Expanded(child: Text(_stateText(), key: const Key('phoneScannerStateText'), style: TextStyle(fontWeight: FontWeight.w700, color: _stateColor()))),
            ],
          ),
          const SizedBox(height: 8),
          Text(
            context.t5(
              'Телефон и терминал должны быть в одной сети: Wi-Fi или кабель (LAN). Приём работает, пока приложение открыто в режиме кассы. По умолчанию выключен.',
              'Телефон жана терминал бир тармакта болушу керек: Wi-Fi же кабель (LAN). Кабыл алуу колдонмо касса режиминде ачык турганда иштейт. Демейки боюнча өчүк.',
              'Telefon va terminal bitta tarmoqda bo‘lishi kerak: Wi-Fi yoki kabel (LAN). Qabul ilova kassa rejimida ochiq bo‘lganda ishlaydi. Odatda o‘chiq.',
              'The phone and the terminal must be on one network: Wi-Fi or cable (LAN). Receiving works while the app is open in register mode. Off by default.',
              'Telefon ve terminal aynı ağda olmalı: Wi-Fi veya kablo (LAN). Alma, uygulama kasa modunda açıkken çalışır. Varsayılan olarak kapalı.',
            ),
            style: TextStyle(color: pal.textSoft, height: 1.35, fontSize: 13),
          ),
          if (host.isRunning) ...[
            const SizedBox(height: 8),
            if (addr == null)
              Text(
                context.t5(
                  'Нет сети Wi-Fi или LAN — подключите терминал к сети.',
                  'Wi-Fi же LAN тармагы жок — терминалды тармакка туташтырыңыз.',
                  'Wi-Fi yoki LAN tarmog‘i yo‘q — terminalni tarmoqqa ulang.',
                  'No Wi-Fi or LAN network — connect the terminal to a network.',
                  'Wi-Fi veya LAN ağı yok — terminali bir ağa bağlayın.',
                ),
                key: const Key('phoneScannerNoNet'),
                style: TextStyle(color: pal.danger, fontWeight: FontWeight.w700, fontSize: 13),
              )
            else
              Text(
                '${context.t5('Адрес терминала', 'Терминалдын дареги', 'Terminal manzili', 'Terminal address', 'Terminal adresi')}: ${addr.ip} (${_kindName(context, addr.kind)})',
                key: const Key('phoneScannerAddr'),
                style: TextStyle(color: pal.textSoft, fontSize: 13),
              ),
          ],
          if (knock != null) ...[
            const SizedBox(height: 6),
            Text(
              '${context.t5('Последний запрос', 'Акыркы суроо', 'Oxirgi so‘rov', 'Last request', 'Son istek')}: ${knock.address} · ${knock.op} · ${knock.code}',
              key: const Key('phoneScannerKnock'),
              style: TextStyle(color: pal.textSoft, fontSize: 12),
            ),
          ],
          if (host.acceptedCount > 0) ...[
            const SizedBox(height: 4),
            Text(
              '${context.t5('Принято кодов с телефонов', 'Телефондордон кабыл алынган коддор', 'Telefonlardan qabul qilingan kodlar', 'Codes received from phones', 'Telefonlardan alınan kodlar')}: ${host.acceptedCount}',
              style: TextStyle(color: pal.textSoft, fontSize: 12),
            ),
          ],
        ],
      ),
    );
  }

  Widget _pairPanel() {
    final pal = context.pal;
    final pairing = host.pairing;
    final qr = host.qrData;
    final left = pairing.hasPending ? pairing.pendingUntil.difference(DateTime.now()) : Duration.zero;
    final mm = left.inSeconds.clamp(0, 3600) ~/ 60;
    final ss = (left.inSeconds.clamp(0, 3600) % 60).toString().padLeft(2, '0');
    final justPaired = pairing.lastPairedAt != null && DateTime.now().difference(pairing.lastPairedAt!) < const Duration(minutes: 2) && !pairing.hasPending;
    final addrs = host.addresses;
    return Panel(
      key: const Key('phoneScannerPair'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(context.t5('Подключить телефон', 'Телефонду туташтыруу', 'Telefonni ulash', 'Connect a phone', 'Telefon bağla'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
          const SizedBox(height: 8),
          if (qr != null) ...[
            Center(
              child: Container(
                key: const Key('phoneScannerQr'),
                padding: const EdgeInsets.all(10),
                decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(12), border: Border.all(color: pal.border)),
                child: QrImageView(data: qr, size: 220, backgroundColor: Colors.white),
              ),
            ),
            const SizedBox(height: 8),
            Text(
              context.t5('Код действует ещё $mm:$ss', 'Код дагы $mm:$ss иштейт', 'Kod yana $mm:$ss amal qiladi', 'The code is valid for $mm:$ss more', 'Kod $mm:$ss daha geçerli'),
              key: const Key('phoneScannerCountdown'),
              textAlign: TextAlign.center,
              style: TextStyle(fontWeight: FontWeight.w700, color: pal.textSoft),
            ),
            if (addrs.length > 1) ...[
              const SizedBox(height: 8),
              Text(context.t5('Адрес в коде', 'Коддогу даректи', 'Koddagi manzil', 'Address in the code', 'Koddaki adres'), style: TextStyle(color: pal.textSoft, fontSize: 12)),
              const SizedBox(height: 4),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  for (final a in addrs)
                    ChoiceChip(
                      key: Key('phoneScannerAddr_${a.ip}'),
                      label: Text('${_kindName(context, a.kind)} ${a.ip}'),
                      selected: host.qrAddress?.ip == a.ip,
                      onSelected: (_) => host.pickAddress(a.ip),
                    ),
                ],
              ),
            ],
            const SizedBox(height: 10),
            Text(
              '${context.t5('На телефоне', 'Телефондо', 'Telefonda', 'On the phone', 'Telefonda')}: ${context.l.profileTitle} → ${context.l.klTitle} → «${context.l.klScanQr}». ${context.t5(
                'Наведите камеру на этот код. Телефон должен быть в той же сети.',
                'Камераны ушул кодго багыттаңыз. Телефон ошол эле тармакта болушу керек.',
                'Kamerani shu kodga qarating. Telefon xuddi shu tarmoqda bo‘lishi kerak.',
                'Point the camera at this code. The phone must be on the same network.',
                'Kamerayı bu koda tutun. Telefon aynı ağda olmalı.',
              )}',
              style: TextStyle(color: pal.textSoft, height: 1.35, fontSize: 13),
            ),
            const SizedBox(height: 10),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                OutlinedButton(key: const Key('phoneScannerNewCode'), style: OutlinedButton.styleFrom(minimumSize: const Size(120, 48)), onPressed: _busy ? null : _pair, child: Text(context.t5('Новый код', 'Жаңы код', 'Yangi kod', 'New code', 'Yeni kod'))),
                TextButton(key: const Key('phoneScannerClose'), style: TextButton.styleFrom(minimumSize: const Size(96, 48)), onPressed: host.cancelPairing, child: Text(context.t5('Закрыть', 'Жабуу', 'Yopish', 'Close', 'Kapat'))),
              ],
            ),
          ] else ...[
            if (justPaired)
              Padding(
                padding: const EdgeInsets.only(bottom: 10),
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Icon(Icons.check_circle_rounded, color: pal.success, size: 20),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(
                        '${context.t5('Телефон', 'Телефон', 'Telefon', 'Phone', 'Telefon')} «${pairing.lastPairedName!.isEmpty ? _phoneWord(context) : pairing.lastPairedName}» ${context.t5('подключён', 'туташты', 'ulandi', 'connected', 'bağlandı')}',
                        key: const Key('phoneScannerPaired'),
                        style: TextStyle(color: pal.success, fontWeight: FontWeight.w700),
                      ),
                    ),
                  ],
                ),
              ),
            if (pairing.pendingExpired)
              Padding(
                padding: const EdgeInsets.only(bottom: 10),
                child: Text(
                  context.t5('Код устарел — нажмите «Показать QR» ещё раз.', 'Код эскирди — «QR көрсөтүү» баскычын кайра басыңыз.', 'Kod eskirdi — «QR ko‘rsatish» tugmasini yana bosing.', 'The code expired — press “Show QR” again.', 'Kodun süresi doldu — «QR göster» düğmesine yeniden basın.'),
                  key: const Key('phoneScannerExpired'),
                  style: TextStyle(color: pal.warn, fontWeight: FontWeight.w700),
                ),
              ),
            Text(
              host.isRunning
                  ? context.t5(
                      'Покажите QR и отсканируйте его камерой телефона с мобилкой NurCRM. Код действует 5 минут и подходит одному телефону.',
                      'QR көрсөтүп, аны NurCRM мобилкасы бар телефондун камерасы менен сканерлеңиз. Код 5 мүнөт иштейт жана бир телефонго гана жарайт.',
                      'QR ni ko‘rsating va NurCRM mobil ilovasi bor telefon kamerasi bilan skanerlang. Kod 5 daqiqa amal qiladi va bitta telefonga mos.',
                      'Show the QR and scan it with the camera of a phone that has the NurCRM mobile app. The code is valid for 5 minutes and fits one phone.',
                      'QR\'yi gösterin ve NurCRM mobil uygulamalı telefonun kamerasıyla tarayın. Kod 5 dakika geçerli ve tek telefona uyar.',
                    )
                  : context.t5('Сначала включите приём — переключатель выше.', 'Адегенде кабыл алууну күйгүзүңүз — жогорудагы которгуч.', 'Avval qabulni yoqing — yuqoridagi tugma.', 'Turn receiving on first — the switch above.', 'Önce almayı açın — yukarıdaki anahtar.'),
              style: TextStyle(color: pal.textSoft, height: 1.35, fontSize: 13),
            ),
            const SizedBox(height: 10),
            FilledButton.icon(
              key: const Key('phoneScannerShowQr'),
              style: FilledButton.styleFrom(minimumSize: const Size(160, 48)),
              onPressed: host.isRunning && !_busy ? _pair : null,
              icon: const Icon(Icons.qr_code_2_rounded),
              label: Text(context.t5('Показать QR', 'QR көрсөтүү', 'QR ko‘rsatish', 'Show QR', 'QR göster')),
            ),
          ],
        ],
      ),
    );
  }

  String _seen(PhoneLinkPhone p) {
    String two(int x) => x.toString().padLeft(2, '0');
    final t = (p.lastSeen ?? p.pairedAt).toLocal();
    final now = DateTime.now();
    final same = t.year == now.year && t.month == now.month && t.day == now.day;
    final when = same ? '${two(t.hour)}:${two(t.minute)}' : '${two(t.day)}.${two(t.month)} ${two(t.hour)}:${two(t.minute)}';
    return '${context.t5('на связи', 'байланышта', 'aloqada', 'last seen', 'son görülme')} $when';
  }

  Widget _phonesPanel() {
    final pal = context.pal;
    final phones = host.pairing.phones;
    return Panel(
      key: const Key('phoneScannerPhones'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(child: Text(context.t5('Подключённые телефоны', 'Туташкан телефондор', 'Ulangan telefonlar', 'Connected phones', 'Bağlı telefonlar'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15))),
              if (phones.length > 1)
                TextButton(key: const Key('phoneScannerRevokeAll'), style: TextButton.styleFrom(minimumSize: const Size(48, 48)), onPressed: _revokeAll, child: Text(context.t5('Отключить все', 'Баарын өчүрүү', 'Hammasini uzish', 'Disconnect all', 'Hepsini kes'))),
            ],
          ),
          if (phones.isEmpty)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 8),
              child: Text(context.t5('Телефонов пока нет.', 'Азырынча телефондор жок.', 'Hozircha telefonlar yo‘q.', 'No phones yet.', 'Henüz telefon yok.'), key: const Key('phoneScannerEmpty'), style: TextStyle(color: pal.textSoft)),
            ),
          for (var i = 0; i < phones.length; i++)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Row(
                children: [
                  Icon(Icons.smartphone_rounded, color: pal.textSoft),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(phones[i].name.isEmpty ? _phoneWord(context) : phones[i].name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                        Text(_seen(phones[i]), style: TextStyle(color: pal.textSoft, fontSize: 12)),
                      ],
                    ),
                  ),
                  TextButton(key: Key('phoneScannerRevoke_$i'), style: TextButton.styleFrom(minimumSize: const Size(48, 48), foregroundColor: pal.danger), onPressed: () => _revoke(phones[i]), child: Text(context.t5('Отключить', 'Өчүрүү', 'Uzish', 'Disconnect', 'Bağlantıyı kes'))),
                ],
              ),
            ),
        ],
      ),
    );
  }
}
