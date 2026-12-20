// 2026-12-19 (аудит 19.12, размер файла): выбор клиента и окно «Новый клиент» — вынесено из payment_screen.dart (part: те же импорты и приватные имена).
part of 'payment_screen.dart';

/// Выбор клиента для продажи в долг: поиск по имени и телефону, новый клиент.
class _ClientPicker extends ConsumerStatefulWidget {
  /// 2026-10-21: для КП и счёта — в «Новом клиенте» ещё компания и ИНН.
  final bool requisites;
  const _ClientPicker({this.requisites = false});
  @override
  ConsumerState<_ClientPicker> createState() => _ClientPickerState();
}

class _ClientPickerState extends ConsumerState<_ClientPicker> {
  final _q = TextEditingController();
  // 2026-12-19 (аудит 19.12, оптимизация): состояние списка клиентов — ValueNotifier, перерисовывается только список под строкой поиска.
  final _list = ValueNotifier<List<Client>>(const []);
  final _loading = ValueNotifier<bool>(false);
  final _error = ValueNotifier<String?>(null);

  /// 2026-10-26 (живой аудит, П4, С-4): долги клиентов (clientId → сумма) — в списке видно, кто уже должен.
  /// Только для продажи; в КП и счетах долги не нужны. Не загрузились (нет связи/прав) — список без долгов.
  final _debts = ValueNotifier<Map<String, double>>(const {});

  @override
  void initState() {
    super.initState();
    _search();
    if (!widget.requisites) _loadDebts();
  }

  @override
  void dispose() {
    _q.dispose(); // 2026-12-18 (аудит): утечка контроллера поиска клиента
    _list.dispose();
    _loading.dispose();
    _error.dispose();
    _debts.dispose();
    super.dispose();
  }

  Future<void> _loadDebts() async {
    try {
      final rows = await ref.read(opsRepoProvider).debtors();
      if (mounted) _debts.value = {for (final d in rows) d.clientId: d.debt};
    } catch (e) {
      Audit.log('error', 'pay: _loadDebts: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // долги не показываем
    }
  }

  Future<void> _search() async {
    _loading.value = true;
    try {
      final r = await ref.read(salesRepoProvider).clients(_q.text);
      if (mounted) _list.value = r;
    } on ApiException catch (e) {
      if (mounted) _error.value = e.message;
    } finally {
      if (mounted) _loading.value = false;
    }
  }

  Future<void> _create() async {
    // 2026-10-21: общее окно «Новый клиент» (см. createClientDialog) — то же для продажи в долг и для КП.
    final c = await createClientDialog(context, initial: _q.text, requisites: widget.requisites);
    if (c != null && mounted) Navigator.pop(context, c);
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final media = MediaQuery.of(context);
    // высота: три четверти экрана, но не выше свободного места над клавиатурой и под строкой состояния
    final maxH = media.size.height - media.padding.top - media.viewInsets.bottom - 8;
    final height = maxH < media.size.height * .75 ? maxH : media.size.height * .75;
    return Padding(
      padding: EdgeInsets.only(bottom: media.viewInsets.bottom),
      child: SizedBox(
        height: height,
        child: Column(
          children: [
            // 2026-10-26 (живой аудит, П4, С-4): заголовок «Клиент» и «Закрыть» — окно можно закрыть, не выбирая
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 8, 0),
              child: Row(
                children: [
                  Expanded(child: Text(l.client, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18))),
                  TextButton(
                    style: TextButton.styleFrom(minimumSize: const Size(64, 48), foregroundColor: pal.text),
                    onPressed: () => Navigator.pop(context),
                    child: Text(l.closeBtn),
                  ),
                ],
              ),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
              child: Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: _q,
                      autofocus: true,
                      onSubmitted: (_) => _search(),
                      decoration: InputDecoration(hintText: l.clientSearch, prefixIcon: const Icon(Icons.search_rounded)),
                    ),
                  ),
                  const SizedBox(width: 8),
                  IconButton.filled(
                    tooltip: l.newClient,
                    style: IconButton.styleFrom(backgroundColor: context.pal.heroBg, side: BorderSide(color: context.pal.heroBorder), fixedSize: const Size(48, 48)), // 2026-12-11: тёмная тема — не T.navy (= фон окна)
                    onPressed: _create,
                    icon: const Icon(Icons.person_add_alt_1, color: T.accent),
                  ),
                ],
              ),
            ),
            Expanded(
              child: ListenableBuilder(
                listenable: Listenable.merge([_list, _loading, _error, _debts]),
                builder: (context, child) => Column(
                  children: [
                    if (_loading.value) const LinearProgressIndicator(),
                    if (_error.value != null)
                      Padding(
                        padding: const EdgeInsets.all(12),
                        child: Text(_error.value!, style: TextStyle(color: pal.danger)),
                      ),
                    // 2026-10-21, владелец: «КП — создание нового контакта» — кнопка «+» без подписи была незаметна. Если клиента нет
                    // в списке — строка «Новый клиент «…»» прямо в результатах поиска.
                    if (!_loading.value && _list.value.isEmpty)
                      ListTile(
                        leading: const Icon(Icons.person_add_alt_1),
                        title: Text(_q.text.trim().isEmpty ? l.newClient : '${l.newClient} «${_q.text.trim()}»', style: const TextStyle(fontWeight: FontWeight.w700)),
                        subtitle: Text(l.nothingFound),
                        onTap: _create,
                      ),
                    Expanded(
                      child: ListView.builder(
                        itemCount: _list.value.length,
                        itemBuilder: (c, i) {
                          final cl = _list.value[i];
                          final debt = _debts.value[cl.id] ?? 0;
                          final info = [cl.phone, cl.company, if (cl.inn.isNotEmpty) '${l.innLabel} ${cl.inn}'].where((x) => x.isNotEmpty).join(' · ');
                          return ListTile(
                            title: Text(cl.name, style: const TextStyle(fontWeight: FontWeight.w600)),
                            subtitle: info.isEmpty && debt <= 0
                                ? null
                                : Column(
                                    crossAxisAlignment: CrossAxisAlignment.start,
                                    children: [
                                      if (info.isNotEmpty) Text(info),
                                      if (debt > 0) Text(l.clientDebtLine(money(debt)), style: TextStyle(color: pal.danger, fontWeight: FontWeight.w700)),
                                    ],
                                  ),
                            onTap: () => Navigator.pop(context, debt > 0 ? cl.withDebt(debt) : cl),
                          );
                        },
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// 13.10: выбор клиента из NurCRM — тот же список, что при оплате (для КП и счетов).
Future<Client?> pickClient(BuildContext context, {bool requisites = false}) =>
    showModalBottomSheet<Client>(context: context, isScrollControlled: true, useSafeArea: true, builder: (_) => _ClientPicker(requisites: requisites));

/// 2026-10-21, владелец: «КП — создание нового контакта». Окно «Новый клиент»: имя, телефон, для КП/счёта — компания и ИНН.
/// Сохраняет в NurCRM (POST api/main/clients/) и возвращает клиента — экран выбирает его сразу. Клиент с тем же телефоном
/// уже есть — берём его, без дубля. Нет связи: при [requisites] клиент возвращается без id (записан только в документ),
/// иначе — ошибка и null. Повторное нажатие «Сохранить», пока идёт запрос, ничего не делает.
Future<Client?> createClientDialog(BuildContext context, {String initial = '', bool requisites = false}) =>
    showDialog<Client>(context: context, builder: (_) => _NewClientDialog(initial: initial, requisites: requisites));

String _digits(String s) => s.replaceAll(RegExp(r'\D'), '');

/// Тот же ли телефон: последние 9 цифр («0700 123 456» = «+996 700 123 456»).
bool samePhone(String a, String b) {
  final x = _digits(a), y = _digits(b);
  if (x.length < 6 || y.length < 6) return false;
  String tail(String s) => s.length > 9 ? s.substring(s.length - 9) : s;
  return tail(x) == tail(y);
}

class _NewClientDialog extends ConsumerStatefulWidget {
  final String initial;
  final bool requisites;
  const _NewClientDialog({this.initial = '', this.requisites = false});
  @override
  ConsumerState<_NewClientDialog> createState() => _NewClientDialogState();
}

class _NewClientDialogState extends ConsumerState<_NewClientDialog> {
  // В строку поиска часто вводят телефон — тогда он идёт в поле «Телефон», иначе в «Имя».
  late final bool _initialIsPhone = RegExp(r'^[\d\s+()-]{6,}$').hasMatch(widget.initial.trim());
  late final _name = TextEditingController(text: _initialIsPhone ? '' : widget.initial.trim());
  late final _phone = TextEditingController(text: _initialIsPhone ? widget.initial.trim() : '');
  final _company = TextEditingController();
  final _inn = TextEditingController();
  // 2026-12-19 (аудит 19.12, оптимизация): занятость и текст ошибки — ValueNotifier; перерисовываются только кнопки и строка ошибки.
  final _busy = ValueNotifier<bool>(false);
  final _error = ValueNotifier<String?>(null);

  @override
  void dispose() {
    _busy.dispose();
    _error.dispose();
    // 2026-12-18 (аудит): утечка контроллеров диалога «Новый клиент»
    _name.dispose();
    _phone.dispose();
    _company.dispose();
    _inn.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    if (_busy.value) return;
    final l = context.l;
    final name = _name.text.trim().isNotEmpty ? _name.text.trim() : _company.text.trim();
    if (name.isEmpty) {
      _error.value = l.clientNameRequired;
      return;
    }
    _busy.value = true;
    _error.value = null;
    final repo = ref.read(salesRepoProvider);
    final phone = _phone.text.trim();
    try {
      final digits = _digits(phone);
      if (digits.length >= 6) {
        // Поиск по последним 9 цифрам: в NurCRM номер мог быть записан как «0555…» или «+996 555…».
        final tail = digits.length > 9 ? digits.substring(digits.length - 9) : digits;
        final same = (await repo.clients(tail)).where((c) => samePhone(c.phone, phone)).firstOrNull;
        if (same != null) {
          if (mounted) {
            toast(context, l.clientExists);
            Navigator.pop(context, same);
          }
          return;
        }
      }
      final c = await repo.createClient(name, phone, company: _company.text, inn: _inn.text);
      if (mounted) {
        toast(context, l.clientSaved);
        Navigator.pop(context, c);
      }
    } on ApiException catch (e) {
      if (!mounted) return;
      if (widget.requisites) {
        toast(context, l.clientLocalOnly, error: true);
        Navigator.pop(context, Client('', name, phone, company: _company.text.trim(), inn: _inn.text.trim()));
      } else {
        _busy.value = false;
        _error.value = e.message;
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    // Правило редизайна 4: жёлтый текст на светлом не читается — «Отмена» и подпись поля тёмные (только в этом окне).
    final pal = context.pal;
    final theme = Theme.of(context);
    return Theme(
      data: theme.copyWith(
        textButtonTheme: TextButtonThemeData(style: TextButton.styleFrom(foregroundColor: pal.text)),
        inputDecorationTheme: theme.inputDecorationTheme.copyWith(floatingLabelStyle: TextStyle(color: pal.textSoft, fontWeight: FontWeight.w600)),
      ),
      child: _dialog(context),
    );
  }

  Widget _dialog(BuildContext context) {
    final l = context.l;
    return AlertDialog(
      title: Text(l.newClient),
      scrollable: true,
      content: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _name,
            autofocus: true,
            textCapitalization: TextCapitalization.words,
            textInputAction: TextInputAction.next,
            decoration: InputDecoration(labelText: l.clientName),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _phone,
            keyboardType: TextInputType.phone,
            textInputAction: widget.requisites ? TextInputAction.next : TextInputAction.done,
            onSubmitted: widget.requisites ? null : (_) => _save(),
            decoration: InputDecoration(labelText: l.phone, hintText: '0700 123 456'),
          ),
          if (widget.requisites) ...[
            const SizedBox(height: 8),
            TextField(
              controller: _company,
              textInputAction: TextInputAction.next,
              decoration: InputDecoration(labelText: l.companyLabel),
            ),
            const SizedBox(height: 8),
            // 2026-12-19: подсказка про ИНН зависит только от поля ИНН — слушаем его контроллер, а не перерисовываем всё окно
            ListenableBuilder(
              listenable: _inn,
              builder: (context, child) {
                final innBad = _inn.text.trim().isNotEmpty && !RegExp(r'^\d{10,14}$').hasMatch(_inn.text.trim());
                return TextField(
                  controller: _inn,
                  keyboardType: TextInputType.number,
                  textInputAction: TextInputAction.done,
                  onSubmitted: (_) => _save(),
                  decoration: InputDecoration(labelText: l.innLabel, helperText: innBad ? l.innDigits : null),
                );
              },
            ),
          ],
          ValueListenableBuilder<String?>(
            valueListenable: _error,
            builder: (context, err, child) => err == null
                ? const SizedBox.shrink()
                : Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text(err, style: TextStyle(color: context.pal.danger)),
                  ),
          ),
        ],
      ),
      actions: [
        ValueListenableBuilder<bool>(
          valueListenable: _busy,
          builder: (context, busy, child) => TextButton(onPressed: busy ? null : () => Navigator.pop(context), child: Text(l.cancel)),
        ),
        ValueListenableBuilder<bool>(
          valueListenable: _busy,
          builder: (context, busy, child) => FilledButton(
            style: FilledButton.styleFrom(minimumSize: const Size(110, 44)),
            onPressed: busy ? null : _save,
            child: busy ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : Text(l.save),
          ),
        ),
      ],
    );
  }
}
