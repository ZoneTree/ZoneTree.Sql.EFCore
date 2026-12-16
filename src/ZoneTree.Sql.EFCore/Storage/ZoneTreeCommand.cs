namespace ZoneTree.Sql.EFCore;

internal sealed class CommandBuilderFactory(RelationalCommandBuilderDependencies dependencies)
    : RelationalCommandBuilderFactory(dependencies)
{
    public override IRelationalCommandBuilder Create() => new Builder(Dependencies);

    private sealed class Builder(RelationalCommandBuilderDependencies dependencies) : RelationalCommandBuilder(dependencies)
    {
        public override IRelationalCommand Build() => new ZoneTreeCommand(Dependencies, base.Build());
    }
}

internal sealed class ZoneTreeCommand(RelationalCommandBuilderDependencies dependencies, IRelationalCommand template)
    : RelationalCommand(dependencies, template.CommandText, template.LogCommandText, template.Parameters)
{
    private RelationalDataReader? _reader;

    private bool CanLease(RelationalCommandParameterObject p)
    {
        if (p.CommandSource != CommandSource.LinqQuery || p.ReaderColumns != null ||
            p.Connection is not ZoneTreeConnection { Options.NativeQueries: true }) return false;
        var now = DateTimeOffset.UtcNow;
        if (p.Logger is { } logger && (logger.ShouldLogCommandCreate(now) || logger.ShouldLogCommandExecute(now)
            || logger.ShouldLogDataReaderClose(now) || logger.ShouldLogDataReaderDispose(now))) return false;
        for (int i = 0; i < Parameters.Count; i++)
            if (Parameters[i] is not QueryParameter) return false;
        return true;
    }

    public override RelationalDataReader ExecuteReader(RelationalCommandParameterObject p)
    {
        if (!CanLease(p)) return base.ExecuteReader(p);
        p.Connection.Open();
        try { return Lease(p); }
        catch
        {
            p.Connection.Close();
            throw;
        }
    }

    public override async Task<RelationalDataReader> ExecuteReaderAsync(RelationalCommandParameterObject p,
        CancellationToken cancellationToken = default)
    {
        if (!CanLease(p)) return await base.ExecuteReaderAsync(p, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await p.Connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try { return Lease(p); }
        catch
        {
            await p.Connection.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    private RelationalDataReader Lease(RelationalCommandParameterObject p)
    {
        var connection = (ZoneTreeConnection)p.Connection;
        // EF retains and disposes a command alongside the reader. Keep it free
        // of DbParameters and bind straight into the session's cached statement.
        var command = connection.DbConnection.CreateCommand();
        NativeReader? reader = null;
        try
        {
            command.CommandText = CommandText;
            if (connection.CommandTimeout is int timeout) command.CommandTimeout = timeout;
            reader = connection.Options.Reader(connection.DbConnection, CommandText, TimeSpan.FromSeconds(command.CommandTimeout));
            for (int i = 0; i < Parameters.Count; ++i)
                ((QueryParameter)Parameters[i]).Bind(reader, p.ParameterValues!);
            _reader ??= CreateRelationalDataReader();
            _reader.Initialize(connection, command, reader, default, null);
            return _reader;
        }
        catch
        {
            reader?.Dispose();
            command.Dispose();
            throw;
        }
    }
}

internal sealed class QueryParameter(string invariantName, string name, RelationalTypeMapping mapping,
    bool nullable, bool collection) : IRelationalParameter
{
    public string InvariantName => invariantName;
    public void AddDbParameter(DbCommand command, IReadOnlyDictionary<string, object?>? values)
        => AddDbParameter(command, values![invariantName]);

    public void AddDbParameter(DbCommand command, object? value)
    {
        if (!collection)
        {
            command.Parameters.Add(mapping.CreateParameter(command, name, value, nullable));
            return;
        }
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    internal void Bind(NativeReader reader, IReadOnlyDictionary<string, object?> values)
    {
        var value = values[invariantName];
        if (!collection && mapping.Converter is { } converter)
            value = converter.ConvertToProvider(value);
        reader.Bind(name, value);
    }
}
