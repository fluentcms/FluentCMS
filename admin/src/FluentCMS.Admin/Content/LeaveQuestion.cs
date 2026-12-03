namespace FluentCMS.Admin.Content;

// The one question before unsaved changes are left, shared by a page's form and the forms of its panels: each guards the
// navigation, and a form that finds the question already asked waits for its answer instead of asking again.
internal sealed class LeaveQuestion
{
    public Task<bool>? Asking { get; set; }
}
