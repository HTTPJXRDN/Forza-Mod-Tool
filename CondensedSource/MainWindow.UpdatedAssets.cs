using System.IO;

namespace FH6LocalCryptoTool;

public partial class MainWindow
{
    async Task MergeUpdatedFlow(string moddedPath)
    {
        string? updatedPath = _pendingInput;
        if (updatedPath != null && (UpdatedAssetMerge.Handles(updatedPath) || UpdatedAssetMerge.Handles(moddedPath)))
        {
            Status("Comparing updated and modded assets…");
            var preview = await Task.Run(() => UpdatedAssetMerge.Compare(updatedPath, moddedPath));
            var dialog = new UpdatedAssetMergeWindow(preview) { Owner = this };
            if (dialog.ShowDialog() != true) { Status("Merge cancelled."); return; }
            preview = dialog.Preview;
            string name = Path.GetFileNameWithoutExtension(updatedPath) + ".updatedmerge." +
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + preview.OutputExtension;
            string output = UniqueOutputPath(Path.Combine(OutputDirFor(updatedPath), name));
            await Task.Run(() => UpdatedAssetMerge.Write(preview, output));
            Log($"Merged {Path.GetFileName(moddedPath)} into the updated {preview.Updated.Identity}.");
            Log($"    {preview.Added:n0} custom entries; {preview.Conflicts.Count(c => c.KeepModded):n0} selected modded values; output verified.");
            if (preview.Updated.Kind == UpdatedAssetDocument.Format.ZipManifest)
                Log($"    {preview.DirectoryMetadataUpdates:n0} ZIP directory records refreshed from the clean update.");
            _pendingInput = output;
            StagedText.Text = "Staged: " + Path.GetFileName(output);
            StagedText.Visibility = System.Windows.Visibility.Visible;
            Done(output, "Updated file merged.");
            return;
        }
        await GameUpdateMergeFlow(moddedPath);
    }
}
