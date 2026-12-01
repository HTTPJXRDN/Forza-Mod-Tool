using System.IO;
using System.Security.Cryptography;
using static FH6LocalCryptoTool.UpdatedAssetDocument;

namespace FH6LocalCryptoTool;

internal static class UpdatedAssetMerge
{
    static readonly string[] DirectoryFields = { "dirstart", "dirsize", "direntries" };
    internal sealed class Conflict
    {
        internal string Key { get; }
        internal string? Field { get; }
        internal Entry? Entry { get; }
        public string Name { get; }
        public string Updated { get; }
        public string Modded { get; }
        public bool KeepModded { get; set; }

        internal Conflict(string key, string? field, Entry? entry, string name, string updated, string modded, bool keepModded)
        {
            Key = key; Field = field; Entry = entry; Name = name; Updated = updated; Modded = modded; KeepModded = keepModded;
        }
    }

    internal sealed class Preview
    {
        internal UpdatedAssetDocument Updated { get; }
        internal UpdatedAssetDocument Modded { get; }
        internal UpdatedAssetDocument? Baseline { get; }
        internal Dictionary<string, Entry> Merged { get; } = new(StringComparer.Ordinal);
        internal List<Conflict> Conflicts { get; } = new();
        internal int Added { get; set; }
        internal int Changed { get; set; }
        internal int Deleted { get; set; }
        internal int DirectoryMetadataUpdates { get; set; }
        internal string OutputExtension => Updated.Kind == Format.StringTable ? ".str" :
            Updated.Kind == Format.ZipManifest ? ".xml" : ".txt";

        internal Preview(UpdatedAssetDocument updated, UpdatedAssetDocument modded, UpdatedAssetDocument? baseline)
        {
            Updated = updated; Modded = modded; Baseline = baseline;
            foreach (var entry in updated.Entries) Merged.Add(entry.Key, Copy(entry.Value));
        }
    }

    internal static bool Handles(string path)
    {
        string name = Path.GetFileName(path);
        return Path.GetExtension(path).Equals(".str", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zipmanifest", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("AnimResourceConfig", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("AnimationResourceConfig", StringComparison.OrdinalIgnoreCase);
    }

    internal static Preview Compare(string updatedPath, string moddedPath, string? baselinePath = null)
    {
        if (Path.GetFullPath(updatedPath).Equals(Path.GetFullPath(moddedPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose two different files, with the clean update on top and your modded file below.");
        var updated = Read(updatedPath);
        var modded = Read(moddedPath);
        var baseline = baselinePath == null ? null : Read(baselinePath);
        if (updated.Identity != modded.Identity || baseline != null && baseline.Identity != updated.Identity)
            throw new InvalidDataException("Both inputs and the old clean reference must be the same file type and string-table name/version.");
        var preview = new Preview(updated, modded, baseline);
        foreach (var donor in modded.Entries.Values)
        {
            updated.Entries.TryGetValue(donor.Key, out var current);
            Entry? old = baseline?.Entries.GetValueOrDefault(donor.Key);
            if (current == null)
            {
                if (old == null)
                {
                    preview.Merged.Add(donor.Key, Copy(donor));
                    preview.Added++;
                }
                else if (!Equal(old, donor))
                    preview.Conflicts.Add(new(donor.Key, null, donor, donor.Label,
                        "(removed in update)", Display(donor), keepModded: true));
                continue;
            }
            bool changed = false;
            bool manifest = updated.Kind == Format.ZipManifest;
            if (manifest && !SameDirectory(current, donor)) preview.DirectoryMetadataUpdates++;
            foreach (string field in current.Fields.Keys.Concat(donor.Fields.Keys).Distinct(StringComparer.Ordinal))
            {
                if (manifest && DirectoryFields.Contains(field, StringComparer.Ordinal)) continue;
                string? currentValue = current.Fields.GetValueOrDefault(field);
                string? donorValue = donor.Fields.GetValueOrDefault(field);
                if (currentValue == donorValue || old != null && donorValue == old.Fields.GetValueOrDefault(field)) continue;
                if (old != null && currentValue == old.Fields.GetValueOrDefault(field))
                {
                    SetField(preview.Merged[donor.Key].Fields, field, donorValue);
                    changed = true;
                }
                else
                    preview.Conflicts.Add(new(donor.Key, field, donor, donor.Label + " · " + field,
                        currentValue ?? "(absent)", donorValue ?? "(removed)", keepModded: old != null));
            }
            if (changed) preview.Changed++;
        }
        if (baseline != null)
            foreach (var old in baseline.Entries.Values.Where(e => !modded.Entries.ContainsKey(e.Key)))
            {
                if (!updated.Entries.TryGetValue(old.Key, out var current)) continue;
                if (Equal(old, current)) { preview.Merged.Remove(old.Key); preview.Deleted++; }
                else preview.Conflicts.Add(new(old.Key, null, null, old.Label, Display(current), "(deleted by mod)", false));
            }
        return preview;
    }

    internal static void Write(Preview preview, string outputPath)
    {
        string output = Path.GetFullPath(outputPath);
        var inputs = new[] { preview.Updated, preview.Modded, preview.Baseline }.OfType<UpdatedAssetDocument>().ToArray();
        if (inputs.Any(d => Path.GetFullPath(d.Path).Equals(output, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose a new output path for the merged file.");
        foreach (var input in inputs) VerifyInput(input);
        var merged = preview.Merged.ToDictionary(p => p.Key, p => Copy(p.Value), StringComparer.Ordinal);
        foreach (var conflict in preview.Conflicts.Where(c => c.KeepModded))
        {
            if (conflict.Field == null)
            {
                if (conflict.Entry == null) merged.Remove(conflict.Key);
                else merged[conflict.Key] = Copy(conflict.Entry);
            }
            else
                SetField(merged[conflict.Key].Fields, conflict.Field, conflict.Entry!.Fields.GetValueOrDefault(conflict.Field));
        }
        if (merged.Count == 0) throw new InvalidDataException("The merged asset has no entries.");
        byte[] bytes = preview.Updated.Serialize(merged);
        string partial = output + "." + Guid.NewGuid().ToString("N") + ".partial";
        bool created = false;
        try
        {
            using (var file = new FileStream(partial, FileMode.CreateNew)) { created = true; file.Write(bytes); }
            var check = Read(partial);
            if (check.Identity != preview.Updated.Identity || check.Entries.Count != merged.Count ||
                merged.Any(p => !check.Entries.TryGetValue(p.Key, out var actual) || !Equal(p.Value, actual)))
                throw new InvalidDataException("The merged file failed readback validation.");
            foreach (var input in inputs) VerifyInput(input);
            File.Move(partial, output);
        }
        finally { if (created) File.Delete(partial); }
    }

    static Entry Copy(Entry entry) => entry with { Fields = new(entry.Fields, StringComparer.Ordinal) };
    static bool SameDirectory(Entry a, Entry b) => DirectoryFields.All(f => a.Fields.GetValueOrDefault(f) == b.Fields.GetValueOrDefault(f));
    static string Display(Entry entry) => string.Join(" · ", entry.Fields.Select(p => p.Key + "=" + p.Value));
    static void SetField(Dictionary<string, string> fields, string name, string? value)
    {
        if (value == null) fields.Remove(name);
        else fields[name] = value;
    }
    static void VerifyInput(UpdatedAssetDocument input)
    {
        byte[] actual = ReadBounded(input.Path);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(actual), SHA256.HashData(input.Original)))
            throw new IOException("An input changed after preview. Load the files again.");
    }
}
