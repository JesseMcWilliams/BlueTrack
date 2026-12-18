using System.Text;
using BlueTrack.Api.Errors;
using BlueTrack.Api.RiskScoring;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>
/// D-397: CsvFileReader on CsvHelper 34 reads files as it did on CsvHelper 33
/// (comma separator, malformed quoting is an error, byte order marks honoured).
/// </summary>
public class CsvFileReaderTests
{
    private static MemoryStream Bytes(byte[] b) => new(b);
    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task ReadsQuotedFieldsRaggedRowsAndHeadersAsWritten()
    {
        var rows = await CsvFileReader.ReadRowsAsync(Text(
            "Name,Note,Extra\r\n\"a, b\",\"line1\nline2\",x\r\n\r\n\"c \"\"q\"\"\",d\r\n"));

        Assert.Equal(2, rows.Count);
        Assert.Equal("a, b", rows[0]["Name"]);
        Assert.Equal("line1\nline2", rows[0]["note"]);   // looked up ignoring case
        Assert.Equal("c \"q\"", rows[1]["Name"]);
        Assert.Equal("", rows[1]["Extra"]);              // missing field reads as empty
    }

    [Fact]
    public async Task SeparatorIsAlwaysAComma()
    {
        // Not detected from the content, and an Excel "sep=" line is just data.
        var rows = await CsvFileReader.ReadRowsAsync(Text("Name;Safe,Other\na;b,c\nd;e,f\n"));
        Assert.Equal("a;b", rows[0]["Name;Safe"]);

        Assert.Equal(["sep=;"], await CsvFileReader.ReadHeaderAsync(Text("sep=;\nName;Safe\n")));
    }

    [Fact]
    public async Task HonoursAUtf8ByteOrderMark()
    {
        var rows = await CsvFileReader.ReadRowsAsync(Bytes([0xEF, 0xBB, 0xBF, .. "Name,Safe\nJosé,s1\n"u8]));
        Assert.Equal("José", rows[0]["Name"]);
    }

    [Theory]
    [InlineData("Name,Safe\nab\"c,s1\n")]
    [InlineData("Name,Safe\n\"abc,s1\nd,e\n")]
    public async Task MalformedQuotingIsAnError(string csv)
    {
        await Assert.ThrowsAsync<CsvHelper.CsvFormatException>(() => CsvFileReader.ReadRowsAsync(Text(csv)));
    }

    [Fact]
    public async Task AnEmptyFileIsAnError_AHeaderOnlyFileHasNoRows()
    {
        var empty = await Assert.ThrowsAsync<ApiProblemException>(() => CsvFileReader.ReadRowsAsync(Bytes([])));
        Assert.Equal(400, empty.Status);

        Assert.Empty(await CsvFileReader.ReadRowsAsync(Text("Name,Safe\n")));
        Assert.Equal(["Name", "Safe"], await CsvFileReader.ReadHeaderAsync(Text("Name,Safe\n")));
        Assert.Empty(await CsvFileReader.ReadHeaderAsync(Bytes([])));
    }
}
