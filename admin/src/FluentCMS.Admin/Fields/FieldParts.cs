using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Fields;

// What the form puts in the frame a core editor draws around its control, cascaded to the editor: the classes that place the
// field in the form's grid, whether the field is the title of its type (a large input), whether it has a value per locale (the
// globe after the label) and the field's actions, after its help. An editor without it draws none of them.
internal sealed record FieldParts(string? Class = null, bool Title = false, bool PerLocale = false, RenderFragment? Actions = null);
