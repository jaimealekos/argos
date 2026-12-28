using Xunit;

// Las pruebas de app-* comparten bases SQLite temporales y temporizadores; en paralelo aparecen
// carreras (nota con debounce y escaneo). Se ejecutan en serie.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
