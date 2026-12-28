using Xunit;

// Pruebas con E/S intensa en unidad de red y algún caso temporizado (cancelación, timeouts del
// motor): en paralelo se vuelven inestables. Se ejecutan en serie.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
