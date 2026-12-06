using System.Security.Cryptography.X509Certificates;
using FluentCMS.Core.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace FluentCMS.Core.Identity.Oidc;

// A certificate the configuration gives the authorization server, as 'fluentcms keys list' and the startup report name it.
internal sealed record ConfiguredCertificate(string Thumbprint, bool Signs, DateTimeOffset NotBefore, DateTimeOffset NotAfter);

// The certificates of FluentCms:Security, loaded once: the options of OpenIddict are built many times, and each load would
// open the files again and leave certificates behind. SigningCertificate signs. PreviousSigningCertificates are accepted and
// listed in the key set and never sign, so they are kept without their private keys: the previous certificate for the
// overlap after it was replaced, and the next one for the lead before it becomes the signing certificate (ADR 0008).
internal sealed class SigningCertificates(SecurityOptions security) : IDisposable
{
    public const string Key = $"{FluentCmsOptions.Section}:{SecurityOptions.Section}:{nameof(SecurityOptions.SigningCertificate)}";

    public const string PreviousKey = $"{FluentCmsOptions.Section}:{SecurityOptions.Section}:{nameof(SecurityOptions.PreviousSigningCertificates)}";

    private readonly Lazy<X509Certificate2?> _signing = new(() => security.SigningCertificate.IsConfigured ? security.SigningCertificate.Load() : null);
    private readonly Lazy<IReadOnlyList<X509Certificate2>> _validating = new(() => LoadValidating(security));
    private readonly Lock _sync = new();
    private RsaSecurityKey? _outsideValidity;
    private X509SecurityKey? _signingKey;
    private IReadOnlyList<X509SecurityKey>? _validationKeys;

    // The certificate that signs, with its private key; null while a generated key signs.
    public X509SecurityKey? SigningKey => _signingKey ??= _signing.Value is { } certificate ? new X509SecurityKey(certificate) : null;

    // The key that signs at this moment. A certificate that has left its validity period since the host started goes on
    // signing until the restart, which refuses it, as it did when the options were built once. It is handed over as its RSA
    // key then, since OpenIddict builds no options whose every signing key is a certificate outside its validity period.
    public SecurityKey? SigningKeyAt(DateTimeOffset now)
    {
        if (SigningKey is not { Certificate: var certificate } key || IsValid(certificate, now))
        {
            return SigningKey;
        }

        lock (_sync)
        {
            return _outsideValidity ??= new RsaSecurityKey(certificate.GetRSAPrivateKey()!) { KeyId = key.KeyId };
        }
    }

    // The signing certificate when it is outside its validity period at this moment.
    public ConfiguredCertificate? UnusableAt(DateTimeOffset now) =>
        _signing.Value is { } signing && !IsValid(signing, now) ? Describe(signing, signs: true) : null;

    // One key per certificate that only validates. One listed twice, or listed while it is also the signing certificate,
    // counts once, so no kid is in the key set twice.
    public IReadOnlyList<X509SecurityKey> ValidationKeys =>
        _validationKeys ??= [.. _validating.Value.Where(certificate => !Signs(certificate)).Select(certificate => new X509SecurityKey(certificate))];

    public IReadOnlyList<ConfiguredCertificate> Describe()
    {
        List<ConfiguredCertificate> certificates = [];
        if (_signing.Value is { } signing)
        {
            certificates.Add(Describe(signing, signs: true));
        }

        certificates.AddRange(_validating.Value.Where(certificate => !Signs(certificate)).Select(certificate => Describe(certificate, signs: false)));
        return certificates;
    }

    public void Dispose()
    {
        _outsideValidity?.Rsa?.Dispose();
        if (_signing.IsValueCreated)
        {
            _signing.Value?.Dispose();
        }

        if (_validating.IsValueCreated)
        {
            foreach (var certificate in _validating.Value)
            {
                certificate.Dispose();
            }
        }
    }

    private bool Signs(X509Certificate2 certificate) =>
        _signing.Value is { } signing && string.Equals(signing.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase);

    private static bool IsValid(X509Certificate2 certificate, DateTimeOffset now) =>
        certificate.NotBefore.ToUniversalTime() <= now && certificate.NotAfter.ToUniversalTime() >= now;

    private static ConfiguredCertificate Describe(X509Certificate2 certificate, bool signs) =>
        new(certificate.Thumbprint, signs, certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime());

    private static List<X509Certificate2> LoadValidating(SecurityOptions security)
    {
        List<X509Certificate2> certificates = [];
        foreach (var (entry, index) in security.ConfiguredPreviousSigningCertificates)
        {
            using var loaded = entry.Load($"{nameof(SecurityOptions.PreviousSigningCertificates)}:{index}", privateKey: false);
            if (!certificates.Exists(certificate => string.Equals(certificate.Thumbprint, loaded.Thumbprint, StringComparison.OrdinalIgnoreCase)))
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(loaded.RawData));
            }
        }

        return certificates;
    }
}

// A signing certificate outside its validity period stops the host when it starts: FluentCMS, and no longer the order
// OpenIddict gives the certificates, decides that it signs. A command starts no host and signs nothing, so it runs, and
// 'fluentcms keys list' names the certificate. One that expires while the host runs signs until the restart.
internal sealed class SigningCertificateValidity(SigningCertificates certificates, SecurityOptions security, TimeProvider time) : IHostedLifecycleService
{
    public static string Refusal(ConfiguredCertificate certificate, string? path) =>
        $"{SigningCertificates.Key}:{nameof(SigningCertificateOptions.Path)} is '{path}', a certificate (thumbprint {certificate.Thumbprint}) that is valid from {certificate.NotBefore:u} to {certificate.NotAfter:u} only, so it cannot sign now. Set the certificate that signs there; one that is not yet valid, or one that has expired and whose tokens are still good, belongs under {SigningCertificates.PreviousKey}.";

    public Task StartingAsync(CancellationToken cancellationToken) =>
        certificates.UnusableAt(time.GetUtcNow()) is { } unusable
            ? throw new FluentCmsConfigurationException(OidcErrorCodes.SigningCertificateUnusable, Refusal(unusable, security.SigningCertificate.Path))
            : Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
