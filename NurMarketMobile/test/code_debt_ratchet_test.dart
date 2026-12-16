// 2026-12-16 (аудит 16.12, дыра 13): «храповик» долга кода. Числа ниже — потолок на 16.12.2026; их можно только снижать.
// Выросло число — упало на этом тесте: замените `catch (_)` записью в журнал (Audit.log), setState — состоянием провайдера/ValueNotifier,
// Color(0x… — цветом из темы (core/theme). Стало меньше — уменьшите потолок здесь, чтобы закрепить успех.
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

const maxCatchUnderscore = 481; // `catch (_)` во всём lib/
const maxSetState = 906; // `setState(` во всём lib/
const maxColorHexInFeatures = 82; // `Color(0x` в lib/features/

int _count(String dir, String needle) {
  var n = 0;
  for (final e in Directory(dir).listSync(recursive: true)) {
    if (e is! File || !e.path.endsWith('.dart')) continue;
    n += needle.allMatches(e.readAsStringSync()).length;
  }
  return n;
}

void main() {
  test('храповик: `catch (_)` в lib/ не растёт', () {
    final n = _count('lib', 'catch (_)');
    expect(n, lessThanOrEqualTo(maxCatchUnderscore), reason: 'Пустых `catch (_)` стало $n при потолке $maxCatchUnderscore. Пишите ошибку в журнал: `catch (e) { Audit.log(\'error\', \'…: \$e\'); }`.');
  });

  test('храповик: `setState(` в lib/ не растёт', () {
    final n = _count('lib', 'setState(');
    expect(n, lessThanOrEqualTo(maxSetState), reason: 'Вызовов `setState(` стало $n при потолке $maxSetState. Новое состояние держите в провайдере или ValueNotifier.');
  });

  test('храповик: `Color(0x` в lib/features/ не растёт', () {
    final n = _count('lib/features', 'Color(0x');
    expect(n, lessThanOrEqualTo(maxColorHexInFeatures), reason: 'Жёстких цветов `Color(0x` в features стало $n при потолке $maxColorHexInFeatures. Берите цвет из темы (core/theme).');
  });
}
