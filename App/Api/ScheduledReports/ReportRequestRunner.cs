using System.Text.Json;
using BlueTrack.Api.Security;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace BlueTrack.Api.ScheduledReports;

/// <summary>The answer to an in-process report request.</summary>
public sealed record ReportResponse(int StatusCode, byte[] Body, string? FileName, string? ProblemTitle, string? ProblemDetail);

/// <summary>
/// D-444: requests a report's own export endpoint inside BlueTrack, as the
/// subscriber (ScheduledRunFeature), through the same pipeline a browser's
/// request takes: the endpoint's permission, the subscriber's Safes, its
/// filters, the export row limit and its ReportExport audit entry all apply
/// unchanged. Nothing goes over the network.
/// </summary>
public sealed class ReportRequestRunner(IServiceScopeFactory scopeFactory, ReportRequestPipeline pipeline, IHttpContextAccessor httpContextAccessor)
{
    /// <summary>The format the save-time check asks for: no endpoint knows it, so an allowed export answers 400 "Invalid export format".</summary>
    public const string ProbeFormat = "probe";
    public const string InvalidFormatTitle = "Invalid export format";

    /// <summary>The page's query string without format, in a stable order; null when it can't be read.</summary>
    public static string? CleanQuery(string? query)
    {
        try
        {
            var parsed = QueryHelpers.ParseQuery(string.IsNullOrEmpty(query) ? "" : query.StartsWith('?') ? query : "?" + query);
            var builder = new QueryBuilder();
            foreach (var (key, values) in parsed.Where(p => !string.Equals(p.Key, "format", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                foreach (var value in values) builder.Add(key, value ?? "");
            }
            return builder.ToQueryString().Value?.TrimStart('?') ?? "";
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return null;
        }
    }

    public async Task<ReportResponse> RunAsync(ScheduledRunFeature run, string exportPath, string query, string format, CancellationToken cancellationToken = default)
    {
        var next = pipeline.Pipeline ?? throw new InvalidOperationException("The request pipeline isn't built yet.");
        // A flow of its own: nothing of the caller's (its request, its Safe scope) leaks in, and
        // setting the HttpContext here doesn't clear the caller's own (HttpContextAccessor clears the holder it replaces).
        Task<ReportResponse> task;
        using (ExecutionContext.SuppressFlow())
        {
            task = Task.Run(() => RunCoreAsync(next, run, exportPath, query, format, cancellationToken), cancellationToken);
        }
        return await task;
    }

    private async Task<ReportResponse> RunCoreAsync(RequestDelegate next, ScheduledRunFeature run, string exportPath, string query, string format, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = exportPath;
        var parsed = QueryHelpers.ParseQuery("?" + query);
        var builder = new QueryBuilder();
        foreach (var (key, values) in parsed)
        {
            foreach (var value in values) builder.Add(key, value ?? "");
        }
        builder.Add("format", format);
        context.Request.QueryString = builder.ToQueryString();
        context.Request.Headers[RequireApiRequestHeaderMiddleware.HeaderName] = RequireApiRequestHeaderMiddleware.HeaderValue;
        context.RequestAborted = cancellationToken;
        using var body = new MemoryStream();
        context.Response.Body = body;
        context.Features.Set(run);

        httpContextAccessor.HttpContext = context;
        try
        {
            await next(context);
        }
        finally
        {
            httpContextAccessor.HttpContext = null;
        }

        var bytes = body.ToArray();
        var status = context.Response.StatusCode;
        if (status == StatusCodes.Status200OK)
        {
            string? fileName = null;
            if (ContentDispositionHeaderValue.TryParse(context.Response.Headers.ContentDisposition.ToString(), out var disposition))
            {
                fileName = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
            }
            return new ReportResponse(status, bytes, fileName, null, null);
        }

        string? title = null, detail = null;
        if (bytes.Length > 0 && context.Response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                using var document = JsonDocument.Parse(bytes);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (document.RootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) title = t.GetString();
                    if (document.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) detail = d.GetString();
                }
            }
            catch (JsonException)
            {
                // Not a problem document: the status says enough.
            }
        }
        return new ReportResponse(status, [], null, title, detail);
    }
}
