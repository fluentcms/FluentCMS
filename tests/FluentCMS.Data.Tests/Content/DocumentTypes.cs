using System.Globalization;
using System.Text.Json.Nodes;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Schema;
using Xunit;
using Xunit.v3;

namespace FluentCMS.Data.Tests.Content;

// On a class of tests that derives from the tests of a type with tables: every ServiceDatabase it makes has its types defined
// at run time, so that the same tests hold for the document storage.
[AttributeUsage(AttributeTargets.Class)]
internal sealed class DocumentStorageAttribute : Attribute;

internal static class DocumentTypes
{
    public const string Unindexed = "The fields of a document type cannot be filtered or sorted yet (#4307).";
    public const string Unique = "A document type does not hold its unique values to one entry yet (#4309).";
    public const string Classes = "A class is a type with tables.";
    public const string Raw = "The test writes a column of its own.";

    public static bool AreOn => TestContext.Current.TestClass is IXunitTestClass test && test.Class.IsDefined(typeof(DocumentStorageAttribute), inherit: false);

    public static void Skip(string why) => Assert.SkipWhen(AreOn, why);

    // The same types with ids, written by hand here since nothing assigns them yet: t or f and a number.
    public static SchemaModel Of(SchemaModel schema)
    {
        var definitions = JsonNode.Parse(SchemaSnapshot.Of(schema).Json)!.AsObject();
        var number = 0;
        foreach (var type in definitions.Select(section => section.Value).OfType<JsonArray>().SelectMany(types => types).OfType<JsonObject>())
        {
            type["id"] = Id('t');
            foreach (var field in type["fields"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                field["id"] = Id('f');
            }
        }

        return SampleSchema.NewBuilder().AddRuntimeDefinitions(definitions.ToJsonString()).Build();

        string Id(char kind) => string.Create(CultureInfo.InvariantCulture, $"{kind}{++number:0000000}");
    }
}
