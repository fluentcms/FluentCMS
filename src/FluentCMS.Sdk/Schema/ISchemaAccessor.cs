namespace FluentCMS.Schema;

/// <summary>
/// The schema of the running host, which can be replaced while the host runs. A <see cref="SchemaModel"/> never changes; a
/// change of the schema puts a new one in its place. A singleton takes this and reads <see cref="Current"/> once in each
/// operation. A scoped or transient service may take the <see cref="SchemaModel"/> itself, which is the one in force when the
/// service is made, while a singleton that does keeps the one it was made with.
/// </summary>
public interface ISchemaAccessor
{
    /// <summary>The model in force now.</summary>
    SchemaModel Current { get; }

    /// <summary>
    /// A number that rises each time the model is replaced. It counts on this instance only, from its start. Read it before
    /// <see cref="Current"/> to tell later whether what was built from that model is out of date.
    /// </summary>
    long Version { get; }

    /// <summary>
    /// Registers a listener that is called on this instance each time the model has been replaced, with the new model. The
    /// listeners run one after another before the change returns, so a listener only takes note and leaves long work to a
    /// job or a task. One that throws is logged, and does not undo the change or keep the others from being called.
    /// </summary>
    /// <param name="listener">What to call.</param>
    /// <returns>The registration, which ends when it is disposed.</returns>
    IDisposable OnChange(Action<SchemaModel> listener);
}
