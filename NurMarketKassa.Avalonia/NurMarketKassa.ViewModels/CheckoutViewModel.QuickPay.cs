using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using NurMarketKassa.Services;

namespace NurMarketKassa.ViewModels
{
    /// <summary>Кнопка банка в окне оплаты (ряд кнопок вместо выпадающего списка): выбранная подсвечена.</summary>
    public sealed class BankChipVm : INotifyPropertyChanged
    {
        private bool _isSelected;

        public BankChipVm(BankAccount account) => Account = account;

        public BankAccount Account { get; }
        public string Name => Account.BankName;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // 2026-12-05 (идея из инструкции UMAG, одобрил владелец): «+50 … +1000» — получить наличными набирают купюрами; банк — в одно касание.
    // Расчёт сдачи, проверки оплаты и отправка на сервер не меняются: «+» только пишет сумму в то же поле «Получено», кнопка банка — в тот же SelectedBank.
    public partial class CheckoutViewModel
    {
        // ------------------------------------------------------------------ «+ купюра»

        /// <summary>Сумму в «Получено» подставила касса (итог, «Ровно»), а не кассир: первое «+» начинает с нуля.</summary>
        private bool _cashIsAuto;
        private bool _lastCashAuto;

        public bool IsCashAmountAuto => _cashIsAuto;

        /// <summary>Окно оплаты вернуло в поле прежний текст после скана штрихкода — вернуть и признак «подставлено кассой».</summary>
        public void RestoreCashAmountAuto(bool wasAuto) => _cashIsAuto = wasAuto;

        public string ClearCashText => Tr.T("Сброс", "Тазалоо", "Clear", "Temizle", "Tozalash");

        /// <summary>Прибавить купюру к «Получено». Подставленная кассой сумма и пустое поле — с нуля. Неверно введённую сумму не трогаем:
        /// подсказка под кнопкой «Оплатить» уже говорит, что не так, а молча заменить набранное кассиром нельзя.</summary>
        public void AddCash(int bill)
        {
            if (!IsCashMode || bill <= 0)
                return;
            var current = 0d;
            if (!_cashIsAuto && !string.IsNullOrWhiteSpace(_cashReceived))
            {
                if (ParseCash() is not { } typed)
                    return;
                current = typed;
            }
            var sum = (double)((decimal)current + bill);
            if (sum >= CheckoutValidation.MaxCashReceived)
                return;
            CashReceived = ShowDec(sum);
            _cashIsAuto = false; // после присваивания: при совпадении текста (итог 200, «+200») сеттер ничего не меняет
        }

        // ------------------------------------------------------------------ банк в одно касание

        /// <summary>Кнопками в ряд — не больше стольких банков; больше — прежний выпадающий список.</summary>
        public const int MaxBankChips = 4;
        // Слово длиннее этого в кнопке рвётся посередине («ФинансКредитБанк»; в ряду из четырёх — и «ЭкоИсламикБанк») — тогда список.
        private int MaxBankChipWord => _banks.Count < MaxBankChips ? 14 : 12;

        private ObservableCollection<BankChipVm> _bankChips = new();
        private ICommand? _selectBankChipCommand;

        public ObservableCollection<BankChipVm> BankChips => _bankChips;

        /// <summary>Один банк — выбирать нечего, блока выбора нет.</summary>
        public bool ShowBankPicker => _banks.Count > 1;

        public bool ShowBankChips => ShowBankPicker && _banks.Count <= MaxBankChips
            && _banks.All(bank => bank.BankName.Split(' ', '-').All(word => word.Length <= MaxBankChipWord));

        public bool ShowBankList => ShowBankPicker && !ShowBankChips;

        public ICommand SelectBankChipCommand => _selectBankChipCommand ??= new RelayCommand<BankAccount>(bank =>
        {
            if (bank is not null && !ReferenceEquals(bank, _selectedBank))
                SelectedBank = bank;
        });

        /// <summary>↑/↓ на ряду кнопок банков — как в свёрнутом выпадающем списке: соседний банк, без перехода по кругу.</summary>
        public void StepBank(int step)
        {
            if (_banks.Count == 0)
                return;
            var index = _selectedBank is null ? -1 : _banks.IndexOf(_selectedBank);
            var next = System.Math.Clamp(index + step, 0, _banks.Count - 1);
            if (next != index)
                SelectedBank = _banks[next];
        }

        private void WatchBanks(ObservableCollection<BankAccount> previous, ObservableCollection<BankAccount> current)
        {
            previous.CollectionChanged -= OnBanksChanged;
            current.CollectionChanged += OnBanksChanged;
            RebuildBankChips();
        }

        private void OnBanksChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildBankChips();

        private void RebuildBankChips()
        {
            _bankChips.Clear();
            foreach (var bank in _banks)
                _bankChips.Add(new BankChipVm(bank) { IsSelected = ReferenceEquals(bank, _selectedBank) });
            OnPropertyChanged(nameof(ShowBankPicker));
            OnPropertyChanged(nameof(ShowBankChips));
            OnPropertyChanged(nameof(ShowBankList));
        }

        private void MarkSelectedBankChip()
        {
            foreach (var chip in _bankChips)
                chip.IsSelected = ReferenceEquals(chip.Account, _selectedBank);
        }
    }
}
