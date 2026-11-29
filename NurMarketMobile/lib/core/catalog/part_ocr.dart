import 'package:google_mlkit_text_recognition/google_mlkit_text_recognition.dart';

import 'part_numbers.dart';

// 2026-11-28 (владелец: распознавание номера детали по фото — «оба»): первый шаг — распознавание текста на телефоне (ML Kit, латиница,
// без интернета), затем из текста выбираются «похожие на номер детали» строки: 5–20 знаков после очистки (PartNumbers.norm), есть цифра,
// только латиница, цифры, дефисы, точки, слэши. Отсекаются даты (MFG/EXP 07/29/2026), штрихкод EAN под полосками, телефоны и слова.
// Запасной путь — ИИ (VisionService.readPartNumber), его номера проходят тот же фильтр.

/// Кандидат номера детали: как напечатан (для показа) и нормализованный (для поиска).
class PartCandidate {
  final String text;
  final String norm;
  const PartCandidate(this.text, this.norm);
  @override
  String toString() => text;
}

/// Распознаватель текста на снимке. В приложении — ML Kit, в тестах — подставной.
abstract class PartTextReader {
  /// Весь распознанный текст снимка (строки через \n). Пусто — текста нет.
  Future<String> read(String imagePath);
  Future<void> close();
}

/// ML Kit Text Recognition v2, латиница (модель внутри приложения — работает без интернета).
class MlKitPartTextReader implements PartTextReader {
  TextRecognizer? _r;

  @override
  Future<String> read(String imagePath) async {
    final r = _r ??= TextRecognizer(script: TextRecognitionScript.latin);
    final res = await r.processImage(InputImage.fromFilePath(imagePath));
    return res.text;
  }

  @override
  Future<void> close() async {
    final r = _r;
    _r = null;
    await r?.close();
  }
}

class PartOcr {
  static const minLen = 5;
  static const maxLen = 20;
  static const maxCandidates = 8;

  static final _allowed = RegExp(r'^[A-Za-z0-9\-./]+$');
  static final _digit = RegExp(r'\d');
  static final _letter = RegExp(r'[A-Za-z]');
  static final _date = RegExp(r'^\d{1,4}[./-]\d{1,2}[./-]\d{1,4}$');
  static final _datePrefix = RegExp(r'^(MFG|EXP|MFD|PROD|DATE|LOT|BATCH|BEST|TEL|PHONE)', caseSensitive: false);
  static final _hint = RegExp(r'^(OEM|P/?N|PART|ART|REF|NO|№|NR|CAT)[.:#]*$', caseSensitive: false);

  /// EAN-8 / EAN-13 / UPC-A / ITF-14 с верной контрольной цифрой — это штрихкод (цифры под полосками), а не номер детали.
  static bool isEan(String digits) {
    if (!RegExp(r'^(\d{8}|\d{12,14})$').hasMatch(digits)) return false;
    var sum = 0;
    for (var i = 0; i < digits.length - 1; i++) {
      final d = digits.codeUnitAt(digits.length - 2 - i) - 48;
      sum += i.isEven ? d * 3 : d;
    }
    return (10 - sum % 10) % 10 == digits.codeUnitAt(digits.length - 1) - 48;
  }

  /// Одно «слово» — номер детали? (уже без знаков по краям)
  static bool _plausible(String token) {
    if (!_allowed.hasMatch(token) || !_digit.hasMatch(token)) return false;
    if (_date.hasMatch(token) || _datePrefix.hasMatch(token)) return false;
    final n = PartNumbers.norm(token);
    if (n.length < minLen || n.length > maxLen) return false;
    if (RegExp(r'^\d+$').hasMatch(n) && isEan(n)) return false;
    // одни и те же знаки («00000», «-----1») — мусор распознавания
    if (n.split('').toSet().length < 2) return false;
    return true;
  }

  static String _trim(String w) => w.replaceAll(RegExp(r'^[^A-Za-z0-9]+|[^A-Za-z0-9]+$'), '');

  /// Кандидаты из текста распознавания, самые вероятные первыми, без повторов (по нормализованному виду).
  static List<PartCandidate> candidates(String text) {
    final scored = <String, (PartCandidate, int, int)>{}; // norm → (кандидат, очки, порядок)
    var order = 0;
    void add(String raw, int score) {
      final t = raw.toUpperCase();
      final n = PartNumbers.norm(t);
      final prev = scored[n];
      if (prev == null) {
        scored[n] = (PartCandidate(t, n), score, order++);
      } else if (score > prev.$2) {
        scored[n] = (prev.$1, score, prev.$3);
      }
    }

    for (final line in text.split(RegExp(r'[\r\n]+'))) {
      final words = line.split(RegExp(r'\s+')).map(_trim).where((w) => w.isNotEmpty).toList();
      var afterHint = false;
      var afterDate = false;
      for (var i = 0; i < words.length; i++) {
        final w = words[i];
        if (_hint.hasMatch(w)) {
          afterHint = true;
          continue;
        }
        if (_datePrefix.hasMatch(w) && !_digit.hasMatch(w)) {
          afterDate = true; // «EXP 07/29/2031», «LOT BO2026» — следующее слово не номер детали
          continue;
        }
        if (afterDate) {
          afterDate = false;
          continue;
        }
        // «W 712/75», «HU 816 X»: короткая буквенная приставка производителя и номер через пробел — один номер (хвост без приставки отдельно не берём)
        if (RegExp(r'^[A-Za-z]{1,3}$').hasMatch(w) && i + 1 < words.length && RegExp(r'^\d').hasMatch(words[i + 1]) && _plausible('$w${words[i + 1]}')) {
          add('$w ${words[i + 1]}', afterHint ? 7 : 4);
          afterHint = false;
          i++;
          continue;
        }
        if (_plausible(w)) {
          var score = 1;
          if (_letter.hasMatch(w)) score += 2; // буквы + цифры — типичный номер (CZ-031X, W712/75)
          if (w.contains('-') || w.contains('/') || w.contains('.')) score += 1;
          if (afterHint) score += 3;
          add(w, score);
        }
        afterHint = false;
        // «0 986 452 041»: короткие группы цифр подряд — один номер
        if (RegExp(r'^\d{1,4}$').hasMatch(w)) {
          final parts = <String>[w];
          var j = i + 1;
          while (j < words.length && RegExp(r'^\d{1,4}$').hasMatch(words[j]) && parts.join().length < maxLen) {
            parts.add(words[j]);
            j++;
          }
          final joined = parts.join(' ');
          final n = parts.join();
          if (parts.length >= 2 && n.length >= 7 && n.length <= maxLen && !isEan(n)) add(joined, 2);
        }
      }
    }
    final list = scored.values.toList()..sort((a, b) => a.$2 != b.$2 ? b.$2.compareTo(a.$2) : a.$3.compareTo(b.$3));
    return [for (final e in list.take(maxCandidates)) e.$1];
  }

  /// Номера от ИИ — через тот же фильтр (ИИ мог вернуть дату или штрихкод), порядок ИИ сохраняется.
  static List<PartCandidate> fromList(Iterable<String> numbers) {
    final out = <PartCandidate>[];
    for (final raw in numbers) {
      final t = raw.trim().toUpperCase();
      final compact = t.replaceAll(RegExp(r'\s+'), '');
      if (!_plausible(compact) && !_plausible(t)) continue;
      final n = PartNumbers.norm(t);
      if (out.any((c) => c.norm == n)) continue;
      out.add(PartCandidate(t, n));
      if (out.length >= maxCandidates) break;
    }
    return out;
  }
}
