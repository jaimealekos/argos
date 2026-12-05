using System;
using System.Reflection;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 157: al cambiar de colección <c>ScreenHost.Reset</c> libera las vistas <see cref="IDisposable"/>.
/// Personas debe soltar también la ficha abierta, cuya rejilla seguía escuchando los cambios de la
/// colección nueva y leía con la conexión ya cerrada.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class CollectionViewsDisposeVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public CollectionViewsDisposeVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task PeopleView_Dispose_ReleasesTheOpenPersonDetailGrid()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        try
        {
            _host.Run(() =>
            {
                int before = PhotosChangedSubscribers(services);
                var people = new PeopleView(services);
                people.DetailRegion.Content = new PersonDetailView(services, personId: 1);
                Assert.True(PhotosChangedSubscribers(services) > before, "La ficha no se suscribió a los cambios");

                Assert.IsAssignableFrom<IDisposable>(people).Dispose();

                Assert.Equal(before, PhotosChangedSubscribers(services));
            });
        }
        finally
        {
            services.CloseCollection();
        }
    }

    /// <summary>Número de suscriptores de <see cref="AppServices.PhotosChanged"/>.</summary>
    private static int PhotosChangedSubscribers(AppServices services)
    {
        FieldInfo field = typeof(AppServices).GetField(nameof(AppServices.PhotosChanged),
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("AppServices.PhotosChanged ya no es un evento de campo");
        return (field.GetValue(services) as Delegate)?.GetInvocationList().Length ?? 0;
    }
}
