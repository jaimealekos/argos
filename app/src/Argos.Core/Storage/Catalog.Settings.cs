namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    /// <summary>Valor de un ajuste de colección, o null si no está definido.</summary>
    public string? GetSetting(string key)
    {
        using var cmd = CreateCommand("SELECT value FROM settings WHERE key = $key;");
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Fija un ajuste de colección.</summary>
    public void SetSetting(string key, string? value)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "INSERT INTO settings(key, value) VALUES($key, $value) " +
            "ON CONFLICT(key) DO UPDATE SET value = excluded.value;", scope.Transaction);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", (object?)value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }
}
