using System.Text.Json.Nodes;
using FluentCMS.Components;
using FluentCMS.Plugins.ContentTypes.Admin.Api;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

public enum PlanTone
{
    Free,
    Warning,
    Danger,
}

// Field is the key of the field "Edit" opens, and empty for the settings of the type; null offers nothing to edit. Code is that
// of a refusal, for who looks it up.
public sealed record PlanLine(PlanTone Tone, FlIconDefinition Icon, string Title, string? Text = null, string? Field = null, string? Code = null);

public sealed record PlanLines(IReadOnlyList<PlanLine> Refused, IReadOnlyList<PlanLine> First, IReadOnlyList<PlanLine> Free)
{
    public int Count => Refused.Count + First.Count + Free.Count;
}

// A plan as the lines a person reads (admin/design/types-review.html): what is refused, what to know first, and what changes no
// entry. The plan says what changes and what it touches; the two states of each type say from what and to what.
internal sealed class PlanReader(FieldCatalogue catalogue, TypeNames names, IStringLocalizer<ContentTypesResources> L)
{
    private static readonly string[] OnOff = ["searchable", "readOnly", "hidden", "ordered", "multiple", "localizable"];

    // Named says the type in each line, for an import of several.
    public PlanLines Read(TypePlan plan, IReadOnlyList<TypeDraft> before, IReadOnlyList<TypeDraft> after, long? entries, bool named)
    {
        List<PlanLine> first = [], free = [];
        foreach (var change in plan.Changes)
        {
            foreach (var line in Lines(change, before, after, entries))
            {
                var shown = named && (change.Field is not null || change.Kind is "typeChanged" or "fieldsReordered") ? line with { Title = L["Types.Plan.OfType", TypeName(change, after), line.Title] } : line;
                (shown.Tone == PlanTone.Free ? free : first).Add(shown);
            }
        }

        return new PlanLines([.. plan.Problems.Select(problem => Refused(problem, after, named))], first, free);
    }

    private PlanLine Refused(TypeProblem problem, IReadOnlyList<TypeDraft> after, bool named)
    {
        var type = after.FirstOrDefault(draft => draft.Name == problem.Type) ?? (after.Count == 1 ? after[0] : null);
        var field = problem.Field is { } name ? type?.Fields.FirstOrDefault(draft => draft.Name == name) : null;
        var title = field is not null ? TypeNames.Field(field) : type is not null && !named ? L["Types.Plan.TheType"].Value : type is not null ? Label(type) : problem.Type ?? L["Types.Plan.TheType"];
        return new PlanLine(PlanTone.Danger, FlIcons.CircleAlert, named && field is not null ? L["Types.Plan.OfType", Label(type!), title] : title, problem.Message, field?.Key ?? "", problem.Code);
    }

    private List<PlanLine> Lines(TypeChange change, IReadOnlyList<TypeDraft> before, IReadOnlyList<TypeDraft> after, long? entries)
    {
        var now = after.FirstOrDefault(type => type.Kind == change.TypeKind && type.Name == change.Type);
        var was = before.FirstOrDefault(type => type.Kind == change.TypeKind && (type.Name == (change.Kind == "typeRenamed" ? change.FormerName : change.Type)
            || now?.Settings["id"] is { } id && JsonNode.DeepEquals(type.Settings["id"], id)));

        switch (change.Kind)
        {
            case "typeAdded":
                return [new(PlanTone.Free, FlIcons.Plus, L[$"Types.Plan.TypeAdded.{change.TypeKind}", TypeName(change, after)], L["Types.Plan.FieldCount", now?.Fields.Count ?? 0])];
            case "typeRenamed":
                return [new(PlanTone.Warning, FlIcons.TriangleAlert, L["Types.Plan.TypeRenamed", TypeName(change, after), change.FormerName ?? "", change.Type], L["Types.Plan.TypeRenamedText"], "")];
            case "typeRetired" or "typeRestored":
                return [new(PlanTone.Warning, FlIcons.TriangleAlert, L[$"Types.Plan.{(change.Kind == "typeRetired" ? "TypeRetired" : "TypeRestored")}", TypeName(change, after)])];
            case "typeChanged":
                return [TypeLine(change, was, now)];
            case "fieldsReordered":
                return [new(PlanTone.Free, FlIcons.ArrowUpDown, L["Types.Plan.Reordered"], L["Types.Plan.ReorderedText"])];
        }

        var field = now is null ? null : now.Fields.FirstOrDefault(draft => change.FieldId is not null && draft.Id == change.FieldId) ?? now.Fields.FirstOrDefault(draft => draft.Name == change.Field);
        var former = was is null || field is null ? null : was.Fields.Concat(was.RetiredFields).FirstOrDefault(draft => draft.Key == field.Key);
        var label = field is not null ? TypeNames.Field(field) : was?.Fields.FirstOrDefault(draft => draft.Id == change.FieldId) is { } gone ? TypeNames.Field(gone) : TypeNames.Words(change.Field ?? "");
        var key = field?.Key;
        switch (change.Kind)
        {
            case "fieldAdded":
                return [Added(change, field, now, label, entries)];
            case "fieldRenamed":
                return [new(PlanTone.Warning, FlIcons.TriangleAlert, L["Types.Plan.FieldRenamed", label, change.FormerName ?? "", change.Field ?? ""], L["Types.Plan.FieldRenamedText"], key)];
            case "fieldRetired":
                return [new(PlanTone.Warning, FlIcons.TriangleAlert, L["Types.Plan.FieldRetired", label], L["Types.Plan.FieldRetiredText"])];
            case "fieldRestored":
                return [new(PlanTone.Free, FlIcons.Undo2, L["Types.Plan.FieldRestored", label], null, key)];
            case "fieldChanged" when change.Property == "display":
                return Display(former, field, label);
            case "fieldChanged":
                return [FieldLine(change, former, field, now?.Fields ?? [], label, entries) with { Field = key }];
            default:
                return [new(PlanTone.Free, FlIcons.Pencil, label, null, key)];
        }
    }

    private PlanLine Added(TypeChange change, FieldDraft? field, TypeDraft? type, string label, long? entries)
    {
        if (field is null || type is null)
        {
            return new(PlanTone.Free, FlIcons.Plus, L["Types.Plan.FieldAdded", label]);
        }

        var name = FieldTexts.TypeName(field.Type, catalogue, L);
        var what = FormParts.HasParts(type.Fields) ? $"{name}, {FieldTexts.Place(field, L)}" : name;
        var text = entries is > 0
            ? L[entries == 1 ? "Types.Plan.FieldAddedTextOne" : "Types.Plan.FieldAddedText", what, Number(entries.Value), field.Name].Value
            : L["Types.Plan.FieldAddedNone", what, field.Name].Value;
        return change.Effect != "none" && change.Entries is > 0 and var count
            ? new(PlanTone.Warning, FlIcons.TriangleAlert, L["Types.Plan.FieldAddedRequired", label], $"{text} {L[count == 1 ? "Types.Plan.FieldAddedNeedsOne" : "Types.Plan.FieldAddedNeeds", Number(count)]}", field.Key)
            : new(PlanTone.Free, FlIcons.Plus, L["Types.Plan.FieldAdded", label], text, field.Key);
    }

    private PlanLine FieldLine(TypeChange change, FieldDraft? was, FieldDraft? now, IReadOnlyList<FieldDraft> fields, string label, long? entries)
    {
        var property = change.Property ?? "";
        var on = now?.Flag(property) == true;
        switch (property)
        {
            case "required" when on:
                return change.Entries is > 0 and var without
                    ? Warned(L["Types.Plan.Required", label], Without(without, entries))
                    : Plain(L["Types.Plan.Required", label], L["Types.Plan.RequiredNone"]);
            case "required":
                return Plain(L["Types.Plan.NotRequired", label]);
            case "unique":
                return Plain(L[on ? "Types.Plan.Unique" : "Types.Plan.NotUnique", label], on ? L["Types.Plan.UniqueText"].Value : null);
            case "indexed":
                return on
                    ? new(PlanTone.Free, FlIcons.Zap, L["Types.Plan.Indexed", label], entries is > 0 ? L[entries == 1 ? "Types.Plan.IndexedTextOne" : "Types.Plan.IndexedText", Number(entries.Value)].Value : null)
                    : Plain(L["Types.Plan.NotIndexed", label]);
            case "options" or "blocks":
                return Listed(change, was, now, label);
            case "minLength" or "maxLength" or "minimum" or "maximum" or "pattern":
                return Limit(change, was, now, label);
            case "defaultValue":
                return now?.Json[property] is { } value
                    ? Plain(L["Types.Plan.StartsWith", label, FieldTexts.ValueText(value, L)], L["Types.Plan.StartsWithText"])
                    : Plain(L["Types.Plan.StartsEmpty", label], L["Types.Plan.StartsWithText"]);
            case "visibleWhen" or "requiredWhen":
                var text = now?.Json[property] is { } condition ? Conditions.Words(condition, fields, L) : null;
                var title = L[$"Types.Plan.{property}{(text is null ? "Gone" : "")}", label];
                return change.Effect == "none" ? Plain(title, text) : Warned(title, L["Types.Plan.AtNextSave"]);
            default:
                var name = Property(property);
                var said = OnOff.Contains(property)
                    ? L[on ? "Types.Plan.TurnedOn" : "Types.Plan.TurnedOff", label, name]
                    : L["Types.Plan.Changes", label, name, FieldTexts.ValueText(was?.Json[property], L), FieldTexts.ValueText(now?.Json[property], L)];
                return change.Effect == "none" ? Plain(said) : Warned(said, L["Types.Plan.AtNextSave"]);
        }
    }

    private PlanLine Listed(TypeChange change, FieldDraft? was, FieldDraft? now, string label)
    {
        var property = change.Property!;
        var kind = property == "blocks" ? "Block" : "Option";
        string Name(string item) => property == "blocks" ? names.Of(TypeKinds.Block, item) : item;
        var gone = (was?.List(property) ?? []).Except(now?.List(property) ?? []).Select(Name).ToList();
        var made = (now?.List(property) ?? []).Except(was?.List(property) ?? []).Select(Name).ToList();
        if (gone.Count > 0)
        {
            var title = L[$"Types.Plan.{kind}Gone", label, string.Join(", ", gone)];
            return change.Entries is > 0 and var count ? Warned(title, L[$"Types.Plan.{kind}GoneText{(count == 1 ? "One" : "")}", Number(count)]) : Plain(title, L["Types.Plan.GoneNone"]);
        }

        return made.Count > 0 ? Plain(L[$"Types.Plan.{kind}New", label, string.Join(", ", made)]) : Plain(L[$"Types.Plan.{kind}Order", label]);
    }

    private PlanLine Limit(TypeChange change, FieldDraft? was, FieldDraft? now, string label)
    {
        var property = change.Property!;
        string Value(FieldDraft? field) => property == "pattern" ? field?.Text(property) ?? "" : field?.Number(property) is { } number ? number.ToString("#,0.############", System.Globalization.CultureInfo.CurrentCulture) : "";
        var (before, after) = (Value(was), Value(now));
        var title = after.Length == 0 ? L[$"Types.Plan.{property}Gone", label]
            : before.Length == 0 ? L[$"Types.Plan.{property}", label, after]
            : L[$"Types.Plan.{property}Before", label, after, before];
        return change.Effect == "none" ? Plain(title) : Warned(title, L["Types.Plan.LimitText"]);
    }

    private List<PlanLine> Display(FieldDraft? was, FieldDraft? now, string label)
    {
        if (now is null)
        {
            return [Plain(L["Types.Plan.Display", label])];
        }

        List<PlanLine> lines = [];
        void Say(string title, string? text = null, FlIconDefinition? icon = null) => lines.Add(new(PlanTone.Free, icon ?? FlIcons.Pencil, title, text, now.Key));

        if (was?.Label != now.Label)
        {
            Say(L["Types.Plan.Label", was is null ? label : TypeNames.Field(was), label]);
        }

        if (was?.DisplayText("help") != now.DisplayText("help"))
        {
            Say(L[now.DisplayText("help") is null ? "Types.Plan.HelpGone" : "Types.Plan.Help", label], now.DisplayText("help") is { } help ? L["Types.Plan.Quoted", help].Value : null);
        }

        if (was?.DisplayText("placeholder") != now.DisplayText("placeholder"))
        {
            Say(L[now.DisplayText("placeholder") is null ? "Types.Plan.PlaceholderGone" : "Types.Plan.Placeholder", label], now.DisplayText("placeholder") is { } shown ? L["Types.Plan.Quoted", shown].Value : null);
        }

        if (was?.Tab != now.Tab || was?.Group != now.Group)
        {
            Say(L["Types.Plan.Moves", label], FieldTexts.Capital(FieldTexts.Place(now, L)) + ".", FlIcons.ArrowRight);
        }

        if (was?.Width != now.Width)
        {
            Say(L["Types.Plan.Width", label, FieldTexts.WidthName(now.Width, L)]);
        }

        return lines.Count > 0 ? lines : [Plain(L["Types.Plan.Display", label])];
    }

    private PlanLine TypeLine(TypeChange change, TypeDraft? was, TypeDraft? now)
    {
        var property = change.Property ?? "";
        string Field(TypeDraft? type) => type?.TitleField is { } name ? type.Fields.FirstOrDefault(field => field.Name == name) is { } field ? TypeNames.Field(field) : name : L["Types.Settings.FirstText"];
        var line = property switch
        {
            "displayName" => Plain(L["Types.Plan.DisplayName", now?.DisplayName ?? change.Type]),
            "titleField" => Plain(L["Types.Plan.TitleField", Field(now)]),
            "localized" => Plain(L[now?.Localized == true ? "Types.Plan.Localized" : "Types.Plan.NotLocalized"]),
            "scope" => Plain(L[now?.Global == true ? "Types.Plan.Global" : "Types.Plan.PerSite"]),
            "unpublishedReferences" => now?.BlocksUnpublishedReferences == true
                ? Warned(L["Types.Plan.References"], L["Types.Plan.ReferencesText"])
                : Plain(L["Types.Plan.ReferencesGone"]),
            "maxVersions" => Versions(change, was?.MaxVersions ?? TypeDefaults.Versions, now?.MaxVersions ?? TypeDefaults.Versions),
            "trashRetentionDays" => Trash(change, was, now),
            _ => Plain(L["Types.Plan.Changes", L["Types.Plan.TheType"], Property(property), FieldTexts.ValueText(was?.Settings[property], L), FieldTexts.ValueText(now?.Settings[property], L)]),
        };
        return line with { Field = "" };
    }

    // How many of the entries have no value, or how many alone when the type has one entry or their number is not known.
    private string Without(long without, long? entries) => entries is > 1 and var all
        ? L[without == 1 ? "Types.Plan.RequiredTextOne" : "Types.Plan.RequiredText", Number(without), Number(all)]
        : L[without == 1 ? "Types.Plan.RequiredTextAloneOne" : "Types.Plan.RequiredTextAlone", Number(without)];

    private PlanLine Versions(TypeChange change, int was, int now)
    {
        var title = L[now == 1 ? "Types.Plan.VersionsOne" : "Types.Plan.Versions", Number(now), Number(was)];
        return change.Effect == "none" ? Plain(title) : Warned(title, L["Types.Plan.VersionsText"]);
    }

    private PlanLine Trash(TypeChange change, TypeDraft? was, TypeDraft? now)
    {
        var days = now?.TrashRetentionDays ?? TypeDefaults.TrashDays;
        var title = L[days == 1 ? "Types.Plan.TrashOne" : "Types.Plan.Trash", Number(days), Number(was?.TrashRetentionDays ?? TypeDefaults.TrashDays)];
        return change.Effect == "none" ? Plain(title) : change.Entries is > 0 and var count ? Warned(title, L[count == 1 ? "Types.Plan.TrashTextOne" : "Types.Plan.TrashText", Number(count)]) : Plain(title, L["Types.Plan.TrashNone"]);
    }

    private string TypeName(TypeChange change, IReadOnlyList<TypeDraft> after) =>
        after.FirstOrDefault(type => type.Kind == change.TypeKind && type.Name == change.Type) is { } type ? Label(type) : names.Of(change.TypeKind, change.Type);

    private static string Label(TypeDraft type) => TypeNames.Of(type);

    // The name the drawer gives the property, or the key of a setting of a plugin's field type.
    private string Property(string key) => L[$"Types.Property.{key}"] is { ResourceNotFound: false } name ? name.Value : key;

    private static PlanLine Plain(string title, string? text = null) => new(PlanTone.Free, FlIcons.Pencil, title, text);

    private static PlanLine Warned(string title, string text) => new(PlanTone.Warning, FlIcons.TriangleAlert, title, text);

    private static string Number(long value) => FieldTexts.Number(value);
}

// What a type has where its definition says nothing.
internal static class TypeDefaults
{
    public const int Versions = 50;
    public const int TrashDays = 30;
}
