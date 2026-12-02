using System.Windows;
using ClipPicker.BackgroundHost.Localization;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost;

public partial class IgnoredItemsWindow : Window
{
    private readonly IgnoredItemStore _store;
    private readonly Action<string> _onRestoreSingle;
    private readonly Action _onRestoreAll;

    public IgnoredItemsWindow(
        IgnoredItemStore store,
        Action<string> onRestoreSingle,
        Action onRestoreAll)
    {
        InitializeComponent();
        _store = store;
        _onRestoreSingle = onRestoreSingle;
        _onRestoreAll = onRestoreAll;

        ApplyLocalization();
        ReloadList();
    }

    private void ApplyLocalization()
    {
        Title = AppStrings.IgnoredTitle;
        DescText.Text = AppStrings.IgnoredDesc;
        ColType.Header = AppStrings.ColType;
        ColName.Header = AppStrings.ColName;
        ColHiddenAt.Header = AppStrings.ColHiddenAt;
        RestoreAllBtn.Content = AppStrings.BtnRestoreAll;
        RestoreSelectedBtn.Content = AppStrings.BtnRestoreSelected;
        CloseBtn.Content = AppStrings.BtnClose;
    }

    private void ReloadList()
    {
        IgnoredListView.ItemsSource = _store.GetAll()
            .Select(e => new IgnoredRow(
                e.Key,
                AppStrings.KindDisplay(e.Kind),
                e.DisplayName,
                e.IgnoredAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")))
            .ToList();
    }

    private void RestoreSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = IgnoredListView.SelectedItems.Cast<IgnoredRow>().ToList();
        if (selected.Count == 0)
        {
            return;
        }

        foreach (IgnoredRow row in selected)
        {
            _onRestoreSingle(row.Key);
        }

        ReloadList();
    }

    private void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        _onRestoreAll();
        ReloadList();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed record IgnoredRow(string Key, string KindText, string DisplayName, string IgnoredAtText);
}
