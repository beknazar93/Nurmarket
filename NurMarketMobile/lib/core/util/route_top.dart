import 'package:flutter/widgets.dart';

/// 2026-12-13: экран [context] действительно сверху. Экран продажи живёт во вложенном навигаторе оболочки, а приёмка, оплата и окна
/// открываются поверх неё — `ModalRoute.isCurrent` у продажи при этом остаётся true, и скан в приёмке попадал бы ещё и в чек.
/// Поэтому проверяется и маршрут самой оболочки.
bool routeOnTop(BuildContext context) {
  if (ModalRoute.of(context)?.isCurrent != true) return false;
  final nav = Navigator.maybeOf(context);
  if (nav == null) return true;
  return ModalRoute.of(nav.context)?.isCurrent ?? true;
}
