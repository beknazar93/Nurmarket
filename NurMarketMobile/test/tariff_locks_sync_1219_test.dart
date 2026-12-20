// 2026-12-19 (аудит тарифов 19.12, п. 2): сверка платных замков мобилки с кассой ПК. Источник — enum PaidTool и PaidTools.ModuleOf в
// NurMarketKassa.Avalonia/NurMarketKassa.Infrastructure/Services/PaidTools.cs. Правило: функция, которая в мобилке реально есть, закрыта тем же
// модулем, что на кассе; функции, которых в мобилке нет, не добавляем (в таблице — с причиной).
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/modules/paid_tools.dart';
import 'package:nurmarket/core/modules/tariff_grace.dart';

/// Инструмент кассы → модуль кассы, инструмент мобилки (null — в мобилке функции нет) и причина.
const _kassa = <String, (String, PaidTool?, String)>{
  'WhBarcodes': ('stock_pro', null, 'печать этикеток закрывает свой LabelGate (label_print.dart), правила не менялись'),
  'WhRevision': ('stock_pro', PaidTool.whRevision, ''),
  'WhMovements': ('stock_pro', null, 'перемещений между точками в мобилке нет'),
  'WhAnalytics': ('stock_pro', PaidTool.whAnalytics, ''),
  'WhShopCheck': ('stock_pro', null, '«Проверки магазина» в мобилке нет'),
  'WhBulkImport': ('stock_pro', PaidTool.whBulkImport, ''),
  'WhDuplicates': ('stock_pro', null, '«Дублей и вариантов» (объединение карточек) в мобилке нет'),
  'WhArchive': ('stock_pro', null, 'экрана архива в мобилке нет (есть только «В архив» при удалении товара с историей — бесплатно)'),
  'WhExpiry': ('stock_pro', PaidTool.whExpiry, ''),
  'PriceCheck': ('kassa_plus', PaidTool.priceCheck, ''),
  'Employees': ('staff_access', PaidTool.employees, ''),
  'MenuSections': ('menu_sections', null, '«Разделов меню» в мобилке нет'),
  'DataTransfer': ('data_transfer', null, '«Переноса данных» из других программ в мобилке нет'),
  'Export1C': ('export_1c', null, '«Выгрузки в 1С» в мобилке нет'),
  'Operations': ('operations_pro', null, 'раздела «Операции» (слепой пересчёт, автозакрытие) в мобилке нет'),
  'LabelPrinter': ('labels_scales', null, 'принтер этикеток закрывает свой LabelGate'),
  'MultiScales': ('labels_scales', null, 'весы закрывает свой ScalesGate'),
  'MenuRestock': ('purchasing', PaidTool.menuRestock, ''),
  'MenuAbc': ('analytics_pro', PaidTool.menuAbc, ''),
  'MenuSalary': ('staff_pay', PaidTool.menuSalary, ''),
  'MenuTimesheet': ('staff_pay', PaidTool.menuSalary, 'табель в мобилке — часть «Зарплата и табель»'),
  'MenuShowcase': ('online_store', PaidTool.menuShowcase, ''),
  'ParkedReceipts': ('debts_pro', PaidTool.parkedReceipts, ''),
  'CustomerDisplay': ('kassa_plus', PaidTool.customerDisplay, ''),
};

/// Закрыто только в мобилке: у кассы такие функции тоже платные, но под другими именами (быстрая приёмка и заказ по минимуму — «Закупки»).
const _mobileOnly = {PaidTool.menuQuickReceipt: 'purchasing', PaidTool.menuMinOrder: 'purchasing'};

void main() {
  setUp(() {
    TariffGrace.debugReset();
    TariffGrace.nowOverride = null;
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
  });
  tearDown(() {
    TariffGrace.debugReset();
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
  });

  test('каждая функция кассы, которая есть в мобилке, закрыта тем же модулем', () {
    for (final e in _kassa.entries) {
      final (module, tool, why) = e.value;
      if (tool == null) {
        expect(why, isNotEmpty, reason: '${e.key}: для функции, которой нет в мобилке, нужна причина');
        continue;
      }
      expect(PaidTools.moduleOf(tool), module, reason: '${e.key} → ${tool.name}: модуль мобилки должен совпадать с кассой');
    }
  });

  test('таблица кодов модулей мобилки покрывает нужное подмножество кассы', () {
    final mobile = {for (final t in PaidTool.values) PaidTools.moduleOf(t)};
    final need = {
      for (final e in _kassa.values)
        if (e.$2 != null) e.$1,
    };
    expect(mobile.containsAll(need), isTrue, reason: 'нет в мобилке: ${need.difference(mobile)}');
    // каждый инструмент мобилки объяснён: либо есть у кассы, либо в списке «только мобилка»
    final fromKassa = {
      for (final e in _kassa.values)
        if (e.$2 != null) e.$2!,
    };
    for (final t in PaidTool.values) {
      expect(fromKassa.contains(t) || _mobileOnly.containsKey(t), isTrue, reason: '${t.name}: нет ни в кассе, ни в списке «только мобилка»');
    }
    for (final e in _mobileOnly.entries) {
      expect(PaidTools.moduleOf(e.key), e.value);
    }
  });

  test('таблица совпадает с enum PaidTool в коде кассы (если исходники кассы рядом)', () {
    final f = File('../NurMarketKassa.Avalonia/NurMarketKassa.Infrastructure/Services/PaidTools.cs');
    if (!f.existsSync()) return; // мобилка в отдельной сборке — сверка не по чему
    final src = f.readAsStringSync();
    final start = src.indexOf('public enum PaidTool');
    final end = src.indexOf('\n}', start);
    final names = RegExp(r'^\s{4}([A-Z]\w+),?\s*$', multiLine: true).allMatches(src.substring(start, end)).map((m) => m[1]!).toSet();
    expect(names, isNotEmpty);
    expect(names.difference(_kassa.keys.toSet()), isEmpty, reason: 'в кассе появился инструмент, которого нет в таблице сверки — решите, есть ли он в мобилке');
    expect(_kassa.keys.toSet().difference(names), isEmpty, reason: 'в таблице инструмент, которого в кассе уже нет');
  });

  test('«Заказы с сайта» и «Экран покупателя»: закрыты на «Старте», «Мини», «Своё», открыты на «Стандарте» и с модулем', () {
    FuncModulesSnapshot snap({List<String> off = const [], List<String> on = const []}) => FuncModulesSnapshot.parse({
      'plan': 'start',
      'items': [
        for (final id in off) {'id': id, 'enabled': false, 'monthly': 100},
        for (final id in on) {'id': id, 'enabled': true, 'source': 'purchased', 'monthly': 100},
      ],
    })!;
    PlanInfo plan(String c) => PlanInfo(code: c, present: true);
    final cases = {PaidTool.menuShowcase: 'online_store', PaidTool.customerDisplay: 'kassa_plus'};
    for (final e in cases.entries) {
      for (final p in ['start', 'mini', 'custom']) {
        expect(PaidTools.isLocked(e.key, plan: plan(p), modules: snap(off: [e.value])), isTrue, reason: '${e.key.name} · $p');
        expect(PaidTools.isLocked(e.key, plan: plan(p), modules: snap(on: [e.value])), isFalse, reason: '${e.key.name} · $p · куплен');
        expect(PaidTools.isLocked(e.key, plan: plan(p), modules: null), isFalse, reason: 'сервер модулей не прислал — не закрываем');
      }
      expect(PaidTools.isLocked(e.key, plan: plan('standard'), modules: snap(off: [e.value])), isFalse, reason: '«Стандарт» — всё открыто');
    }
  });

  test('адрес «Заказы с сайта» закрывается как инструмент, условный адрес оплаты тарифа — нет', () {
    expect(PaidTools.toolForRoute('/admin/orders'), PaidTool.menuShowcase);
    expect(PaidTools.toolForRoute('/admin/subscription'), isNull, reason: 'оплата тарифа бесплатна всегда — иначе клиент не сможет подключить модуль');
    expect(PaidTools.toolForRoute('/admin/marketplace'), isNull);
  });

  test('модуль с вышедшим сроком (until в func-modules) закрыт, со сроком в будущем — открыт', () {
    FuncModulesSnapshot snap(String until) => FuncModulesSnapshot.parse({
      'plan': 'start',
      'items': [
        {'id': 'online_store', 'enabled': true, 'source': 'purchased', 'until': until},
      ],
    })!;
    final now = DateTime.now();
    String day(int add) {
      final d = DateTime(now.year, now.month, now.day + add);
      return '${d.year}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';
    }

    const plan = PlanInfo(code: 'start', present: true);
    expect(PaidTools.isLocked(PaidTool.menuShowcase, plan: plan, modules: snap(day(-1))), isTrue, reason: 'вчера срок вышел');
    expect(PaidTools.isLocked(PaidTool.menuShowcase, plan: plan, modules: snap(day(0))), isFalse, reason: 'сегодня — последний день включительно');
    expect(PaidTools.isLocked(PaidTool.menuShowcase, plan: plan, modules: snap(day(5))), isFalse);
  });
}
