using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

/// <summary>2026-12-03 (жалоба клиентов «микрофризы при вводе и поиске товара»): список плиток каталога, который не строит плитки заново.
/// Замер: смена отбора или страницы (50 товаров) держала поток интерфейса ~0,5 с — каждая плитка (35–37 элементов) создавалась и стилизовалась с нуля.
/// Теперь замена товара на месте меняет только данные готовой плитки (привязки), а недостающие новые плитки достраиваются порциями.
/// (Запас снятых плиток пробовали — хуже: повторно вставленная в окно плитка всё равно стилизуется заново и при следующей замене строится с нуля.)
/// Плитка под клавиатурной рамкой, выделенная или нажатая пальцем пересоздаётся, как раньше: нажатие не должно «переехать» на другой товар.
/// Товары задаются свойством <see cref="Tiles"/> (вместо ItemsSource); всё остальное — обычный ListBox, стили «ListBox.…» действуют.</summary>
public sealed class RecyclingListBox : ListBox
{
    public static readonly StyledProperty<IEnumerable?> TilesProperty =
        AvaloniaProperty.Register<RecyclingListBox, IEnumerable?>(nameof(Tiles));

    private Mirror? _mirror;
    private bool _attached;

    public IEnumerable? Tiles
    {
        get => GetValue(TilesProperty);
        set => SetValue(TilesProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TilesProperty)
            return;
        _mirror?.Disconnect();
        _mirror = null;
        if (Tiles is IList list && list is INotifyCollectionChanged)
        {
            _mirror = new Mirror(this, list);
            if (_attached)
                _mirror.Connect();
            ItemsSource = _mirror;
        }
        else
        {
            ItemsSource = Tiles;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _mirror?.Connect();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _mirror?.Disconnect(); // модель каталога живёт дольше раскладки — не держим снятый список подпиской
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Заменить товар в готовой плитке. false — заменить обычным способом (новый контейнер).</summary>
    private bool TryUpdateInPlace(int index, object? item)
    {
        if (item is null || ContainerFromIndex(index) is not ListBoxItem tile)
            return false;
        if (Selection.IsSelected(index) || tile.IsSelected || tile.IsKeyboardFocusWithin)
            return false;
        if (tile.GetVisualDescendants().OfType<Button>().Any(b => b.IsPressed))
            return false;
        tile.DataContext = item;
        tile.Content = item;
        return true;
    }

    /// <summary>Сколько новых плиток подряд строим сразу (примерно то, что видно на экране); остальные — порциями, чтобы клавиши и касания обрабатывались между ними.</summary>
    internal const int ImmediateNewTiles = 8;
    private const int TilesPerStep = 4;

    /// <summary>Достроить отложенные плитки сейчас (клавиатурный курсор идёт на плитку, которой ещё нет).</summary>
    public void FlushPending() => _mirror?.Flush(int.MaxValue);

    /// <summary>Список товаров, каким его видит ListBox: повторяет исходный; замену товара, выполненную на месте, списку не сообщает, а длинный хвост новых плиток отдаёт порциями.</summary>
    private sealed class Mirror : IList, INotifyCollectionChanged
    {
        private readonly RecyclingListBox _owner;
        private readonly IList _source;
        private readonly List<object?> _shown = new();
        private bool _connected;
        private bool _stepQueued;
        private int _appendedNow;

        public Mirror(RecyclingListBox owner, IList source)
        {
            _owner = owner;
            _source = source;
            CopySource();
        }

        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void Connect()
        {
            if (_connected)
                return;
            _connected = true;
            ((INotifyCollectionChanged)_source).CollectionChanged += OnSourceChanged;
            if (!SameAsSource())
                Reset(); // пока список был вне окна, товары сменились
        }

        public void Disconnect()
        {
            if (!_connected)
                return;
            _connected = false;
            ((INotifyCollectionChanged)_source).CollectionChanged -= OnSourceChanged;
        }

        private bool SameAsSource()
        {
            if (_shown.Count != _source.Count)
                return false;
            for (var i = 0; i < _shown.Count; i++)
            {
                if (!ReferenceEquals(_shown[i], _source[i]))
                    return false;
            }
            return true;
        }

        private void CopySource()
        {
            _shown.Clear();
            foreach (var item in _source)
                _shown.Add(item);
        }

        private void Reset()
        {
            CopySource();
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Replace when e.NewItems is { Count: 1 } added:
                {
                    var i = e.NewStartingIndex;
                    if (i >= _shown.Count)
                        return; // плитка ещё не построена — возьмёт новый товар, когда дойдёт очередь
                    var old = _shown[i];
                    _shown[i] = added[0];
                    if (!_owner.TryUpdateInPlace(i, added[0]))
                        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, added[0], old, i));
                    return;
                }
                case NotifyCollectionChangedAction.Remove when e.OldItems is { Count: 1 }:
                {
                    var i = e.OldStartingIndex;
                    if (i >= _shown.Count)
                        return;
                    var old = _shown[i];
                    _shown.RemoveAt(i);
                    CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, old, i));
                    return;
                }
                case NotifyCollectionChangedAction.Add when e.NewItems is { Count: 1 } added:
                {
                    var i = e.NewStartingIndex;
                    if (i > _shown.Count || (i == _shown.Count && _appendedNow >= ImmediateNewTiles))
                    {
                        QueueStep();
                        return;
                    }
                    _appendedNow++;
                    QueueStep(); // следующий проход очереди обнулит счётчик «сразу»
                    Insert(i, added[0]);
                    return;
                }
                default:
                    Reset();
                    return;
            }
        }

        private void Insert(int index, object? item)
        {
            _shown.Insert(index, item);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
        }

        private void QueueStep()
        {
            if (_stepQueued)
                return;
            _stepQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _stepQueued = false;
                _appendedNow = 0;
                if (!_connected)
                    return;
                Flush(TilesPerStep);
                if (_shown.Count < _source.Count)
                    QueueStep();
            }, DispatcherPriority.Background);
        }

        public void Flush(int count)
        {
            while (count-- > 0 && _shown.Count < _source.Count)
                Insert(_shown.Count, _source[_shown.Count]);
        }

        public int Count => _shown.Count;
        public object? this[int index] { get => _shown[index]; set => throw new NotSupportedException(); }
        public bool Contains(object? value) => _shown.Contains(value);
        public int IndexOf(object? value) => _shown.IndexOf(value);
        public void CopyTo(Array array, int index) => ((ICollection)_shown).CopyTo(array, index);
        public IEnumerator GetEnumerator() => _shown.GetEnumerator();
        public bool IsFixedSize => false;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => ((ICollection)_shown).SyncRoot;
        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
