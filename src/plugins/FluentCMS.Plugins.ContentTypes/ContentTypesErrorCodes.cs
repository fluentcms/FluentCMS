namespace FluentCMS.Plugins.ContentTypes;

// The content types plugin has the codes from FCMS1900 up to 1939. Each is added with AddErrorCode in ContentTypesPlugin, but
// for the last two, which are core's.
internal static class ContentTypesErrorCodes
{
    public const string InvalidDefinitions = "FCMS1900";
    public const string VersionMissing = "FCMS1901";
    public const string OneTypeExpected = "FCMS1902";
    public const string AmbiguousName = "FCMS1903";
    public const string TypeNotFound = "FCMS1904";
    public const string FieldNotFound = "FCMS1905";
    public const string DefinedInCode = "FCMS1906";
    public const string NameTaken = "FCMS1907";
    public const string ReservedName = "FCMS1908";
    public const string IdNotAccepted = "FCMS1909";
    public const string OwnRequest = "FCMS1910";
    public const string TypeRetired = "FCMS1911";
    public const string NameUsedBefore = "FCMS1912";
    public const string ConfirmationMissing = "FCMS1913";
    public const string UnknownKind = "FCMS1914";
    public const string TooManyTypes = "FCMS1920";
    public const string TooManyFields = "FCMS1921";
    public const string TooManyIndexedFields = "FCMS1922";
    public const string PatternTooLong = "FCMS1923";
    public const string EntryTooLarge = "FCMS1924";

    public const string DefinitionsMoved = "FCMS1225";
    public const string BeingDeleted = "FCMS1231";
}
