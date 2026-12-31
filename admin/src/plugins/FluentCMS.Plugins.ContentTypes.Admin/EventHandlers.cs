using Microsoft.AspNetCore.Components;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The event of types.js, which registers it. Razor finds it only in a public class of this name.
[EventHandler("ontypesunreadable", typeof(ChangeEventArgs))]
public static class EventHandlers;
