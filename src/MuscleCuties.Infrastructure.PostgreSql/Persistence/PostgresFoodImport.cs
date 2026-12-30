using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MuscleCuties.Infrastructure.PostgreSql.Persistence;

/// <summary>
/// Loads the food catalog from <c>&lt;table&gt;[.suffix].tsv.gz</c> files: tab separated, a header of column names,
/// an empty cell for unknown. Rows are upserted by their key in batches, each its own transaction, so a run that
/// is cut off continues where it stopped. A file already loaded with the same content is skipped.
/// </summary>
public static partial class PostgresFoodImport
{
    /// <summary>The tables a file may fill, in the order they are loaded: what others point at comes first.</summary>
    private static readonly (string Table, string Key)[] Targets =
    [
        ("food_categories", "slug"),
        ("generic_foods", "code"),
        ("off_products", "code"),
        ("brand_products", "code")
    ];

    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex ColumnName();

    /// <summary>Imports every file in the directory and returns the rows written per file; a skipped file is 0.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> ImportAsync(
        PostgresDbContext context, string directory, int batchSize = 20_000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var files = Directory.GetFiles(directory, "*.tsv.gz").Select(path => (Path: path, Name: System.IO.Path.GetFileName(path)))
            .OrderBy(file => file.Name, StringComparer.Ordinal).ToList();
        var unknown = files.FirstOrDefault(file => Targets.All(target => target.Table != file.Name.Split('.')[0]));
        if (files.Count == 0 || unknown.Name is not null)
            throw new InvalidOperationException($"No food files, or an unknown one: {unknown.Name}");

        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            var imported = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (table, key) in Targets)
            foreach (var file in files.Where(file => file.Name.Split('.')[0] == table))
                imported[file.Name] = await ImportFileAsync(connection, file.Path, table, key, batchSize, cancellationToken)
                    .ConfigureAwait(false);
            return imported;
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task<int> ImportFileAsync(
        NpgsqlConnection connection, string path, string table, string key, int batchSize, CancellationToken cancellationToken)
    {
        var name = System.IO.Path.GetFileName(path);
        string sha256;
        await using (var bytes = File.OpenRead(path))
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(bytes, cancellationToken).ConfigureAwait(false));

        var done = 0;
        await using (var receipt = new NpgsqlCommand(
                         "SELECT row_count, completed_at IS NOT NULL FROM ops.food_imports WHERE file = $1 AND sha256 = $2", connection))
        {
            receipt.Parameters.AddWithValue(name);
            receipt.Parameters.AddWithValue(sha256);
            await using var row = await receipt.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await row.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (row.GetBoolean(1)) return 0;
                done = row.GetInt32(0);
            }
        }

        await using var file = File.OpenRead(path);
        using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        var header = (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false))?.Split('\t') ?? [];
        if (!header.Contains(key) || header.Any(column => !ColumnName().IsMatch(column)))
            throw new InvalidOperationException($"{name}: the first line must name the columns, {key} among them.");

        // Cells that are empty become the column's default, and a similar food we do not have is left out.
        var columns = string.Join(", ", header);
        var values = string.Join(", ", header.Select(column => column switch
        {
            "category" => "coalesce(category, 'grocery')",
            "popularity" or "estimated_nutrients" => $"coalesce({column}, 0)",
            "similar_code" => "(SELECT code FROM catalog.generic_foods g WHERE g.code = i.similar_code) AS similar_code",
            _ => column
        }));
        var updates = string.Join(", ", header.Where(column => column != key).Select(column => $"{column} = EXCLUDED.{column}"));

        for (var i = 0; i < done; i++) await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

        var written = 0;
        var batch = new List<string>(batchSize);
        bool last;
        do
        {
            batch.Clear();
            while (batch.Count < batchSize && await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                batch.Add(line);
            last = batch.Count < batchSize;
            done += batch.Count;

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (var create = new NpgsqlCommand(
                             $"CREATE TEMP TABLE incoming ON COMMIT DROP AS SELECT {columns} FROM catalog.{table} WITH NO DATA",
                             connection, transaction))
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // CSV with a quote character that never occurs: cells are taken literally and an empty one is NULL.
            await using (var writer = await connection.BeginTextImportAsync(
                             $"COPY incoming ({columns}) FROM STDIN (FORMAT csv, DELIMITER E'\\t', QUOTE E'\\x01')",
                             cancellationToken).ConfigureAwait(false))
                foreach (var line in batch)
                    await writer.WriteAsync($"{line}\n".AsMemory(), cancellationToken).ConfigureAwait(false);

            await using (var upsert = new NpgsqlCommand(
                             $"INSERT INTO catalog.{table} ({columns}) SELECT DISTINCT ON (i.{key}) {values} FROM incoming i " +
                             $"ON CONFLICT ({key}) DO UPDATE SET {updates}", connection, transaction))
            {
                upsert.CommandTimeout = 300;
                written += await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var stamp = new NpgsqlCommand("""
                             INSERT INTO ops.food_imports (file, sha256, row_count, completed_at)
                             VALUES ($1, $2, $3, CASE WHEN $4 THEN now() END)
                             ON CONFLICT (file) DO UPDATE SET sha256 = EXCLUDED.sha256,
                                 row_count = EXCLUDED.row_count, completed_at = EXCLUDED.completed_at
                             """, connection, transaction))
            {
                stamp.Parameters.AddWithValue(name);
                stamp.Parameters.AddWithValue(sha256);
                stamp.Parameters.AddWithValue(done);
                stamp.Parameters.AddWithValue(last);
                await stamp.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        } while (!last);

        return written;
    }
}
