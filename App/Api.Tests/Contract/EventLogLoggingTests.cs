using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-377: the API's test hosts (Development) don't write to the Windows Application log; an installed site still does.</summary>
public class EventLogLoggingTests(BlueTrackWebApplicationFactory factory) : IClassFixture<BlueTrackWebApplicationFactory>
{
    [Fact]
    public void TheTestHost_HasNoEventLogProvider()
    {
        Assert.NotEmpty(factory.Services.GetServices<ILoggerProvider>());
        Assert.DoesNotContain(factory.Services.GetServices<ILoggerProvider>(), p => p is EventLogLoggerProvider);
    }

    [Fact]
    public void TheDefaultBuilder_RegistersTheEventLogProvider_TheWayProgramRemovesIt()
    {
        // Program.cs removes the provider by its registration (ILoggerProvider, implemented by EventLogLoggerProvider).
        // If the framework ever registers it another way, this fails rather than the test hosts quietly logging again;
        // Production (IIS) keeps it, since only Development removes it.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });

        Assert.Contains(builder.Services, d => d.ServiceType == typeof(ILoggerProvider) && d.ImplementationType == typeof(EventLogLoggerProvider));
    }
}
