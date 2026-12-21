using System.Text;
using System.Text.Json;
using BlueTrack.Api.Models;
using BlueTrack.Api.Notifications.Webhooks;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>D-432: the three webhook bodies, as Microsoft's and Slack's documentation describe them.</summary>
public class WebhookPayloadsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 21, 7, 5, 0, TimeSpan.Zero);

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Json_HasTheTypeSubjectTextAndTime()
    {
        var root = Parse(WebhookPayloads.Build(WebhookFormats.Json, "BackupFailed", "BlueTrack: scheduled backup failed", "Disk full\nRetry", At));
        Assert.Equal("BackupFailed", root.GetProperty("notificationType").GetString());
        Assert.Equal("BlueTrack: scheduled backup failed", root.GetProperty("subject").GetString());
        Assert.Equal("Disk full\nRetry", root.GetProperty("text").GetString());
        Assert.Equal("2026-12-21T07:05:00Z", root.GetProperty("sentAtUtc").GetString());
    }

    [Fact]
    public void Teams_IsAMessageWithOneAdaptiveCard()
    {
        var root = Parse(WebhookPayloads.Build(WebhookFormats.Teams, "BackupFailed", "Subject", "Line one\n\nLine <two>", At));
        Assert.Equal("message", root.GetProperty("type").GetString());
        var attachment = Assert.Single(root.GetProperty("attachments").EnumerateArray());
        Assert.Equal("application/vnd.microsoft.card.adaptive", attachment.GetProperty("contentType").GetString());
        Assert.Equal(JsonValueKind.Null, attachment.GetProperty("contentUrl").ValueKind);
        var card = attachment.GetProperty("content");
        Assert.Equal("AdaptiveCard", card.GetProperty("type").GetString());
        Assert.Equal("1.2", card.GetProperty("version").GetString());
        var texts = card.GetProperty("body").EnumerateArray().Select(b => b.GetProperty("text").GetString()).ToList();
        Assert.Equal(["Subject", "Line one", " ", "Line <two>"], texts);
        Assert.Equal("Bolder", card.GetProperty("body")[0].GetProperty("weight").GetString());
    }

    [Fact]
    public void Teams_ALongDigestIsCutToFitUnder28KB()
    {
        var text = string.Join("\n", Enumerable.Range(1, 2000).Select(i => $"Row {i}: an account past its target remediation date"));
        var json = WebhookPayloads.Build(WebhookFormats.Teams, "RemediationOverdue", "Subject", text, At);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= WebhookPayloads.TeamsMaxBytes);
        var texts = Parse(json).GetProperty("attachments")[0].GetProperty("content").GetProperty("body").EnumerateArray()
            .Select(b => b.GetProperty("text").GetString()).ToList();
        Assert.Equal("Row 1: an account past its target remediation date", texts[1]);
        Assert.Equal(WebhookPayloads.Truncated, texts[^1]);
    }

    [Fact]
    public void Slack_HasTextAndMrkdwnSections_WithItsThreeCharactersEscaped()
    {
        var root = Parse(WebhookPayloads.Build(WebhookFormats.Slack, "BackupFailed", "Backup <failed> & more", "Error: a < b > c & d", At));
        Assert.Equal("Backup &lt;failed&gt; &amp; more", root.GetProperty("text").GetString());
        var blocks = root.GetProperty("blocks").EnumerateArray().ToList();
        Assert.All(blocks, b => Assert.Equal("section", b.GetProperty("type").GetString()));
        Assert.Equal("*Backup &lt;failed&gt; &amp; more*", blocks[0].GetProperty("text").GetProperty("text").GetString());
        Assert.Equal("mrkdwn", blocks[1].GetProperty("text").GetProperty("type").GetString());
        Assert.Equal("Error: a &lt; b &gt; c &amp; d", blocks[1].GetProperty("text").GetProperty("text").GetString());
    }

    [Fact]
    public void Slack_KeepsEachSectionUnder3000Characters_AndAtMost50Blocks()
    {
        var text = string.Join("\n", Enumerable.Range(1, 5000).Select(i => $"Row {i}: an account & its Safe"));
        var blocks = Parse(WebhookPayloads.Build(WebhookFormats.Slack, "RemediationOverdue", "Subject", text, At)).GetProperty("blocks").EnumerateArray().ToList();
        Assert.True(blocks.Count <= WebhookPayloads.SlackMaxBlocks);
        Assert.All(blocks, b => Assert.True(b.GetProperty("text").GetProperty("text").GetString()!.Length <= WebhookPayloads.SlackMaxSectionChars));
        Assert.Equal(WebhookPayloads.Truncated, blocks[^1].GetProperty("text").GetProperty("text").GetString());
        Assert.StartsWith("Row 1: an account &amp; its Safe\nRow 2:", blocks[1].GetProperty("text").GetProperty("text").GetString());
    }
}
