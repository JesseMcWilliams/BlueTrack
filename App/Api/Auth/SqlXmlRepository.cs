using System.Xml.Linq;
using BlueTrack.Api.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace BlueTrack.Api.Auth;

/// <summary>
/// D-381: the Data Protection key ring in web.data_protection_key (Database/82), so the keys that protect the
/// sign-in cookie survive a recycle, a restart and a new app pool account. The framework calls these
/// synchronously: at start, when it first needs a key, and when it makes a new one (every 90 days).
/// </summary>
public sealed class SqlXmlRepository(IDbConnectionFactory connectionFactory) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = connectionFactory.Create();
        return connection.Query<string>("SELECT Xml FROM web.data_protection_key ORDER BY DataProtectionKeyId")
            .Select(xml => XElement.Parse(xml)).ToList().AsReadOnly();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var connection = connectionFactory.Create();
        connection.Execute("INSERT INTO web.data_protection_key (FriendlyName, Xml) VALUES (@friendlyName, @xml)",
            new { friendlyName, xml = element.ToString(SaveOptions.DisableFormatting) });
    }
}

public static class DataProtectionExtensions
{
    /// <summary>
    /// D-381: one application name, so the keys don't depend on the folder the site is installed in; the keys kept in
    /// the database; and each key's secret encrypted with DPAPI for this machine (the API runs only on Windows), so a
    /// copy of the table or a backup is no use elsewhere. Needs an <see cref="IDbConnectionFactory"/>.
    /// </summary>
    public static IServiceCollection AddBlueTrackDataProtection(this IServiceCollection services)
    {
        var builder = services.AddDataProtection().SetApplicationName("BlueTrack");
        if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi(protectToLocalMachine: true);
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(provider =>
            new ConfigureOptions<KeyManagementOptions>(options => options.XmlRepository = new SqlXmlRepository(provider.GetRequiredService<IDbConnectionFactory>())));
        return services;
    }
}
