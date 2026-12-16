using BlueTrack.Api.Auth;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BlueTrack.Api.Tests.Contract;

/// <summary>D-381: the API keeps its Data Protection keys in the database, encrypted with DPAPI.</summary>
public class DataProtectionWiringTests : IClassFixture<BlueTrackWebApplicationFactory>
{
    private readonly BlueTrackWebApplicationFactory _factory;

    public DataProtectionWiringTests(BlueTrackWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void TheApi_KeepsItsKeysInTheDatabase_EncryptedForThisMachine()
    {
        var options = _factory.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;

        Assert.IsType<SqlXmlRepository>(options.XmlRepository);
        Assert.IsType<DpapiXmlEncryptor>(options.XmlEncryptor);
    }
}
