using System.Text;
using System.Text.Json;

namespace ModderLords.Core.Compat;

/// <summary>
/// The compat records kept one file per mod (<c>compat-records/&lt;Id&gt;.json</c>), so each mod's record can be shared,
/// reviewed and edited on its own. The launcher, the remote update and the intake workflow still read one file,
/// <c>src/ModderLords.Core/compat-db.json</c>: <see cref="Join"/> builds it from the record files, sorted by id, and
/// <see cref="Split"/> takes it apart again. Both keep each record's text exactly as written. CI checks that the
/// committed database is the join of the record files (docs/COMPAT-RECORDS.md).
/// </summary>
public static class CompatRecordFiles
{
    /// <summary>The folder of record files, from the repository root.</summary>
    public const string FolderName = "compat-records";

    /// <summary>One record: its id and its JSON object, with "\n" line ends, not indented, with no line end after it.</summary>
    public sealed record RecordText(string Id, string Text)
    {
        /// <summary>The record file's name: the id (held to [A-Za-z0-9._-] and single spaces by CompatIntake) plus .json.</summary>
        public string FileName => Id + ".json";
    }

    /// <summary>
    /// The records of a database text, in file order. Each record's text is cut out of the database as written, so a
    /// record that comes back through <see cref="Join"/> is the same bytes. Throws when the text is not a database or a
    /// record has no usable id.
    /// </summary>
    public static IReadOnlyList<RecordText> Split(string databaseText)
    {
        var text = Normalize(databaseText);
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        var records = new List<RecordText>();
        var inRecords = false;
        while (reader.Read())
        {
            if (!inRecords)
            {
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals(nameof(CompatDbFile.Records)))
                {
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw new InvalidDataException("Records is not an array");
                    inRecords = true;
                }
                continue;
            }
            if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == 1) { inRecords = false; continue; }
            if (reader.TokenType != JsonTokenType.StartObject) throw new InvalidDataException("Records holds something that is not an object");
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            var end = (int)reader.BytesConsumed;
            var raw = Encoding.UTF8.GetString(bytes, start, end - start);
            records.Add(new RecordText(IdOf(raw), Dedent(raw)));
        }
        var clash = records.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (clash is not null) throw new InvalidDataException($"two records share the id '{clash.Key}' (ids must differ by more than case: each is a file name)");
        return records;
    }

    /// <summary>
    /// The database text for these records: sorted by id (ordinal, ignoring case), each indented under Records, with
    /// "\n" line ends and one at the end of the file. The order of <paramref name="records"/> does not matter.
    /// </summary>
    public static string Join(IEnumerable<RecordText> records, int schemaVersion = CompatDb.CurrentSchemaVersion)
    {
        var sorted = records.OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append($"  \"{nameof(CompatDbFile.SchemaVersion)}\": {schemaVersion},\n");
        if (sorted.Count == 0)
        {
            sb.Append($"  \"{nameof(CompatDbFile.Records)}\": []\n");
        }
        else
        {
            sb.Append($"  \"{nameof(CompatDbFile.Records)}\": [\n");
            for (var i = 0; i < sorted.Count; i++)
            {
                sb.Append(Indent(Normalize(sorted[i].Text).TrimEnd('\n'), "    "));
                sb.Append(i < sorted.Count - 1 ? ",\n" : "\n");
            }
            sb.Append("  ]\n");
        }
        sb.Append("}\n");
        return sb.ToString();
    }

    /// <summary>A record file's text, read from disk: one JSON object, its id taken from inside it.</summary>
    public static RecordText ReadFile(string fileText)
    {
        var text = Normalize(fileText).Trim('\n', ' ', '\t');
        using (var doc = JsonDocument.Parse(text))
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("a record file holds one JSON object");
        return new RecordText(IdOf(text), text);
    }

    /// <summary>What a record file holds: the record's text and one line end.</summary>
    public static string FileText(RecordText record) => Normalize(record.Text).TrimEnd('\n') + "\n";

    private static string IdOf(string recordJson)
    {
        using var doc = JsonDocument.Parse(recordJson);
        if (!doc.RootElement.TryGetProperty(nameof(CompatRecord.Id), out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
            throw new InvalidDataException("a record has no Id");
        var value = id.GetString()!;
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Trim() != value || value is "." or "..")
            throw new InvalidDataException($"the id '{value}' cannot be a file name");
        return value;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimStart('﻿');

    /// <summary>Takes away the indent the record had inside Records: its own first line has none, the rest lose the closing brace's.</summary>
    private static string Dedent(string raw)
    {
        var lines = raw.Split('\n');
        if (lines.Length == 1) return raw;
        var last = lines[^1];
        var indent = last.Length - last.TrimStart(' ').Length;
        for (var i = 1; i < lines.Length; i++)
            lines[i] = lines[i].Length >= indent && lines[i].AsSpan(0, indent).IndexOfAnyExcept(' ') < 0 ? lines[i][indent..] : lines[i].TrimStart(' ');
        return string.Join("\n", lines);
    }

    private static string Indent(string text, string indent) =>
        string.Join("\n", text.Split('\n').Select(l => l.Length == 0 ? l : indent + l));
}
