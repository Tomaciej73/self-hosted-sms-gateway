using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Persistence;

public sealed class DatabaseMaintenance(StoragePaths paths, TimeProvider clock)
{
    public Task BackupAsync(string file, CancellationToken ct) =>
        CopyAsync(paths.DatabasePath, BackupPath(file), restore: false, ct);

    public Task RestoreAsync(string file, CancellationToken ct) =>
        CopyAsync(BackupPath(file), paths.DatabasePath, restore: true, ct);

    private string BackupPath(string file)
    {
        if (file is "" or "." or ".." || file != Path.GetFileName(file) ||
            file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("Podaj samą nazwę pliku kopii.");
        return Path.Combine(paths.BackupDirectory, file);
    }

    private async Task CopyAsync(string source, string destination, bool restore, CancellationToken ct)
    {
        if (!File.Exists(source))
            throw new InvalidOperationException("Brak pliku źródłowego.");
        if (File.Exists(destination) || File.Exists(destination + "-wal") || File.Exists(destination + "-shm"))
            throw new InvalidOperationException("Plik docelowy lub pliki WAL już istnieją. Wybierz pustą lokalizację.");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = OpenAt(source, SqliteOpenMode.ReadOnly))
            await using (var output = OpenAt(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                await input.OpenAsync(ct);
                await output.OpenAsync(ct);
                input.BackupDatabase(output);
                await VerifyAsync(output, ct);
            }
            if (restore)
                await QuarantineAsync(temporary, ct);
            File.Move(temporary, destination);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private async Task QuarantineAsync(string file, CancellationToken ct)
    {
        var config = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite(ConnectionString(file, SqliteOpenMode.ReadWrite)).Options;
        await using var db = new GatewayDbContext(config);
        // Keep the staging snapshot self-contained until the final atomic move.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=DELETE", ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.GatewaySettings.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SendingEnabled, false), ct);
        var uncertain = await db.SmsMessages.Where(row => !row.IsSimulated &&
            (row.Status == SmsStatus.Processing || row.Status == SmsStatus.Pending || row.Status == SmsStatus.RetryScheduled))
            .ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var row in uncertain)
        {
            var attempt = await db.SmsDeliveryAttempts.SingleOrDefaultAsync(item => item.SmsMessageId == row.Id &&
                item.AttemptNumber == row.AttemptCount && item.Outcome == AttemptOutcome.Processing, ct);
            if (attempt is not null)
            {
                attempt.Outcome = AttemptOutcome.Unknown;
                attempt.CompletedAt = now;
                attempt.DurationMs = (long)Math.Max(0, (now - attempt.StartedAt).TotalMilliseconds);
                attempt.ErrorCode = "restored_snapshot";
            }
            row.LeaseToken = null;
            row.LeaseUntil = null;
            row.NextRetryAt = null;
            row.LastErrorCode = "restored_snapshot";
            row.LastErrorMessage = "Po utworzeniu kopii wiadomość mogła zostać wysłana.";
            QueueTransitions.Change(db, row, SmsStatus.Unknown, "restored_snapshot", now);
        }
        // A pre-email snapshot has no queue to quarantine. It will be migrated at startup.
        if (await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_schema WHERE name = 'EmailMessages' AND type = 'table'")
            .SingleAsync(ct) == 1)
        {
            await db.EmailMessages.Where(row => row.State == EmailState.Sending || row.State == EmailState.Queued)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, EmailState.Unknown)
                    .SetProperty(row => row.ProtectedPayload, (byte[]?)null)
                    .SetProperty(row => row.ResultCode, "restored_snapshot")
                    .SetProperty(row => row.LeaseUntil, (DateTime?)null), ct);
        }
        if (await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_schema WHERE name = 'EmailSettings' AND type = 'table'")
            .SingleAsync(ct) == 1)
            await db.EmailSettings.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Enabled, false), ct);

        QueueTransitions.Audit(db, "operator", "maintenance", "snapshot_restored", "settings", "global", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task VerifyAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (!string.Equals(await command.ExecuteScalarAsync(ct) as string, "ok", StringComparison.Ordinal))
            throw new InvalidOperationException("Kopia bazy nie przeszła kontroli integralności.");
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name IN ('__EFMigrationsHistory', 'SmsMessages', 'GatewaySettings')";
        if ((long)(await command.ExecuteScalarAsync(ct) ?? 0L) != 3)
            throw new InvalidOperationException("Kopia nie zawiera schematu bramki.");
    }

    private SqliteConnection OpenAt(string file, SqliteOpenMode mode) => new(ConnectionString(file, mode));

    private string ConnectionString(string file, SqliteOpenMode mode) => new SqliteConnectionStringBuilder
    {
        DataSource = file, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = paths.TimeoutSeconds
    }.ToString();
}
