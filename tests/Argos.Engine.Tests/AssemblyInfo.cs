using Xunit;

// Pruebas de integración con procesos y modelos ONNX: se ejecutan en serie para evitar
// competencia de CPU y ficheros.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
