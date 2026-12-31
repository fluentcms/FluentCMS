namespace FluentCMS.Admin.Forms;

/// <summary>
/// Asks before the unsaved changes of a form are lost. While a form is tracked, a navigation inside the admin asks in the
/// admin's own dialog, once for all the forms it would leave; a site switch and a sign-out ask too, and closing or
/// reloading the tab asks in the browser's own words. Unlike <see cref="IFormDraftStore"/>, it keeps nothing of the form.
/// </summary>
/// <remarks>
/// Track the form from its first change on, as in <c>OnAfterRender</c>, and dispose the handle once the form holds no
/// change any more and when the component is disposed. A form tracked without a change asks when the tab is closed.
/// </remarks>
public interface IUnsavedChanges
{
    /// <summary>Tracks a form while it has unsaved changes. Each form has a handle of its own, and every one of them counts.</summary>
    /// <param name="isChanged">
    /// Whether the form still holds unsaved changes, read when the user is about to leave the page, so that a page which
    /// saves and then navigates is not asked about.
    /// </param>
    /// <returns>A handle that stops the tracking when disposed; disposing it again does nothing.</returns>
    IDisposable Track(Func<bool> isChanged);
}
