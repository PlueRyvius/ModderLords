using ModderLords.Core.Compat;
using Xunit;

namespace ModderLords.Core.Tests;

public class CompatRecordFilesTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    private const string TwoRecords = "{\n  \"SchemaVersion\": 1,\n  \"Records\": [\n    {\n      \"Id\": \"Zeta\",\n      \"Verdict\": \"Works\",\n      \"Notes\": \"a \\\"quoted\\\" note\"\n    },\n    {\n      \"Id\": \"alpha\",\n      \"ServerExcludedFolders\": [\n        \"Assets\"\n      ]\n    }\n  ]\n}\n";

    [Fact]
    public void Split_cuts_each_record_out_as_written_without_its_indent()
    {
        var records = CompatRecordFiles.Split(TwoRecords);

        Assert.Equal(["Zeta", "alpha"], records.Select(r => r.Id));
        Assert.Equal("{\n  \"Id\": \"Zeta\",\n  \"Verdict\": \"Works\",\n  \"Notes\": \"a \\\"quoted\\\" note\"\n}", records[0].Text);
        Assert.Equal("{\n  \"Id\": \"alpha\",\n  \"ServerExcludedFolders\": [\n    \"Assets\"\n  ]\n}", records[1].Text);
        Assert.Equal("alpha.json", records[1].FileName);
    }

    [Fact]
    public void Join_sorts_by_id_ignoring_case_and_indents_under_Records()
    {
        var joined = CompatRecordFiles.Join(CompatRecordFiles.Split(TwoRecords));

        Assert.Equal("{\n  \"SchemaVersion\": 1,\n  \"Records\": [\n    {\n      \"Id\": \"alpha\",\n      \"ServerExcludedFolders\": [\n        \"Assets\"\n      ]\n    },\n    {\n      \"Id\": \"Zeta\",\n      \"Verdict\": \"Works\",\n      \"Notes\": \"a \\\"quoted\\\" note\"\n    }\n  ]\n}\n", joined);
        Assert.Equal(2, CompatDb.Parse(joined).Records.Count);
    }

    [Fact]
    public void A_joined_database_splits_and_joins_to_the_same_bytes()
    {
        var once = CompatRecordFiles.Join(CompatRecordFiles.Split(TwoRecords));
        Assert.Equal(once, CompatRecordFiles.Join(CompatRecordFiles.Split(once)));
    }

    [Fact]
    public void Line_ends_and_a_byte_order_mark_do_not_change_the_result()
    {
        var crlf = "﻿" + TwoRecords.Replace("\n", "\r\n");
        Assert.Equal(CompatRecordFiles.Join(CompatRecordFiles.Split(TwoRecords)), CompatRecordFiles.Join(CompatRecordFiles.Split(crlf)));
    }

    [Fact]
    public void No_records_join_to_an_empty_array()
    {
        var joined = CompatRecordFiles.Join([]);
        Assert.Equal("{\n  \"SchemaVersion\": 1,\n  \"Records\": []\n}\n", joined);
        Assert.Empty(CompatRecordFiles.Split(joined));
    }

    [Fact]
    public void Ids_that_differ_only_by_case_are_refused_because_each_is_a_file_name()
    {
        var clash = "{\"SchemaVersion\":1,\"Records\":[{\"Id\":\"Mod\"},{\"Id\":\"mod\"}]}";
        Assert.Throws<InvalidDataException>(() => CompatRecordFiles.Split(clash));
    }

    [Fact]
    public void A_record_without_an_id_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => CompatRecordFiles.Split("{\"SchemaVersion\":1,\"Records\":[{\"Verdict\":\"Works\"}]}"));
        Assert.Throws<InvalidDataException>(() => CompatRecordFiles.ReadFile("{\"Verdict\":\"Works\"}"));
    }

    [Fact]
    public void A_record_file_reads_back_as_the_record_it_was_written_from()
    {
        var record = CompatRecordFiles.Split(TwoRecords)[1];
        var file = CompatRecordFiles.FileText(record);

        Assert.EndsWith("}\n", file);
        Assert.Equal(record, CompatRecordFiles.ReadFile(file.Replace("\n", "\r\n")));
    }

    /// <summary>The committed database must be the join of the committed record files (CI checks the same with the tool).</summary>
    [Fact]
    public void The_bundled_database_is_the_join_of_the_record_files()
    {
        var dir = RepoFile(CompatRecordFiles.FolderName);
        var records = Directory.GetFiles(dir, "*.json").Select(f => CompatRecordFiles.ReadFile(File.ReadAllText(f))).ToList();
        foreach (var f in Directory.GetFiles(dir, "*.json"))
            Assert.Equal(Path.GetFileName(f), CompatRecordFiles.ReadFile(File.ReadAllText(f)).FileName);

        var committed = File.ReadAllText(RepoFile("src", "ModderLords.Core", CompatDb.BundledFileName)).Replace("\r\n", "\n");
        Assert.Equal(CompatRecordFiles.Join(records), committed);
    }
}
