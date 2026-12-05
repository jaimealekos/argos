namespace Argos.Core.Model;

public sealed record Folder(long Id, string RelPath, long? ParentId, string Name, long? CoverPhotoId, long? PlaceId, string? Note);

public sealed record Photo(long Id, long FolderId, string FileName, string RelPath, long Size, long MtimeUtc, string ContentHash,
    int Width, int Height, int Orientation, int UserRotation, string? Taken, int Rating, Pick Pick, ColorLabel Color,
    long? PlaceId, string? Note, long? PHash, bool Missing, long AddedUtc);

public sealed record Person(long Id, string Name, int? BirthYear, int? DeathYear, string? Relation, string? Note, long? CoverFaceId);

public sealed record Face(long Id, long PhotoId, NormRect Rect, long? PersonId, FaceState State, FaceSource Source,
    double? DetScore, long? SuggestedPersonId, double? SuggestedScore, long? ClusterId, long CreatedUtc);

public sealed record Place(long Id, long? ParentId, string Name);

public sealed record Recording(long Id, long PhotoId, string FileName, int DurationMs, long CreatedUtc,
    string? Title = null, long? SessionId = null, long? ListenedUtc = null,
    TranscriptState TranscriptState = TranscriptState.Pending, string? TranscriptText = null,
    string? TranscriptModel = null, string? TranscriptError = null);

public sealed record TranscriptSegment(int StartMs, int EndMs, string Text);
