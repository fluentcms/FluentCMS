namespace FluentCMS.Plugins.ContentTypes.Admin;

// What the first step of a new type holds, and the draft it goes on with.
public sealed class NewTypeValues
{
    private string? name;

    public string? Kind { get; set; } = TypeKinds.Collection;

    public string? DisplayName
    {
        get;
        set
        {
            field = value;
            if (!NameTouched)
            {
                name = NameRules.TypeNameOf(value ?? "");
            }
        }
    }

    public string? Name
    {
        get => name;
        set => (name, NameTouched) = (value?.Trim(), !string.IsNullOrWhiteSpace(value));
    }

    public bool NameTouched { get; private set; }

    public bool Localized { get; set; }

    public string? Scope { get; set; } = "site";

    public TypeDraft? Draft { get; private set; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(DisplayName) && string.IsNullOrWhiteSpace(Name) && Draft is null;

    // What the settings of the draft became in the second step, so that the first shows it and gives it back.
    public void Follow()
    {
        if (Draft is not { } draft)
        {
            return;
        }

        Kind = draft.Kind;
        NameTouched |= draft.Name != (name ?? "");
        if (TypeKinds.HoldsEntries(draft.Kind))
        {
            (DisplayName, Localized, Scope) = (draft.DisplayName, draft.Localized, draft.Global ? "global" : "site");
        }

        name = draft.Name;
    }

    // The fields made before a step back stay, unless the kind became another.
    public void Start()
    {
        var kind = Kind ?? TypeKinds.Collection;
        var entries = TypeKinds.HoldsEntries(kind);
        var draft = Draft?.Kind == kind ? Draft : TypeDraft.Create(kind);
        draft.Name = Name ?? "";
        draft.DisplayName = entries ? DisplayName?.Trim() : null;
        TypeSettings.Localize(draft, entries && Localized);
        draft.Global = entries && Scope == "global";
        Draft = draft;
    }
}
