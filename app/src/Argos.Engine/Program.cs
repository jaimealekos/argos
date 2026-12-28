using System.IO;
using Argos.Engine.Models;

namespace Argos.Engine;

/// <summary>
/// Punto de entrada del motor: <c>argos-engine.exe --models &lt;dir&gt; [--cpu] [--fake] [--threads N]</c>.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        string? modelsDir = null;
        var useCpu = false;
        var useFake = false;
        int? threads = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--models":
                    if (++i >= args.Length)
                    {
                        Console.Error.WriteLine("Falta el directorio tras --models.");
                        return 2;
                    }

                    modelsDir = args[i];
                    break;
                case "--cpu":
                    useCpu = true;
                    break;
                case "--fake":
                    useFake = true;
                    break;
                case "--threads":
                    if (++i >= args.Length || !int.TryParse(args[i], out var parsed) || parsed < 1)
                    {
                        Console.Error.WriteLine("Falta un número de hilos válido tras --threads.");
                        return 2;
                    }

                    threads = parsed;
                    break;
                default:
                    Console.Error.WriteLine($"Argumento no reconocido: '{args[i]}'.");
                    return 2;
            }
        }

        if (!useFake && modelsDir is null)
        {
            Console.Error.WriteLine("Falta --models: uso argos-engine.exe --models <dir> [--cpu] [--fake] [--threads N].");
            return 2;
        }

        if (!useFake && !File.Exists(Path.Combine(modelsDir!, "active.json")))
        {
            Console.Error.WriteLine($"No se encuentran los modelos en '{modelsDir}' (falta active.json). Reinstala Argos.");
            return 2;
        }

        ModelCatalog catalog;
        try
        {
            catalog = useFake ? ModelCatalog.LoadFake() : ModelCatalog.Load(modelsDir!, !useCpu);
        }
        catch (ModelLoadException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 3;
        }

        using (catalog)
        {
            var workers = threads ?? Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
            Console.Error.WriteLine($"argos-engine listo ({catalog.Device})");
            new EngineHost(catalog, workers, Console.In, Console.Out).Run();
        }

        return 0;
    }
}
