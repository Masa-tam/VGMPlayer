using System.Windows;
using VGMPlayer.Data;
using VGMPlayer.Native;

namespace VGMPlayer.App.Dialogs;

public partial class ChipFilterDialog : Window
{
    public sealed class ChipOption
    {
        public uint ChipId { get; init; }
        public uint Variant { get; init; }
        public required string Name { get; init; }
        public bool IsSelected { get; set; }
        public string Label => $"{Name}  (ID: 0x{ChipId:X2}, Var: {Variant})";
    }

    private readonly List<ChipOption> _allOptions;

    public List<ChipFilterCondition> SelectedFilters { get; private set; } = [];
    public bool MatchAllChips { get; private set; } = true;
    public bool DualChipOnly { get; private set; }

    public ChipFilterDialog(IReadOnlyList<ChipFilterCondition> current, bool matchAll, bool dualOnly)
    {
        InitializeComponent();

        var selectedSet = current.Select(c => (c.ChipId, c.Variant)).ToHashSet();
        _allOptions = VgmChipNames.GetAllKnownChips()
            .Select(c => new ChipOption
            {
                ChipId = c.ChipId,
                Variant = c.Variant,
                Name = c.Name,
                IsSelected = selectedSet.Contains((c.ChipId, c.Variant)),
            })
            .ToList();

        AndRadio.IsChecked = matchAll;
        OrRadio.IsChecked = !matchAll;
        DualOnlyCheck.IsChecked = dualOnly;

        ChipList.ItemsSource = _allOptions;
    }

    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        string q = FilterBox.Text.Trim();
        if (string.IsNullOrEmpty(q))
            ChipList.ItemsSource = _allOptions;
        else
            ChipList.ItemsSource = _allOptions.Where(o => o.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var o in _allOptions)
            o.IsSelected = false;
        DualOnlyCheck.IsChecked = false;
        ChipList.Items.Refresh();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        SelectedFilters = _allOptions
            .Where(o => o.IsSelected)
            .Select(o => new ChipFilterCondition(o.ChipId, o.Variant))
            .ToList();
        MatchAllChips = AndRadio.IsChecked == true;
        DualChipOnly = DualOnlyCheck.IsChecked == true;
        DialogResult = true;
    }
}
