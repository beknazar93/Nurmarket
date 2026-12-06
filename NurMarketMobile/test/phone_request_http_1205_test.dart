// 2026-12-05 (плашка «укажите номер телефона»): настоящий клиент против локального HttpServer — адреса, методы и тела запросов.
// Отдельный файл без testWidgets: с биндингом виджетов любой HttpClient получает 400.
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/features/home/phone_request.dart';

void main() {
  test('список → PATCH профиля → DELETE; отказ по номеру приходит с причиной', () async {
    final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    addTearDown(() => server.close(force: true));
    final log = <String>[];
    var rejectPhone = false;
    server.listen((req) async {
      final body = await utf8.decoder.bind(req).join();
      log.add('${req.method} ${req.uri}${body.isEmpty ? '' : ' $body'}');
      final res = req.response..headers.contentType = ContentType.json;
      if (req.method == 'GET') {
        res.write(jsonEncode({'results': [{'id': 'n1', 'type': 'phone_request', 'title': 'T', 'message': 'M', 'is_read': true}]}));
      } else if (req.method == 'DELETE') {
        res.statusCode = 204;
      } else if (rejectPhone) {
        res
          ..statusCode = 400
          ..write(jsonEncode({'phone_number': ['Busy.']}));
      } else {
        res.write('{}');
      }
      await res.close();
    });
    final repo = PhoneRequestRepository(ApiClient(SessionStore(), baseUrl: 'http://127.0.0.1:${server.port}'));
    final items = await repo.list();
    expect(items.single.title, 'T');
    await repo.savePhone('+996555123456');
    final (left, cause) = await repo.remove(items);
    expect(left, isEmpty);
    expect(cause, isNull);
    expect(log, [
      'GET /api/main/notifications/?type=phone_request&limit=10',
      'PATCH /api/users/profile/ {"phone_number":"+996555123456"}',
      'DELETE /api/main/notifications/n1/',
    ]);
    rejectPhone = true;
    await expectLater(repo.savePhone('+996'), throwsA(isA<ApiException>().having((e) => (e.payload as Map)['phone_number'], 'phone_number', ['Busy.'])));
  });
}
