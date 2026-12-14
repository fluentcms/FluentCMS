using System.Xml.Linq;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Identity.Oidc;

// The Data Protection key ring in cms_data_protection_key, so that every instance reads what another protected. A host
// that persists the ring elsewhere keeps its own repository.
internal sealed class DataProtectionKeyRepository(IServiceScopeFactory scopes, TimeProvider time) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        return [.. context.Set<DataProtectionKey>().AsNoTracking().Select(key => key.Xml).AsEnumerable().Select(XElement.Parse)];
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);

        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        context.Add(new DataProtectionKey
        {
            Id = Guid.CreateVersion7(),
            FriendlyName = friendlyName,
            Xml = element.ToString(SaveOptions.DisableFormatting),
            CreatedAt = time.GetUtcNow(),
        });
        context.SaveChanges();
    }
}

// Whether the Data Protection key ring is encrypted at rest. Without an encryptor, anyone who reads the database can read the
// ring and with it forge the Identity cookie the authorize endpoint accepts; the startup report (#2793) lists it.
internal interface IDataProtectionStatus
{
    bool KeysEncrypted { get; }

    // An encryptor protects only the keys made after it was added: the older ones stay readable in the database (#4065).
    int StoredPlaintextKeys();
}

internal sealed class DataProtectionStatus(IOptions<KeyManagementOptions> options) : IDataProtectionStatus
{
    public bool KeysEncrypted => options.Value.XmlEncryptor is not null;

    public int StoredPlaintextKeys() => options.Value.XmlRepository is { } repository ? StoredKeyRing.CountPlaintextKeys(repository.GetAllElements()) : 0;
}

// Reads only the markers Data Protection writes around a key's material, never the material itself.
internal static class StoredKeyRing
{
    private const string Namespace = "http://schemas.asp.net/2015/03/dataProtection";

    // Data Protection marks the secret of a key it stores without an encryptor, and an encryptor wraps it in encryptedSecret,
    // naming the decryptor. NullXmlEncryptor wraps it too, with the secret inside as it was, so its keys are plaintext all the
    // same (#4112).
    private static readonly XName RequiresEncryption = XName.Get("requiresEncryption", Namespace);

    private static readonly XName EncryptedSecret = XName.Get("encryptedSecret", Namespace);

    private static readonly string NullDecryptor = typeof(NullXmlDecryptor).FullName!;

    public static int CountPlaintextKeys(IReadOnlyCollection<XElement> elements) => PlaintextKeys(elements).Count;

    // A revoked key no longer unprotects anything the host accepts, so only the keys still in use count.
    public static IReadOnlyList<Guid> PlaintextKeys(IReadOnlyCollection<XElement> elements)
    {
        HashSet<Guid> revoked = [];
        DateTimeOffset? revokedBefore = null;
        foreach (var revocation in elements.Where(element => element.Name == "revocation"))
        {
            var id = (string?)revocation.Element("key")?.Attribute("id");
            if (id == "*")
            {
                var date = (DateTimeOffset?)revocation.Element("revocationDate");
                revokedBefore = revokedBefore is null || date > revokedBefore ? date : revokedBefore;
            }
            else if (Guid.TryParse(id, out var key))
            {
                revoked.Add(key);
            }
        }

        List<Guid> plaintext = [];
        foreach (var key in elements.Where(element => element.Name == "key"))
        {
            if (Guid.TryParse((string?)key.Attribute("id"), out var id)
                && key.Descendants().Any(element => (string?)element.Attribute(RequiresEncryption) == "true" && element.Ancestors(EncryptedSecret).All(IsNullEncrypted))
                && !revoked.Contains(id)
                && !((DateTimeOffset?)key.Element("creationDate") <= revokedBefore))
            {
                plaintext.Add(id);
            }
        }

        return plaintext;
    }

    private static bool IsNullEncrypted(XElement secret) =>
        ((string?)secret.Attribute("decryptorType"))?.Split(',')[0].Trim() == NullDecryptor;
}
