using System.Text.RegularExpressions;
using Mono.Cecil;
using Shouldly;
using Xunit;

namespace FluentCMS.Architecture.Tests;

// An operator finds an event by its id, in the guides and in an alert, so no two events of src share one (#4389).
public partial class LogEventTests
{
    private const string Declaration = "Microsoft.Extensions.Logging.LoggerMessageAttribute";

    [GeneratedRegex(@"new EventId\(|LoggerMessage\.Define")]
    private static partial Regex OtherDeclaration();

    [Fact]
    public void EveryEventHasAnIdOfItsOwn()
    {
        var events = ContentTableReaches.SourceAssemblies().SelectMany(EventsOf).ToList();

        events.Select(item => item.Id).ShouldContain(9306);
        events.GroupBy(item => item.Id)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(item => item.Method))}")
            .ShouldBeEmpty();
    }

    // An event declared in another way would not be read above.
    [Fact]
    public void EveryEventIsDeclaredByTheAttribute()
    {
        var root = ProjectFile.FindRepositoryRoot();
        ProjectFile.SourceProjects.Select(project => project.Name)
            .Except(ContentTableReaches.SourceAssemblies().Select(Path.GetFileNameWithoutExtension))
            .ShouldBeEmpty("the assembly of each project is beside the tests");

        ProjectFile.SourceProjects
            .Select(project => Path.GetDirectoryName(Path.Combine(root, project.Location))!)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
            .Where(path => OtherDeclaration().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path))
            .ShouldBeEmpty();
    }

    private static List<(int Id, string Method)> EventsOf(string assembly)
    {
        using var module = ModuleDefinition.ReadModule(assembly);
        return [.. module.GetTypes()
            .SelectMany(type => type.Methods)
            .SelectMany(method => method.CustomAttributes
                .Where(attribute => attribute.AttributeType.FullName == Declaration)
                .Select(IdOf)
                .OfType<int>()
                .Select(id => (id, $"{method.DeclaringType.FullName}.{method.Name}")))];
    }

    // Null for an event without an id, which gets one from its name.
    private static int? IdOf(CustomAttribute attribute) =>
        attribute.Properties.Where(property => property.Name == "EventId").Select(property => (int?)property.Argument.Value).FirstOrDefault()
        ?? attribute.ConstructorArguments.Where(argument => argument.Type.FullName == "System.Int32").Select(argument => (int?)argument.Value).FirstOrDefault();
}
