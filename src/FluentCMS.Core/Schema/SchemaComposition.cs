using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// One model of the host's types and one document of runtime definitions (decision record 0017). The types a model took from
// earlier definitions are left out, so the model in force can be composed again with a changed document.
internal static class SchemaComposition
{
    public static SchemaModel Compose(SchemaModel host, string definitions) =>
        new SchemaBuilder(host.FieldTypes).AddHostTypes(host).AddRuntimeDefinitions(definitions).Build();
}
