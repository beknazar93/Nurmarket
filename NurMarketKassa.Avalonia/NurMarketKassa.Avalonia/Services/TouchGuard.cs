using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-10-04, владелец: «если 2 пальца касаются — появляется какая-то ошибка; сделать так, чтобы
/// двумя пальцами включался скролл». На сенсорной кассе второй палец нажимал вторую кнопку одновременно
/// с первой: два действия сразу (два окна, две оплаты) — отсюда сбой. Теперь во всех окнах программы:
/// • второй палец кнопки не нажимает, а нажатие первого отменяется, как только к нему добавился второй;
/// • движение двумя пальцами прокручивает список под ними (каталог, чек, таблицы) — колесом мыши, которое
///   понимает и ScrollViewer, и DataGrid;
/// • если сбой всё же случится во время касания двумя пальцами — он записывается в журнал, но окно
///   «Произошла ошибка» не показывается (см. App.RegisterGlobalExceptionHandlers).
/// Одним пальцем всё работает как раньше; мышь, клавиатура и сканер не затрагиваются.</summary>
internal static class TouchGuard
{
    private sealed class Touch
    {
        public required IPointer Pointer { get; init; }
        public Point Position { get; set; }
        public DateTime SeenUtc { get; set; } = DateTime.UtcNow;
        /// <summary>2026-10-21: палец ведёт прокрутку жестом — его отпускание сюда не придёт (см. Register).</summary>
        public bool Scrolling { get; set; }
    }

    private static readonly Dictionary<int, Touch> Active = new();
    private static bool _twoFinger;
    private static Point _lastCenter;
    private static TopLevel? _root;
    private static DateTime _lastMultiTouchUtc;

    /// <summary>Касание двумя пальцами было в последние 3 секунды.</summary>
    public static bool MultiTouchRecently => DateTime.UtcNow - _lastMultiTouchUtc < TimeSpan.FromSeconds(3);

    public static void Register()
    {
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>(OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>(OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        // 2026-10-21 (сенсорный моноблок): прокрутка пальцем (свайп каталога, чека, таблиц) забирает касание жестом прокрутки
        // Avalonia (ScrollGestureRecognizer), и отпускание этого пальца сюда уже не приходит. Палец оставался в Active, и
        // следующее касание в ближайшие 5 секунд считалось «вторым пальцем»: плитка не добавлялась, «Оплатить» и кнопки не
        // нажимались, клавиатура по касанию поля не открывалась (стенд: после свайпа 0 из 4 касаний сработали). Палец,
        // ставший прокруткой, помечается; когда палец поднят (инерция или конец жеста) — убирается, как будто отпущен.
        // Пока палец ведёт прокрутку, второй палец по-прежнему не нажимает кнопки.
        Gestures.ScrollGestureEvent.AddClassHandler<TopLevel>((_, _) => OnScrollGesture(ended: false), RoutingStrategies.Bubble, handledEventsToo: true);
        Gestures.ScrollGestureInertiaStartingEvent.AddClassHandler<TopLevel>((_, _) => OnScrollGesture(ended: true), RoutingStrategies.Bubble, handledEventsToo: true);
        Gestures.ScrollGestureEndedEvent.AddClassHandler<TopLevel>((_, _) => OnScrollGesture(ended: true), RoutingStrategies.Bubble, handledEventsToo: true);
        if (OperatingSystem.IsAndroid())
            TouchScrollSlop.Register();
    }

    /// <summary>2026-11-08, владелец: «Android (NurMarket владелец): сенсор откликается очень плохо». Android отменяет касание
    /// (ACTION_CANCEL: защита от ладони, жест «назад» с края, шторка уведомлений) — Avalonia превращает это в TouchCancel БЕЗ
    /// PointerReleased, и палец оставался в <see cref="Active"/> до 5 с. Следующее касание считалось «вторым пальцем»: e.Handled,
    /// нажатие отменялось, отпускание глушилось — кнопки, строки и вкладки молчали до 5 секунд подряд. Android точно знает, когда
    /// на экране не осталось пальцев: новое касание (ACTION_DOWN) всегда первое, после ACTION_CANCEL пальцев нет. В эти моменты
    /// MainActivity (Android) сбрасывает здесь всё запомненное.</summary>
    public static void ResetFromPlatform()
    {
        try
        {
            if (Active.Count > 0)
                Active.Clear();
            _twoFinger = false;
            _root = null;
            CancelDrag();
            // 2026-12-10: новое касание остановило инерцию — само это касание кнопку не нажимает (см. OnPressed).
            if (FlingActive)
            {
                // 2026-12-10: выбег уже почти кончился (медленнее TouchFling.TapThroughVelocity) — это касание считается нажатием.
                _flingStoppedFast = TouchFling.StopsTouch(_flingVelocity);
                CancelFling();
                _flingStoppedUtc = DateTime.UtcNow;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: сброс касаний не удался: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-11-08: палец сейчас на экране (касание, прокрутка). Тяжёлые обходы дерева (AutoReflow на Android) в это время откладываются.</summary>
    public static bool IsTouchActive => Active.Count > 0;

    private static DateTime _lastScrollGestureUtc;

    private static void OnScrollGesture(bool ended)
    {
        try
        {
            if (_twoFinger || Active.Count == 0)
                return;
            if (ended)
            {
                foreach (var id in Active.Where(p => p.Value.Scrolling).Select(p => p.Key).ToList())
                    Active.Remove(id);
                return;
            }
            _lastScrollGestureUtc = DateTime.UtcNow;
            foreach (var touch in Active.Values)
                touch.Scrolling = true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: прокрутка жестом не обработана: {ex.Message}", "WARNING");
        }
    }

    private static void OnPressed(TopLevel top, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch)
            return;
        try
        {
            // Палец, чьё отпускание система потеряла (ушёл за край, окно закрылось), иначе навсегда
            // превращал бы следующее одиночное касание во «второй палец» — кнопки перестали бы нажиматься.
            // 2026-10-21: палец прокрутки, по которому жест молчит дольше 0,5 с, тоже потерян (запасной путь к ScrollGestureEnded).
            foreach (var stale in Active.Where(p => DateTime.UtcNow - p.Value.SeenUtc > TimeSpan.FromSeconds(5)
                         || (p.Value.Scrolling && DateTime.UtcNow - _lastScrollGestureUtc > TimeSpan.FromMilliseconds(500))).Select(p => p.Key).ToList())
                Active.Remove(stale);
            if (Active.Count == 0)
            {
                _twoFinger = false;
                _root = null;
            }
            // 2026-12-10: касание, остановившее инерцию прокрутки, — не нажатие (как в списках Android: «тронул — остановил»); дальше палец может прокручивать как обычно.
            // 2026-12-10 (аудит Android, п. 1.1): глотаем касание, только пока список заметно едет; почти остановившийся выбег
            // (последние ~0,5 с) касание останавливает, но товар добавляется с первого раза.
            var stopsFling = FlingActive
                ? TouchFling.StopsTouch(_flingVelocity)
                : _flingStoppedFast && DateTime.UtcNow - _flingStoppedUtc < TimeSpan.FromMilliseconds(300);
            _flingStoppedUtc = default;
            _flingStoppedFast = false;
            CancelFling();
            Active[e.Pointer.Id] = new Touch { Pointer = e.Pointer, Position = e.GetPosition(top) };
            if (Active.Count < 2)
            {
                BeginDragCandidate(top, e);
                if (stopsFling)
                {
                    e.Handled = true;
                    _swallowPointerId = e.Pointer.Id;
                }
                return;
            }
            CancelDrag();

            // Второй (и следующий) палец: ничего не нажимаем, первый палец своё нажатие отменяет.
            e.Handled = true;
            if (!_twoFinger)
            {
                _twoFinger = true;
                _root = top;
                _lastCenter = Center();
                foreach (var t in Active.Values)
                    if (!ReferenceEquals(t.Pointer, e.Pointer))
                        t.Pointer.Capture(null);
                PosLogger.Log("Сенсор: касание двумя пальцами — прокрутка, нажатия отменены.", "UI");
            }
            _lastMultiTouchUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: касание не обработано: {ex.Message}", "WARNING");
        }
    }

    private static void OnMoved(TopLevel top, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || !Active.TryGetValue(e.Pointer.Id, out var touch))
            return;
        try
        {
            touch.Position = e.GetPosition(top);
            touch.SeenUtc = DateTime.UtcNow;
            if (!_twoFinger && DragMove(top, e))
                return;
            if (!_twoFinger || !ReferenceEquals(top, _root))
                return;
            e.Handled = true;
            _lastMultiTouchUtc = DateTime.UtcNow;

            var center = Center();
            var delta = center - _lastCenter;
            if (Math.Abs(delta.X) < 2 && Math.Abs(delta.Y) < 2)
                return;
            _lastCenter = center;

            // Прокрутка «колесом» элемента под пальцами: 1 шаг колеса = 50 px у ScrollViewer.
            if (top.InputHitTest(center) is not InputElement target)
                return;
            var wheel = new PointerWheelEventArgs(target, e.Pointer, top, center, e.Timestamp,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None,
                new Vector(delta.X / 50.0, delta.Y / 50.0))
            {
                RoutedEvent = InputElement.PointerWheelChangedEvent,
            };
            target.RaiseEvent(wheel);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: прокрутка двумя пальцами не удалась: {ex.Message}", "WARNING");
        }
    }

    private static void OnReleased(TopLevel top, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch)
            return;
        // Отпускание после прокрутки одним пальцем — не нажатие.
        if (_dragging && e.Pointer.Id == _dragPointerId)
        {
            e.Handled = true;
            TryStartFling(top, e); // 2026-12-10: инерция после взмаха
        }
        if (e.Pointer.Id == _swallowPointerId) // 2026-12-10: касание остановило инерцию — не нажатие
        {
            e.Handled = true;
            _swallowPointerId = -1;
        }
        if (e.Pointer.Id == _dragPointerId)
            CancelDrag();
        Release(e.Pointer.Id, e);
    }

    // ---- 2026-10-04, Android: прокрутка одним пальцем ----
    // Владелец: «цена продажи не видна в модалке, вниз не идёт». Avalonia прокручивает пальцем, только если
    // палец лёг на пустое место: поле ввода и кнопка забирают касание себе, а в карточке товара, окне оплаты,
    // таблицах ими занято почти всё. Теперь палец, сдвинувшийся больше чем на DragThreshold, прокручивает
    // ближайшую область, которая может прокрутиться в эту сторону (вверх-вниз или вбок), а нажатие под ним
    // отменяется. Короткое касание — как раньше. Разделитель, ползунок и полоса прокрутки тянутся как раньше.

    private const double DragThreshold = 10;
    private static int _dragPointerId = -1;
    private static Visual? _dragSource;
    private static Point _dragStartTop;
    private static bool _dragging;
    private static ScrollViewer? _dragScroller;
    private static Point _dragStartInScroller;
    private static Vector _dragStartOffset;
    private static bool _dragVertical;

    private static void BeginDragCandidate(TopLevel top, PointerPressedEventArgs e)
    {
        CancelDrag();
        if (!OperatingSystem.IsAndroid() || e.Source is not Visual source)
            return;
        for (Visual? v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is GridSplitter or Avalonia.Controls.Primitives.Thumb or Slider or Avalonia.Controls.Primitives.ScrollBar)
                return;
        }
        _dragPointerId = e.Pointer.Id;
        _dragSource = source;
        _dragStartTop = e.GetPosition(top);
    }

    /// <summary>true — движение пальца ушло в прокрутку (дальше его не обрабатываем).</summary>
    private static bool DragMove(TopLevel top, PointerEventArgs e)
    {
        if (e.Pointer.Id != _dragPointerId || _dragSource is null)
            return false;
        try
        {
            if (!_dragging)
            {
                var d = e.GetPosition(top) - _dragStartTop;
                if (Math.Abs(d.X) < DragThreshold && Math.Abs(d.Y) < DragThreshold)
                    return false;
                var vertical = Math.Abs(d.Y) >= Math.Abs(d.X);
                var scroller = FindScroller(_dragSource, vertical) ?? FindScroller(_dragSource, !vertical);
                if (scroller is null)
                {
                    CancelDrag();
                    return false;
                }
                _dragging = true;
                _dragScroller = scroller;
                _dragVertical = ReferenceEquals(scroller, FindScroller(_dragSource, vertical)) ? vertical : !vertical;
                _dragStartOffset = scroller.Offset;
                _dragStartInScroller = e.GetPosition(scroller);
                _flingTracker.Reset();
                // Поле ввода / кнопка больше не держат касание — клика и выделения текста не будет.
                e.Pointer.Capture(null);
            }

            var now = e.GetPosition(_dragScroller!);
            var delta = now - _dragStartInScroller;
            var offset = _dragVertical
                ? new Vector(_dragStartOffset.X, _dragStartOffset.Y - delta.Y)
                : new Vector(_dragStartOffset.X - delta.X, _dragStartOffset.Y);
            var max = new Vector(
                Math.Max(0, _dragScroller!.Extent.Width - _dragScroller.Viewport.Width),
                Math.Max(0, _dragScroller.Extent.Height - _dragScroller.Viewport.Height));
            _dragScroller.Offset = new Vector(Math.Clamp(offset.X, 0, max.X), Math.Clamp(offset.Y, 0, max.Y));
            _flingTracker.Add(Seconds(), _dragVertical ? _dragScroller.Offset.Y : _dragScroller.Offset.X);
            e.Handled = true;
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: прокрутка пальцем не удалась: {ex.Message}", "WARNING");
            CancelDrag();
            return false;
        }
    }

    private static ScrollViewer? FindScroller(Visual source, bool vertical)
    {
        for (Visual? v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is ScrollViewer sv)
            {
                var can = vertical
                    ? sv.Extent.Height > sv.Viewport.Height + 1 && sv.VerticalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                    : sv.Extent.Width > sv.Viewport.Width + 1 && sv.HorizontalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
                if (can)
                    return sv;
            }
        }
        return null;
    }

    // ---- 2026-12-10: инерция после прокрутки пальцем (Android, Sunmi T2 Mini «без тормозов») ----
    // DragMove забирает движение у жеста Avalonia (ScrollGestureRecognizer), а с ним и инерцию — прокрутка каталога «тяжёлая», без плавного выбега.
    // Теперь при отпускании пальца со взмахом область докручивается с затуханием (математика — TouchFling). Новое касание инерцию останавливает
    // и само нажатием не считается (_swallowPointerId), второй палец и сброс платформы — тоже. Мышь и Windows не затрагиваются (DragMove только на Android).
    private static readonly TouchFling.Tracker _flingTracker = new();
    private static ScrollViewer? _flingScroller;
    private static bool _flingVertical;
    private static double _flingVelocity;
    private static TimeSpan _flingLast;
    private static int _flingId;
    private static int _swallowPointerId = -1;
    private static DateTime _flingStoppedUtc;
    private static bool _flingStoppedFast;

    private static bool FlingActive => _flingScroller is not null;

    private static double Seconds() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    private static void TryStartFling(TopLevel top, PointerReleasedEventArgs e)
    {
        try
        {
            var scroller = _dragScroller;
            var velocity = _flingTracker.ReleaseVelocity(Seconds());
            _flingTracker.Reset();
            if (scroller is null || velocity is not { } v || _twoFinger)
                return;
            CancelFling();
            _flingScroller = scroller;
            _flingVertical = _dragVertical;
            _flingVelocity = v;
            _flingLast = TimeSpan.MinValue;
            var id = ++_flingId;
            top.RequestAnimationFrame(t => FlingFrame(top, id, t));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: инерция прокрутки не запущена: {ex.Message}", "WARNING");
            CancelFling();
        }
    }

    private static void FlingFrame(TopLevel top, int id, TimeSpan now)
    {
        if (id != _flingId || _flingScroller is not { } sv)
            return;
        try
        {
            if (sv.GetVisualRoot() is null)
            {
                CancelFling(); // окно закрыто
                return;
            }
            if (_flingLast == TimeSpan.MinValue)
            {
                _flingLast = now; // первый кадр — только отметка времени
                top.RequestAnimationFrame(t => FlingFrame(top, id, t));
                return;
            }
            var dt = Math.Min((now - _flingLast).TotalSeconds, 0.05);
            _flingLast = now;
            var (delta, velocity) = TouchFling.Step(_flingVelocity, dt);
            var max = _flingVertical
                ? Math.Max(0, sv.Extent.Height - sv.Viewport.Height)
                : Math.Max(0, sv.Extent.Width - sv.Viewport.Width);
            var current = _flingVertical ? sv.Offset.Y : sv.Offset.X;
            var next = Math.Clamp(current + delta, 0, max);
            sv.Offset = _flingVertical ? new Vector(sv.Offset.X, next) : new Vector(next, sv.Offset.Y);
            _flingVelocity = velocity;
            var atEdge = (delta < 0 && next <= 0) || (delta > 0 && next >= max);
            if (Math.Abs(velocity) < TouchFling.StopVelocity || atEdge)
            {
                CancelFling();
                return;
            }
            top.RequestAnimationFrame(t => FlingFrame(top, id, t));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: инерция прокрутки прервана: {ex.Message}", "WARNING");
            CancelFling();
        }
    }

    private static void CancelFling()
    {
        _flingScroller = null;
        _flingId++;
    }

    private static void CancelDrag()
    {
        _dragPointerId = -1;
        _dragSource = null;
        _dragging = false;
        _dragScroller = null;
    }

    private static void Release(int id, RoutedEventArgs? e)
    {
        try
        {
            Active.Remove(id);
            if (_twoFinger)
            {
                // Отпускание после жеста двумя пальцами — не клик.
                if (e is not null)
                    e.Handled = true;
                _lastMultiTouchUtc = DateTime.UtcNow;
                if (Active.Count == 0)
                {
                    _twoFinger = false;
                    _root = null;
                }
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сенсор: отпускание не обработано: {ex.Message}", "WARNING");
        }
    }

    private static Point Center()
    {
        double x = 0, y = 0;
        foreach (var t in Active.Values)
        {
            x += t.Position.X;
            y += t.Position.Y;
        }
        var n = Math.Max(1, Active.Count);
        return new Point(x / n, y / n);
    }
}
