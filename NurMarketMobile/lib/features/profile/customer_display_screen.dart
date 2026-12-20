import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/hw/customer_display_provider.dart';
import '../../core/hw/customer_display_service.dart';
import '../../core/util/ui.dart';
import '../marketplace/paid_tool_ui.dart';

// 2026-12-13 (владелец: «в мобилке 2 экран не работает»): настройка «Экран покупателя» — маленький экран Sunmi T2 Mini (LCD 128×40).
// Карточка в «Профиле» рядом с принтером; не Sunmi — карточки нет. Сама служба — lib/core/hw/customer_display_service.dart.

/// Строка состояния: выключено / не проверялось / служба приняла кадр / служба принтера не отвечает.
String customerDisplayStatusText(BuildContext context, CustomerDisplayService s) {
  if (!s.enabled) {
    return context.t5('Выключен', 'Өчүк', "O'chiq", 'Off', 'Kapalı');
  }
  return switch (s.status) {
    LcdStatus.unknown => context.t5(
      'Включён. Нажмите «Тест», чтобы проверить экран',
      'Күйгүзүлгөн. Экранды текшерүү үчүн «Тест» баскычын басыңыз',
      "Yoqilgan. Ekranni tekshirish uchun «Sinov» tugmasini bosing",
      'On. Press "Test" to check the screen',
      'Açık. Ekranı denetlemek için «Test» düğmesine basın',
    ),
    LcdStatus.ok => context.t5(
      'Включён, служба принтера Sunmi принимает кадры',
      'Күйгүзүлгөн, Sunmi принтер кызматы кадрларды кабыл алууда',
      "Yoqilgan, Sunmi printer xizmati kadrlarni qabul qilmoqda",
      'On, the Sunmi printer service accepts frames',
      'Açık, Sunmi yazıcı hizmeti kareleri kabul ediyor',
    ),
    LcdStatus.failed => context.t5(
      'Служба принтера Sunmi не отвечает. Продажа и печать не страдают',
      'Sunmi принтер кызматы жооп бербей жатат. Сатуу жана басып чыгаруу иштей берет',
      "Sunmi printer xizmati javob bermayapti. Sotuv va chop etish ishlayveradi",
      'The Sunmi printer service does not respond. Sales and printing are not affected',
      'Sunmi yazıcı hizmeti yanıt vermiyor. Satış ve yazdırma etkilenmez',
    ),
  };
}

/// Карточка «Экран покупателя» для «Профиля»: только на аппарате Sunmi (иначе пусто).
class CustomerDisplayTile extends ConsumerWidget {
  const CustomerDisplayTile({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final service = customerDisplayOf(ref);
    if (service == null) return const SizedBox.shrink();
    final pal = context.pal;
    return ListenableBuilder(
      listenable: service,
      builder: (context, _) {
        if (service.supported != true) return const SizedBox.shrink();
        return ListTile(
          key: const Key('customerDisplayTile'),
          leading: Container(
            width: 36,
            height: 36,
            decoration: BoxDecoration(color: pal.window, borderRadius: BorderRadius.circular(10)),
            child: const Icon(Icons.desktop_windows_outlined, size: 20),
          ),
          // 2026-12-19 (аудит тарифов 19.12, п. 2): модуль «Касса Плюс» не подключён — замок и окно «подключается отдельно», как на кассе
          title: PaidLockLabel(
            tool: PaidTool.customerDisplay,
            child: Text(
              context.t5('Экран покупателя', 'Сатып алуучунун экраны', 'Xaridor ekrani', 'Customer display', 'Müşteri ekranı'),
              style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5),
            ),
          ),
          subtitle: Text(customerDisplayStatusText(context, service), style: TextStyle(fontSize: 12, color: pal.textSoft)),
          trailing: const Icon(Icons.chevron_right_rounded),
          onTap: () async {
            if (!await ensureToolOpen(context, PaidTool.customerDisplay) || !context.mounted) return;
            await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const CustomerDisplayScreen()));
          },
        );
      },
    );
  }
}

/// Экран настройки: «Включено», кнопка «Тест», состояние, что показывается.
class CustomerDisplayScreen extends ConsumerStatefulWidget {
  const CustomerDisplayScreen({super.key});
  @override
  ConsumerState<CustomerDisplayScreen> createState() => _CustomerDisplayScreenState();
}

class _CustomerDisplayScreenState extends ConsumerState<CustomerDisplayScreen> {
  bool _testing = false;

  Future<void> _test(CustomerDisplayService s) async {
    if (_testing) return;
    setState(() => _testing = true);
    final ok = await s.test();
    if (!mounted) return;
    setState(() => _testing = false);
    toast(
      context,
      ok
          ? context.t5(
              'Кадр отправлен. Если на маленьком экране ничего нет — у этого аппарата такого экрана нет',
              'Кадр жөнөтүлдү. Кичине экранда эч нерсе жок болсо — бул аппаратта мындай экран жок',
              "Kadr yuborildi. Kichik ekranda hech narsa bo'lmasa — bu qurilmada bunday ekran yo'q",
              'Frame sent. If the small screen stays blank, this device has no such screen',
              'Kare gönderildi. Küçük ekranda bir şey yoksa bu cihazda böyle bir ekran yok',
            )
          : context.t5(
              'Не получилось: служба принтера Sunmi не ответила',
              'Болгон жок: Sunmi принтер кызматы жооп берген жок',
              'Bo\'lmadi: Sunmi printer xizmati javob bermadi',
              'Failed: the Sunmi printer service did not respond',
              'Olmadı: Sunmi yazıcı hizmeti yanıt vermedi',
            ),
      error: !ok,
    );
  }

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    final service = customerDisplayOf(ref);
    final title = context.t5('Экран покупателя', 'Сатып алуучунун экраны', 'Xaridor ekrani', 'Customer display', 'Müşteri ekranı');
    if (service == null) return Scaffold(appBar: ScreenTitle(title), body: const SizedBox.shrink());
    return Scaffold(
      appBar: ScreenTitle(title),
      body: MaxWidthBody(
        child: ListenableBuilder(
          listenable: service,
          builder: (context, _) => ListView(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 16),
            children: [
              Panel(
                padding: EdgeInsets.zero,
                child: SwitchListTile(
                  key: const Key('customerDisplaySwitch'),
                  value: service.enabled,
                  onChanged: service.supported == true ? (v) => service.setEnabled(v) : null,
                  title: Text(
                    context.t5('Показывать покупателю чек', 'Сатып алуучуга чекти көрсөтүү', "Xaridorga chekni ko'rsatish", 'Show the receipt to the customer', 'Fişi müşteriye göster'),
                    style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5),
                  ),
                  subtitle: Text(
                    context.t5(
                      'На маленьком экране аппарата: последний товар, «Итого», «К оплате», сдача',
                      'Аппараттын кичине экранында: акыркы товар, «Жыйынтык», «Төлөнүүчү», кайтарым',
                      "Qurilmaning kichik ekranida: oxirgi tovar, «Jami», «To'lov», qaytim",
                      "On the device's small screen: the last item, total, amount to pay, change",
                      'Cihazın küçük ekranında: son ürün, toplam, ödenecek tutar, para üstü',
                    ),
                    style: TextStyle(fontSize: 12, color: pal.textSoft),
                  ),
                ),
              ),
              const SizedBox(height: 12),
              Panel(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(context.t5('Состояние', 'Абалы', 'Holati', 'Status', 'Durum'), style: TextStyle(fontSize: 12, color: pal.textSoft)),
                    const SizedBox(height: 4),
                    Text(customerDisplayStatusText(context, service), key: const Key('customerDisplayStatus'), style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600)),
                    const SizedBox(height: 12),
                    SizedBox(
                      width: double.infinity,
                      child: FilledButton.tonal(
                        key: const Key('customerDisplayTest'),
                        onPressed: _testing || service.supported != true ? null : () => _test(service),
                        child: _testing
                            ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5))
                            : Text(context.t5('Тест', 'Тест', 'Sinov', 'Test', 'Test')),
                      ),
                    ),
                  ],
                ),
              ),
              const SizedBox(height: 12),
              Text(
                context.t5(
                  'Покупатель видит только название товара, количество, цену и сумму. Закупочные цены, долги и телефоны клиентов на экран не выводятся.',
                  'Сатып алуучу товардын атын, санын, баасын жана суммасын гана көрөт. Сатып алуу баалары, карыздар жана кардарлардын телефондору экранга чыкпайт.',
                  "Xaridor faqat tovar nomi, soni, narxi va summasini ko'radi. Xarid narxlari, qarzlar va mijozlar telefonlari ekranga chiqmaydi.",
                  'The customer sees only the item name, quantity, price and amount. Purchase prices, debts and client phones are never shown.',
                  'Müşteri yalnızca ürün adını, miktarı, fiyatı ve tutarı görür. Alış fiyatları, borçlar ve müşteri telefonları gösterilmez.',
                ),
                style: TextStyle(fontSize: 12, color: pal.textSoft),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
