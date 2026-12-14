using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace FluentCMS.Core.IntegrationTests.Diagnostics;

// Keys of the Data Protection key ring as Data Protection stores them, with material that a test can look for.
internal static class StoredKeys
{
    public static readonly string KeyMaterial = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    // A key as Data Protection stores it without an encryptor.
    public static XElement PlaintextKey(Guid id, DateTimeOffset created) => XElement.Parse($"""
        <key id="{id}" version="1">
          <creationDate>{created:O}</creationDate>
          <activationDate>{created:O}</activationDate>
          <expirationDate>{created.AddDays(90):O}</expirationDate>
          <descriptor deserializerType="Microsoft.AspNetCore.DataProtection.AuthenticatedEncryption.ConfigurationModel.AuthenticatedEncryptorDescriptorDeserializer, Microsoft.AspNetCore.DataProtection">
            <descriptor>
              <encryption algorithm="AES_256_CBC" />
              <validation algorithm="HMACSHA256" />
              <masterKey p4:requiresEncryption="true" xmlns:p4="http://schemas.asp.net/2015/03/dataProtection">
                <!-- Warning: the key below is in an unencrypted form. -->
                <value>{KeyMaterial}</value>
              </masterKey>
            </descriptor>
          </descriptor>
        </key>
        """);

    public static XElement Revocation(string id, DateTimeOffset date) => XElement.Parse($"""
        <revocation version="1">
          <revocationDate>{date:O}</revocationDate>
          <key id="{id}" />
          <reason>test</reason>
        </revocation>
        """);
}

// An encryptor that is not NullXmlEncryptor, as a certificate's is, without a certificate: what it writes is not readable as
// it is, and it reads it back.
internal sealed class SealingXmlEncryptor : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement) =>
        new(new XElement("sealed", Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting)))), typeof(SealingXmlDecryptor));
}

internal sealed class SealingXmlDecryptor : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement) => XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encryptedElement.Value)));
}
