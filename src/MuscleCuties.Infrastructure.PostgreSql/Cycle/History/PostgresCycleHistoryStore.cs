using System.Data;
using Microsoft.EntityFrameworkCore.Storage;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.PhaseLog;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Cycle.History;

namespace MuscleCuties.Infrastructure.PostgreSql.Cycle.History;

/// <summary>Cycle and symptom history on PostgreSQL: what the prediction reads, plus the writes that maintain cycle lengths.</summary>
public sealed class PostgresCycleHistoryStore(PostgresDbContext dbContext, TimeProvider timeProvider) : ICycleHistoryStore
{
    private const int UnknownCycleLength = 0;

    /// <summary>The minimal history a prediction needs, read without loading every symptom.</summary>
    public async Task<CyclePredictionInputs> LoadPredictionInputsAsync(Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var inputs = await PostgresCyclePredictionInputs.LoadAsync(dbContext, userId, today, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return inputs;
        }).ConfigureAwait(false);
    }

    /// <summary>The full history for a window, ordered so the caller can project forward from the last logged day.</summary>
    public async Task<CycleHistorySnapshot> LoadAsync(Guid userId, DateOnly from, DateOnly through, CancellationToken cancellationToken)
    {
        // This is a read-only path. A pooled Npgsql connection avoids first-request EF model and
        // query compilation while the transaction still carries the same RLS tenant setting.
        var connectionString = dbContext.Database.GetConnectionString()
            ?? throw new InvalidOperationException("A PostgreSQL connection string is required.");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var tenantCommand = new NpgsqlCommand(
            "SELECT set_config('app.user_id', @user_id, true)", connection, transaction))
        {
            tenantCommand.Parameters.AddWithValue("user_id", userId.ToString("D"));
            await tenantCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        var cycles = new List<CycleObservation>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT id, start_date, end_date, cycle_length
            FROM app.cycle_logs
            WHERE user_id = @user_id AND start_date <= @through AND (end_date IS NULL OR end_date >= @from)
                AND cycle_length <> @removed_start
            ORDER BY start_date
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("through", through);
            command.Parameters.AddWithValue("removed_start", CycleLogRecord.RemovedStartLength);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cycles.Add(new CycleObservation(
                    reader.GetGuid(0),
                    reader.GetFieldValue<DateOnly>(1),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateOnly>(2),
                    reader.GetInt32(3)));
            }
        }

        var symptoms = new List<CycleSymptom>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT id, cycle_log_id, "date", symptom_type, severity, notes
            FROM app.symptom_logs
            WHERE user_id = @user_id AND "date" >= @from AND "date" <= @through
            ORDER BY "date"
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("through", through);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                symptoms.Add(new CycleSymptom(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetFieldValue<DateOnly>(2),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CycleHistorySnapshot(cycles, symptoms);
    }

    /// <summary>Stores a cycle start or end and recalculates the affected length in the same transaction, so a length is never left stale.</summary>
    public async Task<CycleObservation?> SaveCycleAsync(SaveCycleObservation request, CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await LockRecordIdAsync(request.Id, cancellationToken).ConfigureAwait(false);
            CycleLogRecord? row = await dbContext.CycleLogs.SingleOrDefaultAsync(item => item.UserId == request.UserId && item.Id == request.Id, cancellationToken).ConfigureAwait(false);
            row ??= new CycleLogRecord { Id = request.Id, UserId = request.UserId, CreatedAt = timeProvider.GetUtcNow().UtcDateTime };
            row.StartDate = request.StartDate;
            row.EndDate = request.EndDate;
            // Cycle length is unknown until another cycle start is observed. EndDate is not a cycle interval.
            row.CycleLength = UnknownCycleLength;
            if (dbContext.Entry(row).State == EntityState.Detached) dbContext.CycleLogs.Add(row);
            try { await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
            catch (DbUpdateException exception) when (IsUniqueIdCollision(exception))
            { throw new CycleHistoryIdConflictException(); }
            await RecalculateCycleLengthsFromStartsAsync(request.UserId, cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.MarkPendingAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(dbContext, request.UserId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return new CycleObservation(row.Id, row.StartDate, row.EndDate, row.CycleLength);
        }).ConfigureAwait(false);
    }

    /// <summary>Stores a symptom against the named cycle, refusing one that is not hers. Without a named cycle it goes to the one
    /// that covers its date, or to the holder row when none does.</summary>
    public async Task<CycleSymptom?> SaveSymptomAsync(SaveCycleSymptom request, CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            await LockRecordIdAsync(request.Id, cancellationToken).ConfigureAwait(false);
            var cycle = request.CycleId is { } cycleId
                ? await dbContext.CycleLogs.SingleOrDefaultAsync(row => row.UserId == request.UserId && row.Id == cycleId, cancellationToken).ConfigureAwait(false)
                : await dbContext.CycleLogs.Where(row => row.UserId == request.UserId && row.StartDate <= request.Date &&
                          (row.EndDate == null || row.EndDate > request.Date))
                      .OrderByDescending(row => row.StartDate).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                  ?? await PostgresCyclePhaseLogStore.GetOrAddHolderAsync(dbContext, request.UserId, request.Date,
                      timeProvider.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
            if (cycle is null) return await Rollback<CycleSymptom>(transaction).ConfigureAwait(false);
            SymptomLogRecord? row = await dbContext.SymptomLogs.SingleOrDefaultAsync(item => item.UserId == request.UserId && item.Id == request.Id, cancellationToken).ConfigureAwait(false);
            row ??= new SymptomLogRecord { Id = request.Id, UserId = request.UserId, CreatedAt = timeProvider.GetUtcNow().UtcDateTime };
            row.CycleLogId = cycle.Id; row.Date = request.Date; row.SymptomType = request.Type; row.Severity = request.Severity; row.Notes = request.Notes;
            if (dbContext.Entry(row).State == EntityState.Detached) dbContext.SymptomLogs.Add(row);
            await PostgresCycleReadinessReconciler.MarkPendingAsync(dbContext, request.UserId, cancellationToken).ConfigureAwait(false);
            try { await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
            catch (DbUpdateException exception) when (IsUniqueIdCollision(exception))
            { throw new CycleHistoryIdConflictException(); }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(dbContext, request.UserId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return new CycleSymptom(row.Id, row.CycleLogId, row.Date, row.SymptomType, row.Severity, row.Notes);
        }).ConfigureAwait(false);
    }

    /// <summary>Deletes one symptom, answering false when it is not hers.</summary>
    public async Task<bool> DeleteSymptomAsync(Guid userId, Guid symptomId, CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            var row = await dbContext.SymptomLogs.SingleOrDefaultAsync(item => item.UserId == userId && item.Id == symptomId, cancellationToken).ConfigureAwait(false);
            if (row is null) { await transaction.CommitAsync(cancellationToken).ConfigureAwait(false); return false; }
            await PostgresCycleReadinessReconciler.MarkPendingAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);
            dbContext.SymptomLogs.Remove(row); await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(dbContext, userId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>Recomputes every cycle length from the recorded starts, which is what keeps a back-filled history consistent.</summary>
    private async Task RecalculateCycleLengthsFromStartsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var cycles = await dbContext.CycleLogs
            .Where(item => item.UserId == userId)
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        for (var index = 0; index < cycles.Count; index++)
        {
            cycles[index].CycleLength = index + 1 < cycles.Count && cycles[index + 1].StartDate > cycles[index].StartDate
                ? cycles[index + 1].StartDate.DayNumber - cycles[index].StartDate.DayNumber
                : UnknownCycleLength;
        }
    }

    /// <summary>Takes a row lock on the record id to serialize writes.</summary>
    private Task<int> LockRecordIdAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({id.ToString("D")}, 0))", cancellationToken);

    /// <summary>True when the update failed because the id already exists.</summary>
    private static bool IsUniqueIdCollision(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Rolls the transaction back and returns nothing.</summary>
    private static async Task<T?> Rollback<T>(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction) where T : class
    { await transaction.RollbackAsync().ConfigureAwait(false); return null; }
}
