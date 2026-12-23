namespace FluentCMS.Plugins.Workflows;

// The workflows plugin has the codes from FCMS1800 up to 1839. Each is added with AddErrorCode in WorkflowsPlugin. Those up
// to 1819 are of a definition, and stop the host.
internal static class WorkflowErrorCodes
{
    public const string InvalidName = "FCMS1800";
    public const string DuplicateName = "FCMS1801";
    public const string UnknownStage = "FCMS1802";
    public const string InvalidRequiredStage = "FCMS1803";
    public const string UnknownType = "FCMS1804";
    public const string TypeInTwoWorkflows = "FCMS1805";
    public const string ReservedName = "FCMS1806";
    public const string InvalidDefinition = "FCMS1807";

    public const string ReviewNeeded = "FCMS1820";
    public const string NoWorkflow = "FCMS1821";
    public const string TransitionNotFound = "FCMS1822";
    public const string TransitionNotFromStage = "FCMS1823";
    public const string DraftMoved = "FCMS1824";
    public const string CommentRequired = "FCMS1825";
    public const string InvalidComment = "FCMS1826";
    public const string FourEyes = "FCMS1827";
    public const string StateBusy = "FCMS1828";
    public const string UnknownWorkflow = "FCMS1829";
    public const string InvalidRequest = "FCMS1830";
    public const string NotForAgents = "FCMS1831";
    public const string InvalidAssignee = "FCMS1832";
    public const string ForUsers = "FCMS1833";
}
