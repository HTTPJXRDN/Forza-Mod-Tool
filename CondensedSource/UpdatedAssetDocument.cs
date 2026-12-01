using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FH6LocalCryptoTool;

internal sealed class UpdatedAssetDocument
{
    internal enum Format { ZipManifest, AnimationConfig, StringTable }
    internal sealed record Entry(string Key, string Label, Dictionary<string, string> Fields, string? StringName = null);
    internal string Path { get; }
    internal byte[] Original { get; }
    internal byte[] Plain { get; }
    internal bool Encrypted { get; }
    internal Format Kind { get; }
    internal string Identity { get; }
    internal Dictionary<string, Entry> Entries { get; } = new(StringComparer.Ordinal);
    readonly XDocument? xml;
    readonly UpgradeStringTable? strings;
    readonly Encoding encoding;
    readonly string newline;
    readonly string[] lines;
    readonly byte[] preamble;

    UpdatedAssetDocument(string path, byte[] original, byte[] plain, bool encrypted, Format kind,
        Encoding encoding, byte[] preamble, string text = "", XDocument? xml = null, UpgradeStringTable? strings = null)
    {
        Path = path; Original = original; Plain = plain; Encrypted = encrypted; Kind = kind;
        this.xml = xml; this.strings = strings; this.encoding = encoding; this.preamble = preamble;
        newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        Identity = strings == null ? kind.ToString() : $"{strings.TableName}/{strings.Version}";
    }

    internal static UpdatedAssetDocument Read(string path)
    {
        byte[] original = ReadBounded(path);
        byte[] plain = original;
        bool encrypted = false;
        if (!System.IO.Path.GetExtension(path).Equals(".str", StringComparison.OrdinalIgnoreCase) &&
            original.Length >= 564 && (original.Length - 36) % 528 == 0)
        {
            var key = Fh6Keys.Get("General");
            if (ForzaZip.ValidateContainer(original, key.DataKey, key.MacKey, out int length))
            {
                plain = ForzaZip.DecryptContainer(original, key.DataKey)[..length];
                encrypted = true;
            }
        }
        var utf8 = new UTF8Encoding(false, true);
        if (plain.Length >= 140 && (plain[0] == 0 && plain[1] is 4 or 8))
        {
            int end = Array.IndexOf(plain, (byte)0, 2, 126);
            if (end < 3) throw new InvalidDataException("Invalid string-table header.");
            string tableName = Encoding.ASCII.GetString(plain, 2, end - 2);
            var table = new UpgradeStringTable(plain, tableName);
            var document = new UpdatedAssetDocument(path, original, plain, false, Format.StringTable, utf8, Array.Empty<byte>(), strings: table);
            foreach (var pair in table.Entries)
            {
                uint hash = pair.Key.StartsWith('#') && uint.TryParse(pair.Key.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)
                    ? id : UpgradeStringTable.Hash(pair.Key);
                string key = hash.ToString("X8", CultureInfo.InvariantCulture);
                document.Add(new(key, pair.Key, new(StringComparer.Ordinal) { ["Text"] = pair.Value }, pair.Key));
            }
            return document;
        }
        Encoding encoding = utf8;
        int skip = 0;
        if (plain.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) { encoding = new UnicodeEncoding(false, false, true); skip = 2; }
        else if (plain.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) { encoding = new UnicodeEncoding(true, false, true); skip = 2; }
        else if (plain.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) skip = 3;
        string text;
        try { text = encoding.GetString(plain, skip, plain.Length - skip); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("Choose a zipmanifest, animation config or native .str file.", error); }
        if (text.Contains('\0')) throw new InvalidDataException("The input is not supported text or a native string table.");
        byte[] preamble = plain[..skip];
        if (text.TrimStart().StartsWith('<'))
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 40_000_000,
            });
            var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (xml.Root?.Name != "ZipFiles") throw new InvalidDataException("The XML input must contain a ZipFiles manifest.");
            var doc = new UpdatedAssetDocument(path, original, plain, encrypted, Format.ZipManifest, encoding, preamble, text, xml);
            foreach (var entry in xml.Root.Elements())
            {
                string? name = (string?)entry.Attribute("path");
                if (entry.Name != "Zip" || string.IsNullOrWhiteSpace(name) || entry.HasElements || !string.IsNullOrWhiteSpace(entry.Value))
                    throw new InvalidDataException("Unsupported manifest entry. Expected a Zip element with a path.");
                doc.Add(new(NormalizePath(name), name, entry.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal)));
            }
            return doc;
        }
        var result = new UpdatedAssetDocument(path, original, plain, encrypted, Format.AnimationConfig, encoding, preamble, text);
        foreach (string line in result.lines)
        {
            var entry = AnimationEntry(line);
            if (entry != null) result.Add(entry);
        }
        if (result.Entries.Count == 0) throw new InvalidDataException("Choose an animation config containing dictionary entries.");
        return result;
    }

    void Add(Entry entry)
    {
        if (Entries.Count >= 100_000) throw new InvalidDataException("The file contains too many entries.");
        if (!Entries.TryAdd(entry.Key, entry))
            throw new InvalidDataException("Duplicate entry: " + entry.Label + ". Resolve duplicate paths or string hashes before merging.");
    }

    static Entry? AnimationEntry(string line)
    {
        string value = line.Trim();
        if (value.Length == 0 || value.StartsWith("//", StringComparison.Ordinal) || value.StartsWith('#') || value.StartsWith(';')) return null;
        int comma = value.IndexOf(',');
        if (comma < 1) throw new InvalidDataException("Invalid animation dictionary line: " + value);
        string type = value[..comma].Trim();
        string path = value[(comma + 1)..].Trim();
        if (type is not ("SkeletonDictionary" or "ClipDictionary" or "NetworkDictionary") || path.Length == 0 || path.Contains(','))
            throw new InvalidDataException("Unsupported animation dictionary line: " + value);
        return new(type + "/" + NormalizePath(path), value, new(StringComparer.Ordinal) { ["Line"] = value });
    }

    static string NormalizePath(string path) => path.Trim().Replace('/', '\\').ToLowerInvariant();

    internal byte[] Serialize(IReadOnlyDictionary<string, Entry> merged)
    {
        if (merged.Count == Entries.Count && Entries.All(p => merged.TryGetValue(p.Key, out var entry) && Equal(p.Value, entry)))
            return Original.ToArray();
        byte[] plain;
        if (strings != null)
        {
            var values = merged.Values.ToDictionary(e => e.StringName!, e => e.Fields["Text"], StringComparer.Ordinal);
            plain = strings.Rewrite(values, allowHashOnlyAdditions: true);
        }
        else if (xml != null)
        {
            var output = new XDocument(xml);
            var root = output.Root!;
            var existing = root.Elements().ToDictionary(e => NormalizePath((string)e.Attribute("path")!), StringComparer.Ordinal);
            foreach (var old in existing)
            {
                if (!merged.TryGetValue(old.Key, out var entry)) { old.Value.Remove(); continue; }
                foreach (var attribute in old.Value.Attributes().ToArray())
                    if (!entry.Fields.ContainsKey(attribute.Name.ToString())) attribute.Remove();
                foreach (var field in entry.Fields) old.Value.SetAttributeValue(XName.Get(field.Key), field.Value);
            }
            foreach (var entry in merged.Where(p => !existing.ContainsKey(p.Key)).Select(p => p.Value))
            {
                root.Add(new XText(newline + "  "));
                root.Add(new XElement("Zip", entry.Fields.Select(p => new XAttribute(XName.Get(p.Key), p.Value))));
            }
            using var bytes = new MemoryStream();
            using (var writer = XmlWriter.Create(bytes, new XmlWriterSettings
            {
                Encoding = EncodingWithPreamble(), Indent = false, NewLineHandling = NewLineHandling.None,
                OmitXmlDeclaration = output.Declaration == null,
            })) output.Save(writer);
            plain = bytes.ToArray();
        }
        else
        {
            var output = new List<string>();
            foreach (string line in lines)
            {
                var entry = AnimationEntry(line);
                if (entry == null) output.Add(line);
                else if (merged.TryGetValue(entry.Key, out var replacement)) output.Add(replacement.Fields["Line"]);
            }
            foreach (var added in merged.Where(p => !Entries.ContainsKey(p.Key))) output.Add(added.Value.Fields["Line"]);
            string text = string.Join(newline, output);
            if (!text.EndsWith(newline, StringComparison.Ordinal)) text += newline;
            plain = preamble.Concat(encoding.GetBytes(text)).ToArray();
        }
        if (!Encrypted) return plain;
        var key = Fh6Keys.Get("General");
        byte[] encrypted = ForzaZip.EncryptContainer(plain, Original, key.DataKey, key.MacKey);
        if (!ForzaZip.ValidateContainer(encrypted, key.DataKey, key.MacKey, out int length) || length != plain.Length ||
            !ForzaZip.DecryptContainer(encrypted, key.DataKey).AsSpan(0, length).SequenceEqual(plain))
            throw new InvalidDataException("The merged file failed encryption readback.");
        return encrypted;
    }

    Encoding EncodingWithPreamble() => encoding.CodePage switch
    {
        1200 => new UnicodeEncoding(false, preamble.Length > 0, true),
        1201 => new UnicodeEncoding(true, preamble.Length > 0, true),
        _ => new UTF8Encoding(preamble.Length > 0, true),
    };

    internal static bool Equal(Entry a, Entry b) => a.Fields.Count == b.Fields.Count &&
        a.Fields.All(p => b.Fields.TryGetValue(p.Key, out string? value) && value == p.Value);

    internal static byte[] ReadBounded(string path)
    {
        if (new FileInfo(path).Length is < 1 or > 40_000_000)
            throw new InvalidDataException("The asset must be between 1 byte and 40 MB.");
        return File.ReadAllBytes(path);
    }
}
