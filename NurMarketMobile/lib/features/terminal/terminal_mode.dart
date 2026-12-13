import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет А; ТЗ «Мобилка — режим кассы для терминалов», разделы 3–4): настройка «Режим кассы как на компьютере»,
/// правило «экран годится» и выбор оболочки. Режим — настройка УСТРОЙСТВА (`mode.terminal` в базе телефона, как `mode.simple`), при смене аккаунта
/// не сбрасывается (ключи добавлены в `_keepKeys` у `AccountSwitch`, а провайдер не входит в `resetAccountProviders`).

/// Правило экрана. Чистые функции — их же проверяют тесты.
class TerminalScreenRule {
  TerminalScreenRule._();

  /// Дисплей годится: короткая сторона ≥ 600 dp и длинная ≥ 900 dp (Sunmi T2 Mini ≈ 1336×751, планшет 10″ — да, телефон — нет).
  static bool displayFits(Size dp) {
    final shortSide = dp.shortestSide;
    final longSide = dp.longestSide;
    return shortSide >= 600 && longSide >= 900;
  }

  /// Окно годится прямо сейчас: альбом и ширина ≥ 900 dp (а высота не меньше 480). Сузили окно, повернули планшет в портрет — режим мягко
  /// уступает обычной продаже (корзина общая, не теряется).
  static bool windowFits(Size dp) => dp.width >= 900 && dp.width > dp.height && dp.height >= 480;
}

/// Размер дисплея в dp (физические пиксели / плотность), а не окна. Нет данных о дисплее (тесты, редкие платформы) — размер окна.
Size terminalDisplayDp(BuildContext context) {
  final window = MediaQuery.sizeOf(context);
  try {
    final d = View.of(context).display;
    final ratio = d.devicePixelRatio;
    final px = d.size;
    if (ratio > 0 && px.width > 0 && px.height > 0) {
      final dp = Size(px.width / ratio, px.height / ratio);
      // окно не бывает больше дисплея: если данные дисплея меньше окна (тесты, нестандартная платформа) — им нельзя верить
      if (dp.longestSide + 1 < window.longestSide || dp.shortestSide + 1 < window.shortestSide) return window;
      return dp;
    }
  } catch (_) {
    // дисплей недоступен — окно
  }
  return window;
}

/// Переключатель режима кассы: настройка устройства, читается до первого кадра (main.dart).
class TerminalModeController extends Notifier<bool> {
  static const key = 'mode.terminal';

  /// Вопрос «Включить режим кассы?» уже задавали (один раз на устройство).
  static const askedKey = 'mode.terminal.asked';

  /// Фото на плитках в режиме кассы (по умолчанию выключены — скорость на 2 ГБ памяти).
  static const photosKey = 'mode.terminal.photos';

  @override
  bool build() => false;

  Future<void> load() async {
    try {
      final v = (await ref.read(databaseProvider).getSetting(key)) == '1';
      if (v != state) state = v;
    } catch (_) {
      // настройка недоступна — режим выключен
    }
  }

  Future<void> set(bool v) async {
    state = v;
    await ref.read(databaseProvider).setSetting(key, v ? '1' : '0');
  }

  static Future<bool> wasAsked(AppDatabase db) async => (await db.getSetting(askedKey)) == '1';
  static Future<void> markAsked(AppDatabase db) => db.setSetting(askedKey, '1');
}

final terminalModeProvider = NotifierProvider<TerminalModeController, bool>(TerminalModeController.new);

/// Фото на плитках режима кассы (по умолчанию нет).
class TerminalPhotosController extends Notifier<bool> {
  @override
  bool build() {
    ref.read(databaseProvider).getSetting(TerminalModeController.photosKey).then((v) {
      if (v == '1' && !state) state = true;
    }).catchError((_) {});
    return false;
  }

  Future<void> set(bool v) async {
    state = v;
    await ref.read(databaseProvider).setSetting(TerminalModeController.photosKey, v ? '1' : '0');
  }
}

final terminalPhotosProvider = NotifierProvider<TerminalPhotosController, bool>(TerminalPhotosController.new);

/// Режим кассы сейчас показывается: включён, дисплей годится и окно достаточно широкое. Оболочку и «Продажу» выбирают по ЭТОМУ признаку
/// (приоритет: терминал → простой → обычный).
bool terminalActive(BuildContext context, WidgetRef ref) {
  if (!ref.watch(terminalModeProvider)) return false;
  return TerminalScreenRule.displayFits(terminalDisplayDp(context)) && TerminalScreenRule.windowFits(MediaQuery.sizeOf(context));
}

/// Строка настройки «Режим кассы как на компьютере» — в «Профиле» и в «Ещё» простого режима. На телефоне виден, но неактивен с подсказкой;
/// включают владелец и администратор (кассир видит состояние).
class TerminalModeTile extends ConsumerWidget {
  const TerminalModeTile({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final pal = context.pal;
    final on = ref.watch(terminalModeProvider);
    final isAdmin = ref.watch(sessionProvider.select((s) => s?.isAdmin ?? false));
    final fits = TerminalScreenRule.displayFits(terminalDisplayDp(context));
    final String? hint = !fits
        ? context.t5(
            'Нужен экран от 9–10 дюймов (терминал или планшет)',
            '9–10 дюймдан чоң экран керек (терминал же планшет)',
            "9–10 dyuymdan katta ekran kerak (terminal yoki planshet)",
            'Needs a screen of 9–10 inches or more (terminal or tablet)',
            '9–10 inç veya daha büyük ekran gerekir (terminal veya tablet)',
          )
        : !isAdmin
        ? context.t5('Включает владелец или администратор', 'Ээси же администратор күйгүзөт', 'Egasi yoki administrator yoqadi', 'Turned on by the owner or an administrator', 'Sahibi veya yönetici açar')
        : null;
    return ListTile(
      key: const Key('terminalModeTile'),
      leading: Container(
        width: 36,
        height: 36,
        decoration: BoxDecoration(color: pal.window, borderRadius: BorderRadius.circular(10)),
        child: const Icon(Icons.point_of_sale_rounded, size: 20),
      ),
      title: Text(
        context.t5('Режим кассы как на компьютере', 'Компьютердегидей касса режими', 'Kompyuterdagidek kassa rejimi', 'Register mode like on a computer', 'Bilgisayardaki gibi kasa modu'),
        style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 14.5),
      ),
      subtitle: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            context.t5(
              'Каталог слева, чек справа, крупная кнопка оплаты. Для терминалов и планшетов',
              'Каталог сол жакта, чек оң жакта, чоң төлөө баскычы. Терминалдар жана планшеттер үчүн',
              "Katalog chapda, chek o'ngda, katta to'lov tugmasi. Terminallar va planshetlar uchun",
              'Catalog on the left, receipt on the right, a big pay button. For terminals and tablets',
              'Katalog solda, fiş sağda, büyük ödeme düğmesi. Terminaller ve tabletler için',
            ),
            style: TextStyle(fontSize: 12, color: pal.textSoft),
          ),
          if (hint != null)
            Padding(
              padding: const EdgeInsets.only(top: 2),
              child: Text(hint, key: const Key('terminalModeHint'), style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: pal.warn)),
            ),
        ],
      ),
      trailing: Semantics(
        label: 'terminal mode',
        child: Switch(
          key: const Key('terminalModeSwitch'),
          value: on,
          onChanged: fits && isAdmin ? (v) => ref.read(terminalModeProvider.notifier).set(v) : null,
        ),
      ),
    );
  }
}
