using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FH6LocalCryptoTool;

public partial class UpdatedAssetMergeWindow : Window
{
    internal UpdatedAssetMerge.Preview Preview { get; private set; }
    internal UpdatedAssetMergeWindow(UpdatedAssetMerge.Preview preview)
    {
        Preview = preview;
        InitializeComponent();
        ShowPreview();
    }

    void ShowPreview()
    {
        SourcesText.Text = $"Clean update (top) — {Path.GetFileName(Preview.Updated.Path)}\nModded (bottom) — {Path.GetFileName(Preview.Modded.Path)}";
        SourcesText.ToolTip = Preview.Updated.Path + "\n" + Preview.Modded.Path;
        SummaryText.Text = $"{Preview.Added:n0} custom additions · {Preview.Changed:n0} entries with carried-over edits · {Preview.Deleted:n0} deletions · {Preview.Conflicts.Count:n0} shared differences";
        if (Preview.Updated.Kind == UpdatedAssetDocument.Format.ZipManifest)
            SummaryText.Text += $" · {Preview.DirectoryMetadataUpdates:n0} ZIP directory records refreshed";
        ReferenceText.Text = Preview.Baseline == null
            ? "No old clean reference is required. Extra old entries are retained. Shared differences start with updated values; select the custom values you want to keep."
            : "Reference — " + Preview.Baseline.Path + "\nVerified mod edits and deletions are applied. Conflicts default to the modded value when an old entry was edited.";
        if (Preview.Updated.Kind == UpdatedAssetDocument.Format.ZipManifest)
            ReferenceText.Text += " ZIP directory offset, size and entry count are taken automatically from the clean update.";
        ConflictsGrid.ItemsSource = Preview.Conflicts;
    }

    async void Reference_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select the old clean version of this same file",
            Filter = Preview.Updated.Kind == UpdatedAssetDocument.Format.StringTable
                ? "Native string table (*.str)|*.str|All files|*.*" : "Original asset|*.xml;*.txt|All files|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            IsEnabled = false;
            Preview = await Task.Run(() => UpdatedAssetMerge.Compare(Preview.Updated.Path, Preview.Modded.Path, dialog.FileName));
            ShowPreview();
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Merge updated", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { IsEnabled = true; }
    }

    async void ClearReference_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            IsEnabled = false;
            Preview = await Task.Run(() => UpdatedAssetMerge.Compare(Preview.Updated.Path, Preview.Modded.Path));
            ShowPreview();
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Merge updated", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { IsEnabled = true; }
    }

    void SetSelected(bool modded)
    {
        ConflictsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ConflictsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var row in ConflictsGrid.SelectedItems.OfType<UpdatedAssetMerge.Conflict>()) row.KeepModded = modded;
        ConflictsGrid.Items.Refresh();
    }
    void KeepModded_Click(object sender, RoutedEventArgs e) => SetSelected(true);
    void UseUpdated_Click(object sender, RoutedEventArgs e) => SetSelected(false);
    void Merge_Click(object sender, RoutedEventArgs e)
    {
        ConflictsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ConflictsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        DialogResult = true;
    }
}
