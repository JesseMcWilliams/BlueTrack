namespace BlueTrack.Api.Models;

/// <summary>
/// D-181 (Data Sources phase 2): one web.data_feed row -- a CSV file in a
/// folder that is imported nightly (or on Run now) by one of the existing
/// import pipelines (App/Api/Imports/), picked by FeedType.
/// </summary>
public sealed class DataFeedSummary
{
    public int DataFeedKey { get; init; }
    public required string DisplayName { get; init; }
    public required string FeedType { get; init; }
    public required string FolderPath { get; init; }
    public required string FileNamePattern { get; init; }
    public int? ImportMappingProfileKey { get; init; }
    public string? ImportMappingProfileName { get; init; }
    public bool IsEnabled { get; init; }
    public int DisplayOrder { get; init; }
    /// <summary>D-212: AccountInventory feeds only -- the system the accounts come from.</summary>
    public int? SourceSystemKey { get; init; }
    public string? SourceSystemName { get; init; }
    /// <summary>D-237: AccountInventory feeds only -- skip rows whose UserName is a group ("*... group*").</summary>
    public bool SkipGroupRows { get; init; }
    /// <summary>D-446: DNA feeds only -- replace all DNA data with the newest workbook, instead of merging each new one.</summary>
    public bool DnaReplaceAll { get; init; }
    /// <summary>D-435: the feed's own run times ("04:00,13:00"); null = DataFeedRunTime.</summary>
    public string? ScheduleTimes { get; init; }
    /// <summary>D-435: the days it runs ("Mon,Wed,Fri"); null = every day.</summary>
    public string? ScheduleDays { get; init; }
    /// <summary>D-435: when the schedule next runs it; null when the feed is disabled. Set by the list endpoint.</summary>
    public DateTime? NextRun { get; set; }
    public DataFeedRunSummary? LastRun { get; set; }
}

/// <summary>D-435: what the background service needs to know whether a feed is due.</summary>
public sealed record FeedScheduleRow(int DataFeedKey, string? ScheduleTimes, string? ScheduleDays);

public sealed class SaveDataFeedRequest
{
    public required string DisplayName { get; init; }
    public required string FeedType { get; init; }
    public required string FolderPath { get; init; }
    public required string FileNamePattern { get; init; }
    public int? ImportMappingProfileKey { get; init; }
    public bool IsEnabled { get; init; } = true;
    public int DisplayOrder { get; init; }
    /// <summary>D-212: required for AccountInventory, empty for every other feed type.</summary>
    public int? SourceSystemKey { get; init; }
    /// <summary>D-237: only for an AccountInventory feed.</summary>
    public bool SkipGroupRows { get; init; }
    /// <summary>D-446: only for a DNA feed.</summary>
    public bool DnaReplaceAll { get; init; }
    /// <summary>D-435: "HH:mm" times, comma-separated; null or blank = DataFeedRunTime.</summary>
    public string? ScheduleTimes { get; init; }
    /// <summary>D-435: day names, comma-separated; null = every day. Blank (no day chosen) is refused.</summary>
    public string? ScheduleDays { get; init; }
}

/// <summary>D-212: a dim_source_system row an AccountInventory feed can use.</summary>
public sealed class FeedSourceSystem
{
    public int SourceSystemKey { get; init; }
    public required string SourceSystemCode { get; init; }
    public required string SourceSystemName { get; init; }
}

public sealed class CreateSourceSystemRequest
{
    public required string SourceSystemCode { get; init; }
    public required string SourceSystemName { get; init; }
}

/// <summary>One web.data_feed_run row, without the (possibly large) ResultJson.</summary>
public class DataFeedRunSummary
{
    public long DataFeedRunKey { get; init; }
    public int DataFeedKey { get; init; }
    public required string TriggerType { get; init; }
    public string? TriggeredByName { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime? FinishedAt { get; init; }
    public required string Outcome { get; init; }
    public string? FileName { get; init; }
    public int? TotalRows { get; init; }
    public int? ErrorRows { get; init; }
    public string? Summary { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>A run with the import's own result (row errors included), as JSON.</summary>
public sealed class DataFeedRunDetail : DataFeedRunSummary
{
    public string? ResultJson { get; init; }
}

/// <summary>What the runner records for one feed when it finishes.</summary>
public sealed class NewDataFeedRun
{
    public int DataFeedKey { get; init; }
    public required string TriggerType { get; init; }
    public int? TriggeredBy { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime FinishedAt { get; init; }
    public required string Outcome { get; init; }
    public string? FileName { get; init; }
    public int? TotalRows { get; init; }
    public int? ErrorRows { get; init; }
    public string? Summary { get; init; }
    public string? ResultJson { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>The Test button's answer: can the app pool see the folder, which file would run, and its header.</summary>
public sealed class DataFeedTestResult
{
    public bool FolderFound { get; init; }
    public string? MatchedFile { get; init; }
    public DateTime? MatchedFileModified { get; init; }
    public int MatchingFileCount { get; init; }
    public IReadOnlyList<string> Columns { get; init; } = [];
    /// <summary>Required columns the file lacks for the feed's import (and mapping profile); empty when it has them all, or when no import was given.</summary>
    public IReadOnlyList<string> MissingColumns { get; init; } = [];
    public required string Message { get; init; }
}

/// <summary>The Data Sources page header: is a run going, is it business hours, when is the next nightly run.</summary>
public sealed class DataFeedStatus
{
    public bool IsRunning { get; init; }
    public string? RunningFeed { get; init; }
    public bool WithinBusinessHours { get; init; }
    public DateTime NextScheduledRun { get; init; }
}
