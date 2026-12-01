using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SectionApp.ViewModels;

namespace SectionApp.Views;

public partial class MainWindow : Window
{
    internal void ApplyWorkspace(WorkspaceLayout layout)
    {
        var value = layout.Sanitized();
        SectionWorkspace.ColumnDefinitions[0].Width = new GridLength(value.Left, GridUnitType.Star);
        SectionWorkspace.ColumnDefinitions[2].Width = new GridLength(value.Center, GridUnitType.Star);
        SectionWorkspace.ColumnDefinitions[4].Width = new GridLength(value.Right, GridUnitType.Star);
    }

    internal void ResetWorkspace() => ApplyWorkspace(WorkspaceLayout.Default);

    public MainWindow()
    {
        InitializeComponent();
        var layout = WorkspaceLayoutStore.Default;
        var saved = layout.Read();
        ApplyWorkspace(saved);
        InputDivider.DoubleTapped += (_, _) => ResetWorkspace();
        ResultDivider.DoubleTapped += (_, _) => ResetWorkspace();
        Closed += (_, _) => layout.Write(new WorkspaceLayout(
            SectionWorkspace.ColumnDefinitions[0].ActualWidth,
            SectionWorkspace.ColumnDefinitions[2].ActualWidth,
            SectionWorkspace.ColumnDefinitions[4].ActualWidth));
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.Storage = () => StorageProvider;
            vm.Profile.Storage = () => StorageProvider;
            vm.Profile.ConfirmForces = text => new ConfirmWindow("Усилия PLAXIS", text, "Да, совпадают", "Нет, проверить").ShowDialog<bool>(this);
            vm.ClipboardText = async () => Clipboard is { } c ? await c.TryGetTextAsync() : null;
            // γf and kдл per row only when the rows differ or on demand: the columns are not in the visual tree.
            void Columns()
            {
                foreach (var column in LoadsGrid.Columns.Where(c => c.Header is "γf" or "kдл")) column.IsVisible = vm.ShowFactorColumns;
            }
            Columns();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.ShowFactorColumns)) Columns(); };
        };
        // Outside cell editing: Ctrl+V pastes rows from Excel, Delete removes the selected row.
        LoadsGrid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not MainViewModel vm || e.Source is TextBox) return;
            if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { vm.PasteLoadsCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Delete) { vm.RemoveLoadCommand.Execute(null); e.Handled = true; }
        }, RoutingStrategies.Bubble);
    }
}
