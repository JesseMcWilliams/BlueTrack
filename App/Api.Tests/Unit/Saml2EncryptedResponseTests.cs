using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BlueTrack.Api.Auth;
using BlueTrack.Api.Models;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.MvcCore;
using ITfoxtec.Identity.Saml2.Schemas;
using System.ServiceModel.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace BlueTrack.Api.Tests.Unit;

/// <summary>
/// D-447: which encrypted SAML responses BlueTrack accepts. A stand-in identity provider signs and encrypts a
/// response; BlueTrack's own configuration (Saml2ConfigurationFactory.Build) reads it with the same calls as
/// Saml2Controller.Acs. RSA-OAEP is accepted; RSA-1.5 is refused, and only because of the encryption method.
/// Certificates are made in memory, never added to a store.
/// </summary>
public sealed class Saml2EncryptedResponseTests : IDisposable
{
    private const string IdpEntityId = "https://idp.example.com/saml";
    private const string SpEntityId = "https://bluetrack.example.com/BlueTrack";
    private const string UserName = "test.user@example.com";
    private const string GroupClaimType = "http://schemas.xmlsoap.org/claims/Group";
    private const string GroupName = "BlueTrack-Test";

    private readonly X509Certificate2 _idpCertificate = RsaCertificate("CN=Test IdP");
    private readonly X509Certificate2 _spCertificate = RsaCertificate("CN=Test SP");

    public void Dispose()
    {
        _idpCertificate.Dispose();
        _spCertificate.Dispose();
    }

    [Theory]
    [InlineData(Saml2EncryptionAlgorithms.XmlEncRSAOAEPUrl)]
    [InlineData(Saml2EncryptionAlgorithms.XmlEncRSAOAEP11Url)]
    public async Task RsaOaep_IsAccepted(string keyEncryption)
    {
        var response = EncryptedResponse(keyEncryption);

        Assert.Equal(UserName, await SignInAsync(BlueTrackConfig(), response));
    }

    [Fact]
    public async Task Rsa15_IsRefused_BecauseOfTheAlgorithm()
    {
        var response = EncryptedResponse(Saml2EncryptionAlgorithms.XmlEncRSA15Url);

        var error = await Record.ExceptionAsync(() => SignInAsync(BlueTrackConfig(), response));

        Assert.NotNull(error);
        Assert.Contains(Saml2EncryptionAlgorithms.XmlEncRSA15Url, error.ToString());
    }

    [Fact]
    public async Task Rsa15_WouldBeAccepted_WithoutTheBlock()
    {
        // The control for the test above: the same kind of response is otherwise valid.
        var response = EncryptedResponse(Saml2EncryptionAlgorithms.XmlEncRSA15Url);
        var config = BlueTrackConfig();
        Assert.True(config.DisallowedDecryptionAlgorithms.Remove(Saml2EncryptionAlgorithms.XmlEncRSA15Url));

        Assert.Equal(UserName, await SignInAsync(config, response));
    }

    [Fact]
    public async Task AnotherSigner_IsRefused()
    {
        // The signature is still checked although these tests skip the certificate's trust chain.
        using var stranger = RsaCertificate("CN=Not the IdP");
        var response = EncryptedResponse(Saml2EncryptionAlgorithms.XmlEncRSAOAEPUrl, stranger);

        await Assert.ThrowsAsync<ITfoxtec.Identity.Saml2.Cryptography.InvalidSignatureException>(() => SignInAsync(BlueTrackConfig(), response));
    }

    private Saml2Configuration BlueTrackConfig()
    {
        var config = Saml2ConfigurationFactory.Build(
            new SamlProviderSettings
            {
                SpEntityId = SpEntityId,
                IdpEntityId = IdpEntityId,
                IdpSingleSignOnDestination = "https://idp.example.com/sso"
            },
            _idpCertificate, _spCertificate, new SamlTokenReplayCache(TimeProvider.System));
        // The only change: Windows can't trust a certificate made for one test.
        config.CertificateValidationMode = X509CertificateValidationMode.None;
        return config;
    }

    /// <summary>The response an identity provider would POST, as XML with its assertion encrypted for BlueTrack.</summary>
    private string EncryptedResponse(string keyEncryption, X509Certificate2? signer = null)
    {
        var idp = new Saml2Configuration
        {
            Issuer = IdpEntityId,
            SigningCertificate = signer ?? _idpCertificate,
            EncryptionCertificate = _spCertificate,
            KeyEncryptionAlgorithm = keyEncryption,
            AuthnResponseSignType = Saml2AuthnResponseSignTypes.SignAssertion
        };
        var response = new Saml2AuthnResponse(idp)
        {
            Status = Saml2StatusCodes.Success,
            Destination = new Uri("https://bluetrack.example.com/BlueTrack/api/auth/saml/acs"),
            NameId = new Microsoft.IdentityModel.Tokens.Saml2.Saml2NameIdentifier(UserName),
            ClaimsIdentity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserName), new Claim(GroupClaimType, GroupName)])
        };
        response.CreateSecurityToken(SpEntityId);

        var xml = new Saml2PostBinding().Bind(response).XmlDocument.OuterXml;
        Assert.Contains("EncryptedAssertion", xml);
        Assert.Contains($"\"{keyEncryption}\"", xml);
        Assert.DoesNotContain(UserName, xml);
        return xml;
    }

    /// <summary>The steps of Saml2Controller.Acs up to the session; returns the signed-in user's name identifier.</summary>
    private static async Task<string?> SignInAsync(Saml2Configuration config, string responseXml)
    {
        var context = new DefaultHttpContext();
        var body = Encoding.UTF8.GetBytes("SAMLResponse=" + Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(responseXml))));
        context.Request.Method = "POST";
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;

        var request = await context.Request.ToGenericHttpRequestAsync(validate: true);
        var binding = new Saml2PostBinding();
        var response = new Saml2AuthnResponse(config);
        binding.ReadSamlResponse(request, response);
        Assert.Equal(Saml2StatusCodes.Success, response.Status);
        binding.Unbind(request, response);
        Assert.Equal(GroupName, response.ClaimsIdentity.FindFirst(GroupClaimType)?.Value);
        return response.ClaimsIdentity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }

    private static X509Certificate2 RsaCertificate(string name)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }
}
