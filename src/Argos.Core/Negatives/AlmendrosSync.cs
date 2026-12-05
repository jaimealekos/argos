using System.IO;
using System.Text.Json.Nodes;

namespace Argos.Core.Negatives;

/// <summary>Resultado de sincronizar los carretes con las subcarpetas de la colección.</summary>
public sealed record AlmendrosSyncResult(
    IReadOnlyList<string> AddedFolders,
    IReadOnlyList<string> CarretesWithoutFolder,
    bool Changed);

/// <summary>
/// Sincronización de <c>almendros.json</c> con las subcarpetas de primer nivel de una colección
/// de negativos: cada carpeta sin carrete pasa a ser uno; los carretes sin carpeta se quedan.
/// </summary>
public static class AlmendrosSync
{
    private static readonly IReadOnlyDictionary<string, int> NoPhotoCounts =
        new Dictionary<string, int>();

    /// <summary>
    /// Añade los carretes que faltan para las subcarpetas. No renombra ni borra nada. Antes de
    /// reescribir guarda la copia diaria. Sin fichero de datos no hace nada.
    /// </summary>
    public static AlmendrosSyncResult SyncFromFolders(string collectionRoot)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));

        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run(dataDirectory, () => SyncFromFoldersCore(root, dataDirectory));
    }

    private static AlmendrosSyncResult SyncFromFoldersCore(string root, string dataDirectory)
    {
        string file = Path.Combine(dataDirectory, AlmendrosStore.DataFileName);
        if (!File.Exists(file))
            return new AlmendrosSyncResult([], [], false);

        // El enlace carrete ↔ carpeta lo decide NegativesLinker: aquí solo se pregunta qué carpetas
        // ya tienen carrete.
        var linkedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RollLink roll in NegativesLinker.Read(root, NoPhotoCounts).Rolls)
        {
            if (roll.FolderRelPath is not null)
                linkedFolders.Add(roll.FolderRelPath);
        }

        JsonObject document = AlmendrosDocument.LoadFile(file);
        IReadOnlyList<string> folders = AlmendrosDocument.TopLevelFolders(root);

        var added = new List<string>();
        foreach (string folder in folders)
        {
            if (linkedFolders.Contains(folder))
                continue;

            string camera = AlmendrosDocument.CameraForFolder(document, folder);
            AlmendrosDocument.Carretes(document).Add(AlmendrosDocument.NewCarrete(folder, camera));
            AlmendrosDocument.AddCamera(document, camera, AlmendrosDocument.NowIso());
            linkedFolders.Add(folder);
            added.Add(folder);
        }

        if (added.Count > 0)
            AlmendrosDocument.WriteWithBackup(dataDirectory, document);

        return new AlmendrosSyncResult(added, ReadCarretesWithoutFolder(root), added.Count > 0);
    }

    /// <summary>Carretes del fichero de datos cuyos códigos no tienen subcarpeta.</summary>
    public static IReadOnlyList<string> ReadCarretesWithoutFolder(string collectionRoot)
    {
        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run<IReadOnlyList<string>>(dataDirectory, () =>
        {
            var result = new List<string>();
            foreach (RollLink roll in NegativesLinker.Read(root, NoPhotoCounts).Rolls)
            {
                if (roll.State == RollLinkState.NoFolder && roll.Code.Trim().Length > 0)
                    result.Add(roll.Code.Trim());
            }

            return result;
        });
    }
}
