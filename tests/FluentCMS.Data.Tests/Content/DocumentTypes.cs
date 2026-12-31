using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Schema;
using Xunit;
using Xunit.v3;

namespace FluentCMS.Data.Tests.Content;

// On a class of tests that derives from the tests of a type with tables: every ServiceDatabase it makes has its types defined
// at run time, so that the same tests hold for the document storage.
[AttributeUsage(AttributeTargets.Class)]
internal sealed class DocumentStorageAttribute : Attribute
{
    // Marks every field that can be as indexed, so that the queries go by the index rows.
    public bool Indexed { get; set; }
}

internal static class DocumentTypes
{
    public const string BlockFields = "A filter does not reach the fields inside the blocks of a document type.";
    public const string Columns = "The SQL names the columns of a table.";
    public const string Classes = "A class is a type with tables.";
    public const string Raw = "The test writes a column of its own.";

    private static readonly HashSet<string> Indexable = ["text", "longText", "slug", "email", "url", "select", "integer", "decimal", "boolean", "date", "dateTime"];

    private static DocumentStorageAttribute? Mode => TestContext.Current.TestClass is IXunitTestClass test ? test.Class.GetCustomAttribute<DocumentStorageAttribute>(inherit: false) : null;

    public static bool AreOn => Mode is not null;

    public static void Skip(string why) => Assert.SkipWhen(AreOn, why);

    // Every index row is there, as when the types had their indexes before their first entry.
    public static IndexState Whole(SchemaModel schema) =>
        IndexState.None.Under(schema, 1, schema.ContentTypes.Select(type => type.Id).OfType<string>().ToHashSet()).State;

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
                if (Mode!.Indexed && Indexable.Contains((string)field["type"]!) && (bool?)field["multiple"] != true)
                {
                    field["indexed"] = true;
                }
            }
        }

        return SampleSchema.NewBuilder().AddRuntimeDefinitions(definitions.ToJsonString()).Build();

        string Id(char kind) => string.Create(CultureInfo.InvariantCulture, $"{kind}{++number:0000000}");
    }
}
