namespace FluentCMS.Plugins.Media.Admin;

// How many files MediaBrowser lets the user select: none, as for a user who may not change files, one, as for a picker of
// one file, or many.
public enum MediaSelection
{
    None,
    One,
    Many,
}

// The folder MediaBrowser shows, for the actions its host offers beside it. Usable is false while the folders are not read,
// or when the folder is gone or not one the user sees; Missing is true only in the last two cases.
public sealed record MediaOpenFolder(Guid? Id, string Name, string Path, bool Usable, bool Missing = false);
