using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueTrack.Api.Models;

namespace BlueTrack.Api.Notifications.Webhooks;

/// <summary>
/// D-432: a notification as a webhook body, from its subject and plain-text body (the email's text alternative).
/// The formats follow Microsoft's and Slack's documentation as read on 2026-12-21:
/// <list type="bullet">
/// <item><b>Teams</b> (a Workflows "when a Teams webhook request is received" URL): a message with one Adaptive Card
/// attachment (contentType application/vnd.microsoft.card.adaptive, contentUrl null), card version 1.2 as in
/// Microsoft's samples; a message over 28 KB is refused, so the text is cut to fit.</item>
/// <item><b>Slack</b> (an incoming webhook): a top-level text (the notification line) and section blocks of mrkdwn,
/// at most 3,000 characters each and 50 blocks; &amp;, &lt; and &gt; are escaped as Slack asks.</item>
/// <item><b>Json</b>: notificationType, subject, text and sentAtUtc, for any other receiver.</item>
/// </list>
/// </summary>
public static class WebhookPayloads
{
    public const int TeamsMaxBytes = 27 * 1024;   // Under Microsoft's 28 KB, leaving room for HTTP framing.
    public const int SlackMaxSectionChars = 3000;
    public const int SlackMaxBlocks = 50;
    public const string Truncated = "(Cut short: open BlueTrack for the rest.)";

    public static string Build(string format, string notificationType, string subject, string text, DateTimeOffset sentAt) => format switch
    {
        WebhookFormats.Teams => Teams(subject, text),
        WebhookFormats.Slack => Slack(subject, text),
        WebhookFormats.Json => Json(notificationType, subject, text, sentAt),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown webhook format.")
    };

    private static string Json(string notificationType, string subject, string text, DateTimeOffset sentAt) =>
        new JsonObject
        {
            ["notificationType"] = notificationType,
            ["subject"] = subject,
            ["text"] = text,
            ["sentAtUtc"] = sentAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)
        }.ToJsonString();

    private static string Teams(string subject, string text)
    {
        var lines = Lines(text);
        var keep = lines.Count;
        while (true)
        {
            var shown = keep < lines.Count ? lines.Take(keep).Append(Truncated).ToList() : lines;
            var body = new JsonArray { TextBlock(subject, heading: true) };
            foreach (var line in shown) body.Add(TextBlock(line, heading: false));
            var json = new JsonObject
            {
                ["type"] = "message",
                ["attachments"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["contentType"] = "application/vnd.microsoft.card.adaptive",
                        ["contentUrl"] = null,
                        ["content"] = new JsonObject
                        {
                            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                            ["type"] = "AdaptiveCard",
                            ["version"] = "1.2",
                            ["body"] = body
                        }
                    }
                }
            }.ToJsonString();
            if (Encoding.UTF8.GetByteCount(json) <= TeamsMaxBytes || keep == 0) return json;
            keep /= 2;   // Halve until it fits: a long digest keeps its first rows.
        }
    }

    private static JsonObject TextBlock(string text, bool heading)
    {
        var block = new JsonObject { ["type"] = "TextBlock", ["text"] = text.Length == 0 ? " " : text, ["wrap"] = true };
        if (heading)
        {
            block["weight"] = "Bolder";
            block["size"] = "Medium";
        }
        else
        {
            block["spacing"] = "None";
        }
        return block;
    }

    private static string Slack(string subject, string text)
    {
        var blocks = new JsonArray { Section("*" + SlackEscape(subject) + "*") };
        var chunk = new StringBuilder();
        var cut = false;
        foreach (var raw in Lines(text))
        {
            var line = SlackEscape(raw);
            if (line.Length > SlackMaxSectionChars) line = line[..(SlackMaxSectionChars - 1)] + "…";
            if (chunk.Length + line.Length + 1 > SlackMaxSectionChars)
            {
                if (blocks.Count == SlackMaxBlocks - 1) { cut = true; break; }
                blocks.Add(Section(chunk.ToString()));
                chunk.Clear();
            }
            if (chunk.Length > 0) chunk.Append('\n');
            chunk.Append(line);
        }
        if (cut)
        {
            blocks.Add(Section(Truncated));
        }
        else if (chunk.Length > 0)
        {
            blocks.Add(Section(chunk.ToString()));
        }
        return new JsonObject { ["text"] = SlackEscape(subject), ["blocks"] = blocks }.ToJsonString();
    }

    private static JsonObject Section(string mrkdwn) =>
        new() { ["type"] = "section", ["text"] = new JsonObject { ["type"] = "mrkdwn", ["text"] = mrkdwn.Length == 0 ? " " : mrkdwn } };

    /// <summary>Slack's three control characters, and only those (escaping more would show the entities).</summary>
    public static string SlackEscape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static List<string> Lines(string text) =>
        text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
}
