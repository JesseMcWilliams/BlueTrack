using System.Xml.Linq;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueTrack.Api.Tests.Integration;

/// <summary>D-381: the Data Protection key ring in web.data_protection_key (Database/82).</summary>
public class DataProtectionKeyStoreTests
{
    [Fact]
    public void AnElementStored_IsReadBack()
    {
        var name = $"test-{Guid.NewGuid():N}";
        var repository = new SqlXmlRepository(new TestDbConnectionFactory());
        try
        {
            repository.StoreElement(new XElement("key", new XAttribute("id", name), new XElement("value", "x")), name);

            var read = Assert.Single(repository.GetAllElements(), e => (string?)e.Attribute("id") == name);
            Assert.Equal("x", read.Element("value")!.Value);
        }
        finally
        {
            using var connection = new SqlConnection(TestDatabase.ConnectionString);
            connection.Execute("DELETE FROM web.data_protection_key WHERE FriendlyName = @name", new { name });
        }
    }

    private static IDataProtector NewProcess()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDbConnectionFactory, TestDbConnectionFactory>();
        services.AddBlueTrackDataProtection();
        return services.BuildServiceProvider().GetDataProtector("D-381 test");
    }

    [Fact]
    public void WhatOneProcessProtects_AnotherReads_AndTheStoredKeysAreEncrypted()
    {
        // Two separate service providers stand for the API before and after a recycle: nothing is shared but the table.
        var protectedText = NewProcess().Protect("signed in");

        Assert.Equal("signed in", NewProcess().Unprotect(protectedText));

        using var connection = new SqlConnection(TestDatabase.ConnectionString);
        var keys = connection.Query<string>("SELECT Xml FROM web.data_protection_key WHERE FriendlyName LIKE 'key-%'").ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, xml =>
        {
            // DPAPI for this machine: the key's secret is never stored as it is.
            Assert.Contains("DpapiXmlDecryptor", xml);
            Assert.DoesNotContain("<masterKey", xml);
        });
    }
}
