using System.Windows;
using Argos.Core.Collections;
using Argos.Core.Printing;

namespace Argos.App.Printing;

/// <summary>La foto que se está imprimiendo, para anotar el trabajo en su colección.</summary>
public sealed record PrintPhotoInfo(CollectionSession Session, long PhotoId, string RelativePath);

/// <summary>Recorte en píxeles orientados de la foto a resolución completa.</summary>
public sealed record PrepareChoice(PrintSize Size, Int32Rect Crop, int Dpi, double Angle);

/// <summary>El marco sin girar en píxeles orientados y su giro en grados horarios.</summary>
public sealed record FramedCrop(Rect Frame, double Angle);

/// <summary>Resultado de la pantalla de impresión.</summary>
public sealed record PrintOutcome(string Message, bool Back);
