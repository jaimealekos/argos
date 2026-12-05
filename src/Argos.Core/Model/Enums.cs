namespace Argos.Core.Model;

/// <summary>Decisión del usuario sobre una foto.</summary>
public enum Pick { None = 0, Rejected = 1, Pending = 2, Accepted = 3 }

/// <summary>Etiqueta de color asignada a una foto.</summary>
public enum ColorLabel { None = 0, Red = 1, Orange = 2, Yellow = 3, Green = 4, Blue = 5, Magenta = 6, Gray = 7, Black = 8, White = 9 }

/// <summary>Estado de confirmación de una cara detectada.</summary>
public enum FaceState { Unconfirmed = 0, Confirmed = 1, Ignored = 2 }

/// <summary>Origen de una cara detectada.</summary>
public enum FaceSource { DigiKam = 0, Detector = 1, Manual = 2 }

/// <summary>Precisión con la que una fecha de carpeta es conocida.</summary>
public enum DatePrecision { Unknown = 0, Year = 1, Month = 2, Day = 3 }

/// <summary>Estado de la transcripción de una nota de audio.</summary>
public enum TranscriptState { Pending = 0, Done = 1, Failed = 2, NoSpeech = 3 }
