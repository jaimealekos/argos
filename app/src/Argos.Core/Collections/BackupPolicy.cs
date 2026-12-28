namespace Argos.Core.Collections;

/// <summary>Cuántas copias conservar y cada cuánto hacerlas. `MinInterval` por defecto, 24 h.</summary>
public sealed record BackupPolicy(int KeepDaily = 7, int KeepWeekly = 4, TimeSpan? MinInterval = null);
