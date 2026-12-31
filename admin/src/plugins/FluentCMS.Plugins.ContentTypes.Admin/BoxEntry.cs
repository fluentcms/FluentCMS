namespace FluentCMS.Plugins.ContentTypes.Admin;

public enum BoxState
{
    Read,

    // The input shows a text the browser cannot read, such as "5e" or a date without its year. Its value is then that of an
    // empty input, so only the browser can tell.
    Unreadable,

    // The browser could not be asked.
    Unchecked,
}

// A number or date input of the form, whose text the browser may not be able to read.
public class BoxEntry(string part, string input)
{
    // The part of the form the input is in, and its id after the prefix of the form.
    public string Part => part;

    public string Input => input;

    public string Id => $"field-{input}";

    public BoxState State { get; set; }

    // The user was in the input, so it may show another text than the field has.
    public bool Entered { get; set; }

    public virtual bool IsWrong => State != BoxState.Read;

    internal void Follow(BoxEntry typed) => (State, Entered) = (typed.State, typed.Entered);
}
