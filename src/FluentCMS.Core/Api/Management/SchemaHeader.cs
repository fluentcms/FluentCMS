using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using FluentCMS.Core.Schema;
using FluentCMS.Schema;

namespace FluentCMS.Core.Api.Management;

// The header that tells a client which schema the host serves, so that one that holds /schema reads it again only when it
// changed. The value is the SHA-256, as lowercase hex, of what /schema answers for the whole model, before it is narrowed to
// the caller: the same on every instance with the same schema, and another one after any change /schema shows. The hash of
// SchemaSnapshot leaves out the origin, the storage and the reverse sides of the relations, so it is not that value.
internal static class SchemaHeader
{
    public const string Name = "X-Cms-Schema";

    private static readonly ConditionalWeakTable<SchemaModel, string> Values = [];

    public static string ValueOf(SchemaModel schema) => Values.GetValue(schema, static model =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(SchemaDescriber.Describe(model), SchemaEndpoints.Options))));
}
