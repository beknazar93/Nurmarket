import 'package:flutter_secure_storage/flutter_secure_storage.dart';

/// 2026-12-13 (весы всех марок кассы ПК): пароль весов Штрих-ПРИНТ (4 цифры, на весах считаются неудачные попытки и доступ блокируется) хранится ЗАЩИЩЁННО — в
/// защищённом хранилище телефона (Keystore), а не в настройках приложения рядом с профилями. В журнал обмена, исключения и тексты экрана не попадает. Ключ — по номеру
/// профиля весов. (Касса ПК хранит тот же пароль зашифрованным — Windows DPAPI.)
abstract class ScaleSecrets {
  Future<String?> read(String profileId);

  /// null или пусто — удалить.
  Future<void> write(String profileId, String? value);

  Future<void> delete(String profileId) => write(profileId, null);
}

/// Боевая реализация: flutter_secure_storage (уже в приложении, зависимостей не добавляем).
class SecureScaleSecrets implements ScaleSecrets {
  static const _storage = FlutterSecureStorage();
  const SecureScaleSecrets();

  static String _key(String id) => 'nurmarket.scale.pw.$id';

  @override
  Future<String?> read(String profileId) async {
    try {
      final v = await _storage.read(key: _key(profileId));
      return v == null || v.isEmpty ? null : v;
    } catch (_) {
      return null; // хранилище недоступно — как «пароль не задан» (по умолчанию 0030), экран не падает
    }
  }

  @override
  Future<void> write(String profileId, String? value) async {
    try {
      if (value == null || value.isEmpty) {
        await _storage.delete(key: _key(profileId));
      } else {
        await _storage.write(key: _key(profileId), value: value);
      }
    } catch (_) {
      // не удалось записать — пароль останется прежним (спросим при следующем входе на экран)
    }
  }

  @override
  Future<void> delete(String profileId) => write(profileId, null);
}

/// Для тестов и мест без хранилища: в памяти процесса.
class MemoryScaleSecrets implements ScaleSecrets {
  final Map<String, String> _map = {};

  @override
  Future<String?> read(String profileId) async => _map[profileId];

  @override
  Future<void> write(String profileId, String? value) async {
    if (value == null || value.isEmpty) {
      _map.remove(profileId);
    } else {
      _map[profileId] = value;
    }
  }

  @override
  Future<void> delete(String profileId) => write(profileId, null);

  int get count => _map.length;
}
