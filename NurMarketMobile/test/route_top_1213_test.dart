import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/util/route_top.dart';

// 2026-12-13: продажа во вложенном навигаторе оболочки — когда поверх оболочки приёмка или окно, скан в чек не идёт.
void main() {
  testWidgets('продажа не считается верхней под экраном и окном поверх оболочки', (t) async {
    final root = GlobalKey<NavigatorState>();
    late BuildContext sale;
    await t.pumpWidget(MaterialApp(
      navigatorKey: root,
      home: Navigator(onGenerateRoute: (_) => MaterialPageRoute<void>(builder: (c) {
        sale = c;
        return const Text('sale');
      })),
    ));
    expect(routeOnTop(sale), isTrue);
    root.currentState!.push(MaterialPageRoute<void>(builder: (_) => const Text('receive')));
    await t.pumpAndSettle();
    expect(routeOnTop(sale), isFalse);
    root.currentState!.pop();
    await t.pumpAndSettle();
    expect(routeOnTop(sale), isTrue);
    showDialog<void>(context: sale, builder: (_) => const AlertDialog());
    await t.pumpAndSettle();
    expect(routeOnTop(sale), isFalse);
  });
}
