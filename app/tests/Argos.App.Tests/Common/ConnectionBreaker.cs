using System.Threading;
using Microsoft.Data.Sqlite;

namespace Argos.App.Tests.Common;

/// <summary>
/// Cierra la conexión del catálogo para simular una consulta que falla. SQLite puede devolver
/// «database is locked» (código 5) al cerrar mientras termina una lectura en curso; se reintenta
/// unas pocas veces antes de dar la prueba por fallida.
/// </summary>
internal static class ConnectionBreaker
{
    private const int SqliteBusy = 5;
    private const int Attempts = 20;
    private const int PauseMs = 50;

    public static void Close(SqliteConnection connection)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                connection.Close();
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteBusy && attempt < Attempts)
            {
                Thread.Sleep(PauseMs);
            }
        }
    }
}
