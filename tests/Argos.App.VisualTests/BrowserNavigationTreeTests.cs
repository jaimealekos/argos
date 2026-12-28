using System.Windows;
using System.Windows.Media;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>Salto a Carpetas desde otra pantalla: la fila de la carpeta queda a la vista.</summary>
[Collection(VisualTestCollection.Name)]
public class BrowserNavigationTreeTests
{
    private const int FolderCount = 60;

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public BrowserNavigationTreeTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task JumpToANestedFolder_ExpandsItsParentAndScrollsToItsRow()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < FolderCount; i++)
            tmp.WriteJpeg($"C{i:00}/1.jpg");
        tmp.WriteJpeg("Z/raw/2.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var photo = services.Session!.Db.Catalog.GetPhotos().Single(item => item.FileName == "2.jpg");
        const string nested = "Z/raw";

        try
        {
            _host.Run(() =>
            {
                services.Navigation.ToBrowser(new BrowserNavigation
                {
                    Filter = new PhotoFilter { FolderRelPath = nested, IncludeSubfolders = false },
                    SelectPhotoId = photo.Id,
                });
                var view = new BrowserView(services);
                var window = new Window
                {
                    Content = view,
                    Width = 1300,
                    Height = 600,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                };
                window.Show();
                try
                {
                    StaPump.PumpUntil(_host.Dispatcher, () => IsRowInView(view.LeftPane, nested), TimeSpan.FromSeconds(20));
                    Assert.True(IsRowInView(view.LeftPane, nested), Describe(view.LeftPane, nested));
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }
    }

    /// <summary>La fila de la carpeta existe, está seleccionada y cae dentro del alto del árbol.</summary>
    private static bool IsRowInView(BrowserLeftPane pane, string relPath)
    {
        FolderTreeItem? row = FindRow(pane.FolderTree, relPath);
        if (row is not { IsVisible: true, Node.IsSelected: true })
            return false;

        double top = row.TranslatePoint(new Point(0, 0), pane.FolderTree).Y;
        return top >= 0 && top < pane.FolderTree.ActualHeight;
    }

    /// <summary>Estado de la fila, para que el fallo diga qué falta.</summary>
    private static string Describe(BrowserLeftPane pane, string relPath)
    {
        string selected = ((BrowserViewModel)pane.DataContext).Tree.Selected?.RelPath ?? "ninguna";
        FolderTreeItem? row = FindRow(pane.FolderTree, relPath);
        return row is null
            ? $"No hay fila para {relPath}; seleccionada: «{selected}»."
            : $"Fila visible: {row.IsVisible}; seleccionada: «{selected}»; arriba: "
              + $"{row.TranslatePoint(new Point(0, 0), pane.FolderTree).Y}; alto del árbol: {pane.FolderTree.ActualHeight}.";
    }

    private static FolderTreeItem? FindRow(DependencyObject root, string relPath)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FolderTreeItem { Node: { } node } row
                && string.Equals(node.RelPath, relPath, StringComparison.OrdinalIgnoreCase))
                return row;
            if (FindRow(child, relPath) is { } found)
                return found;
        }

        return null;
    }
}
