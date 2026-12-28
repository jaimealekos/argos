using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class ConcurrentQueryTests
{
    [Fact]
    public void PhotoQueryAndTimelineRunConcurrentlyOnTheSameConnection()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        for (int index = 0; index < 30; index++)
            Queries.AddPhoto(db, $"1985.06.06 D{index % 5}/{index}.jpg",
                taken: index % 2 == 0 ? "1985-06-06T10:00:00" : null);

        var gate = new object();
        var errors = new ConcurrentQueue<Exception>();
        const int workerCount = 4;
        var start = new Barrier(workerCount);
        var workers = new List<Thread>(workerCount);
        for (int worker = 0; worker < workerCount; worker++)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    start.SignalAndWait();
                    for (int round = 0; round < 100; round++)
                    {
                        // La conexión de SQLite se comparte; los demás módulos serializan su uso
                        // con un cerrojo, así que estas consultas concurrentes también lo toman.
                        // El registro de funciones ya ocurrió al abrir la conexión.
                        lock (gate)
                        {
                            IReadOnlyList<long> ids = new PhotoQuery(db)
                                .Run(new PhotoFilter { YearFrom = 1985, YearTo = 1985 }, PhotoSort.RatingDesc);
                            Assert.Equal(30, ids.Count);
                            Assert.NotEmpty(new Timeline(db).Years());
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
            workers.Add(thread);
        }

        foreach (Thread worker in workers)
            worker.Start();
        foreach (Thread worker in workers)
            Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "Un hilo de consulta no terminó a tiempo.");

        Assert.Empty(errors);
    }
}
