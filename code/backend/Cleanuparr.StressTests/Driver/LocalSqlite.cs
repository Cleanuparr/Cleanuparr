using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Cleanuparr.StressTests.Driver;

public static class LocalSqlite
{
    public static async Task<IReadOnlyList<string?[]>> QueryAsync(
        string databasePath,
        string sql,
        IReadOnlyList<object?> parameters)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        await using SqliteConnection connection = new(builder.ToString());
        await connection.OpenAsync();

        string rewritten = RewritePlaceholders(sql);
        await using SqliteCommand command = new(rewritten, connection);
        for (int index = 0; index < parameters.Count; index++)
        {
            command.Parameters.AddWithValue($"@p{index}", SqliteValueFormatter.Format(parameters[index]));
        }

        List<string?[]> rows = [];
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string?[] row = new string?[reader.FieldCount];
            for (int index = 0; index < row.Length; index++)
            {
                row[index] = reader.IsDBNull(index)
                    ? null
                    : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string RewritePlaceholders(string sql)
    {
        System.Text.StringBuilder builder = new(sql.Length);
        int parameterIndex = 0;
        foreach (char character in sql)
        {
            if (character == '?')
            {
                builder.Append("@p").Append(parameterIndex.ToString(CultureInfo.InvariantCulture));
                parameterIndex++;
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }
}
