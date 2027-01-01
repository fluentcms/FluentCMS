using System.Text;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Plugins.ContentTypes.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The types by what a person calls them: as the menu names them where the shell knows them, or else by the display name, or
// the name as words.
public sealed class TypeNames(IReadOnlyList<TypeSummary> types, SchemaDescription? schema, IAdminSchema labels)
{
    public IReadOnlyList<TypeSummary> Types { get; } = types;

    public string Of(TypeSummary type) => Of(type.Kind, type.Name);

    public string Of(string kind, string name) => Types.FirstOrDefault(type => type.Name == name && type.Kind == kind) is { Origin: TypeKinds.Runtime } made
        ? made.DisplayName ?? Readable(name)
        : Served(kind, name) is { } served ? labels.TypeLabel(served) : Readable(name);

    // A target of a relation names a collection or a singleton, which share their names.
    public string OfEntries(string name) => Types.FirstOrDefault(type => type.Name == name && TypeKinds.HoldsEntries(type.Kind)) is { } type ? Of(type) : Readable(name);

    public TypeSummary? Find(string kind, string name) => Types.FirstOrDefault(type => type.Name == name && type.Kind == kind);

    // The address of a type says its kind when a type of another kind has the name too. With a field, its form opens there.
    public string Address(string kind, string name, string? part = null, string? field = null) => TypeRoutes.Type(name, kind, part, field, IsShared(kind, name));

    public bool IsShared(string kind, string name) => Types.Any(type => type.Name == name && type.Kind != kind);

    public SchemaTypeDescription? Served(string kind, string name) => kind switch
    {
        TypeKinds.Component => schema?.Components,
        TypeKinds.Block => schema?.Blocks,
        _ => schema?.Types,
    } is { } described ? described.FirstOrDefault(type => type.Name == name) : null;

    public static string Of(TypeDraft type) => string.IsNullOrWhiteSpace(type.DisplayName) ? Readable(type.Name) : type.DisplayName;

    // The label of a field, or its camelCase name as words: publishedOn is "Published on".
    public static string Field(FieldDraft field) => string.IsNullOrWhiteSpace(field.Label) ? Words(field.Name) : field.Label;

    public static string Words(string camelCase)
    {
        var words = new StringBuilder(camelCase.Length + 4);
        foreach (var character in camelCase)
        {
            if (char.IsUpper(character) && words.Length > 0)
            {
                words.Append(' ').Append(char.ToLowerInvariant(character));
            }
            else
            {
                words.Append(character);
            }
        }

        return Readable(words.ToString());
    }

    // A kebab-case name as words, with a capital first letter.
    public static string Readable(string name)
    {
        var words = name.Replace('-', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }
}
