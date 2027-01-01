namespace FluentCMS.Admin.Forms;

/// <summary>
/// Asks before the unsaved changes of a form are lost. While a form is tracked, a navigation inside the admin asks in the
/// admin's own dialog, once for all the forms it would leave; a site switch and a sign-out ask too, and closing or
/// reloading the tab asks in the browser's own words. Unlike <see cref="IFormDraftStore"/>, it keeps nothing of the form.
/// </summary>
/// <remarks>
/// Track the form from its first change on, as in <c>OnAfterRender</c>, and dispose the handle once the form holds no
/// change any more and when the component is disposed. Only a navigation inside the admin reads whether a tracked form is
/// changed: a site switch, a sign-out and a closed or reloaded tab ask for every tracked form, changed or not. A form of a
/// component that stays after the user left its page, as one with several routes may, is asked about again from the next
/// page on, while its handle is held; so is a form of an overlay that stays through a site switch.
/// </remarks>
public interface IUnsavedChanges
{
    /// <summary>Tracks a form while it has unsaved changes. Each form has a handle of its own, and every one of them counts.</summary>
    /// <param name="isChanged">
    /// Whether the form still holds unsaved changes, read when the user is about to leave the page, so that a page which
    /// saves and then navigates is not asked about. One that throws counts as changed.
    /// </param>
    /// <returns>A handle that stops the tracking when disposed; disposing it again does nothing.</returns>
    IDisposable Track(Func<bool> isChanged);
}
