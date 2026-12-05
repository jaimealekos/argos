using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Argos.Engine.Protocol;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Tests.Search;

/// <summary>Utilidades compartidas por las pruebas del módulo búsqueda.</summary>
internal static class SearchData
{
    /// <summary>Dimensión de los vectores sintéticos (CLIP).</summary>
    public const int Dimension = 512;

    /// <summary>Identificador del modelo imagen-texto simulado.</summary>
    public const string Model = "fake-clip";

    /// <summary>Vectores de la base canónica: unitario en el eje indicado.</summary>
    public static float[] Basis(int axis)
    {
        var vector = new float[Dimension];
        vector[axis] = 1f;
        return vector;
    }

    /// <summary>Vector unitario con similitud exacta <paramref name="cosine"/> respecto de <see cref="Basis"/>.</summary>
    public static float[] Correlated(int primaryAxis, int otherAxis, double cosine)
    {
        var vector = new float[Dimension];
        vector[primaryAxis] = (float)cosine;
        vector[otherAxis] = (float)Math.Sqrt(Math.Max(0, 1 - cosine * cosine));
        return vector;
    }

    /// <summary>Vector unitario seudoaleatorio reproducible.</summary>
    public static float[] RandomUnit(Random random)
    {
        var vector = new float[Dimension];
        for (int index = 0; index < Dimension; index++)
            vector[index] = (float)(random.NextDouble() * 2 - 1);
        return Normalize(vector);
    }

    /// <summary>Normaliza un vector L2.</summary>
    public static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (float value in vector)
            sum += (double)value * value;
        if (sum <= 0)
            return vector;

        float inverse = (float)(1.0 / Math.Sqrt(sum));
        for (int index = 0; index < vector.Length; index++)
            vector[index] *= inverse;
        return vector;
    }

    /// <summary>Inserta una foto y su vector de imagen del modelo simulado.</summary>
    public static long AddImage(CollectionSession session, string relPath, float[] vector)
    {
        long photoId = AddPhoto(session, relPath);
        session.Vectors.PutImageVector(photoId, Model, vector);
        return photoId;
    }

    /// <summary>Inserta una foto sin vector.</summary>
    public static long AddPhoto(CollectionSession session, string relPath)
    {
        long folderId = session.Db.Catalog.EnsureFolder(RelPath.Parent(relPath));
        return session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, relPath));
    }

    /// <summary>Inserta <paramref name="count"/> fotos con vectores (ids 1..count) en una sola transacción cada tabla.</summary>
    public static void SeedImageVectors(CollectionSession session, int count, Func<int, float[]> vector)
    {
        long folderId = session.Db.Catalog.EnsureFolder("fotos");
        using (var transaction = session.Db.Catalog.Connection.BeginTransaction())
        {
            using var cmd = session.Db.Catalog.Connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, " +
                "width, height, orientation, user_rotation, rating, pick, color, missing, added_utc) " +
                "VALUES($id, $folder, $name, $path, 100, 0, $hash, 10, 20, 1, 0, 0, 0, 0, 0, 0);";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            var name = cmd.Parameters.Add("$name", SqliteType.Text);
            var path = cmd.Parameters.Add("$path", SqliteType.Text);
            var hash = cmd.Parameters.Add("$hash", SqliteType.Text);
            cmd.Parameters.AddWithValue("$folder", folderId);
            for (int index = 1; index <= count; index++)
            {
                string file = $"f{index:D6}.jpg";
                id.Value = index;
                name.Value = file;
                path.Value = $"fotos/{file}";
                hash.Value = "hash-" + index;
                cmd.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        PutImageVectorsBatch(session, count, vector);
    }

    private static void PutImageVectorsBatch(CollectionSession session, int count, Func<int, float[]> vector)
    {
        string path = Path.Combine(session.ArgosDir, "vectors.db");
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO image_vectors(photo_id, model_id, vec) VALUES($id, $model, $vec) " +
            "ON CONFLICT(photo_id, model_id) DO UPDATE SET vec = excluded.vec;";
        var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        var model = cmd.Parameters.Add("$model", SqliteType.Text);
        var vec = cmd.Parameters.Add("$vec", SqliteType.Blob);
        model.Value = Model;
        for (int index = 1; index <= count; index++)
        {
            id.Value = index;
            vec.Value = ToBytes(vector(index));
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}

/// <summary>
/// Motor de reconocimiento simulado: responde a `info` y `textVector` sin proceso real,
/// reutilizando el cliente con su constructor interno para pruebas.
/// </summary>
internal sealed class FakeSearchEngine
{
    private readonly Func<string, float[]> _textVector;
    private int _launches;
    private int _textCalls;

    public FakeSearchEngine(Func<string, float[]> textVector) => _textVector = textVector;

    /// <summary>Modelo imagen-texto anunciado; null simula que no hay modelo.</summary>
    public string? ImageTextModelId { get; init; } = SearchData.Model;

    /// <summary>Si es verdadero, el proceso muere al arrancar y el cliente no está disponible.</summary>
    public bool AlwaysUnavailable { get; init; }

    /// <summary>Número de veces que el cliente ha lanzado un proceso.</summary>
    public int Launches => Volatile.Read(ref _launches);

    /// <summary>Número de peticiones `textVector` atendidas.</summary>
    public int TextCalls => Volatile.Read(ref _textCalls);

    public EngineClient CreateClient() =>
        new(new EngineOptions("fake-engine", string.Empty), CreateProcess);

    internal float[] TextVector(string text) => _textVector(text);

    internal void NoteTextCall() => Interlocked.Increment(ref _textCalls);

    private IEngineProcess CreateProcess(EngineOptions options)
    {
        Interlocked.Increment(ref _launches);
        return new FakeSearchProcess(this);
    }

    private sealed class FakeSearchProcess : IEngineProcess
    {
        private readonly BlockingCollection<string> _input = new();
        private readonly BlockingCollection<string> _output = new();
        private readonly ManualResetEventSlim _exited = new();
        private readonly FakeSearchEngine _engine;

        public FakeSearchProcess(FakeSearchEngine engine)
        {
            _engine = engine;
            Input = new LineWriter(line =>
            {
                if (!_exited.IsSet)
                    _input.Add(line);
            });
            Output = new LineReader(_output);
            Error = new StringReader(string.Empty);
            _ = Task.Run(Worker);
            if (engine.AlwaysUnavailable)
                Die();
        }

        public int ProcessId => 0;

        public TextWriter Input { get; }

        public TextReader Output { get; }

        public TextReader Error { get; }

        public bool HasExited => _exited.IsSet;

        public void Kill() => Die();

        public bool WaitForExit(int milliseconds) => _exited.Wait(milliseconds);

        public void Dispose() => Die();

        private void Worker()
        {
            try
            {
                foreach (string line in _input.GetConsumingEnumerable())
                {
                    if (_exited.IsSet)
                        break;
                    HandleLine(line);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // El proceso simulado termina.
            }
        }

        private void HandleLine(string line)
        {
            long id;
            string op;
            string text;
            try
            {
                using var document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                id = root.GetProperty("id").GetInt64();
                op = root.GetProperty("op").GetString()!;
                text = root.TryGetProperty("text", out JsonElement textProperty) ? textProperty.GetString() ?? string.Empty : string.Empty;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return;
            }

            EngineResponse response = op switch
            {
                "info" => new InfoResponse(id, "fake-faces", _engine.ImageTextModelId, "CPU", WireCodec.ProtocolVersion),
                "textVector" => TextResponse(id, text),
                "shutdown" => new ShutdownResponse(id),
                _ => new ErrorResponse(id, $"op desconocida: {op}"),
            };

            try
            {
                _output.Add(WireCodec.EncodeResponse(response));
            }
            catch (InvalidOperationException)
            {
                // El proceso ya terminó.
            }

            if (op == "shutdown")
                Die();
        }

        private EngineResponse TextResponse(long id, string text)
        {
            _engine.NoteTextCall();
            return new VectorResponse(id, _engine.TextVector(text));
        }

        private void Die()
        {
            if (_exited.IsSet)
                return;
            _exited.Set();
            _output.CompleteAdding();
            _input.CompleteAdding();
        }
    }

    private sealed class LineWriter : TextWriter
    {
        private readonly Action<string> _onLine;

        public LineWriter(Action<string> onLine) => _onLine = onLine;

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
        }

        public override void WriteLine(string? value) => _onLine(value ?? string.Empty);

        public override void Flush()
        {
        }
    }

    private sealed class LineReader : TextReader
    {
        private readonly BlockingCollection<string> _lines;

        public LineReader(BlockingCollection<string> lines) => _lines = lines;

        public override string? ReadLine()
        {
            try
            {
                return _lines.TryTake(out string? line, Timeout.Infinite) ? line : null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        public override Task<string?> ReadLineAsync() => Task.FromResult(ReadLine());
    }
}
