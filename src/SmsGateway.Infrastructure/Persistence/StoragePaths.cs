using Microsoft.Data.Sqlite;
using SmsGateway.Application;

namespace SmsGateway.Infrastructure.Persistence;

public sealed class StoragePaths(GatewayOptions options, string contentRoot, bool enablePooling)
{
    public string DataDirectory { get; } = Path.GetFullPath(options.DataDirectory, contentRoot);
    public string KeyDirectory { get; } = Path.GetFullPath(options.KeyDirectory, contentRoot);
    public string BackupDirectory { get; } = Path.GetFullPath(options.BackupDirectory, contentRoot);
    public int TimeoutSeconds => options.DatabaseTimeoutSeconds;

    public string DatabasePath => options.DatabaseFile == Path.GetFileName(options.DatabaseFile) &&
        options.DatabaseFile is not ("" or "." or "..")
        ? Path.Combine(DataDirectory, options.DatabaseFile)
        : throw new InvalidOperationException("Gateway:DatabaseFile must be a file name.");

    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        ForeignKeys = true,
        DefaultTimeout = options.DatabaseTimeoutSeconds,
        Pooling = enablePooling
    }.ToString();
}
