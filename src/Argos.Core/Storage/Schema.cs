namespace Argos.Core.Storage;

/// <summary>Esquema SQL de las bases de datos de una colección y sus migraciones.</summary>
internal static class Schema
{
    /// <summary>Versión de esquema que conoce el programa.</summary>
    public const int CurrentVersion = 6;

    /// <summary>Tablas del esquema de argos.db: `meta` la crea la apertura, no una migración.</summary>
    public const string CreateArgosSql = """
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE folders(id INTEGER PRIMARY KEY, rel_path TEXT NOT NULL UNIQUE COLLATE NOCASE, parent_id INTEGER REFERENCES folders(id),
                name TEXT NOT NULL, cover_photo_id INTEGER, place_id INTEGER, note TEXT);
        CREATE TABLE photos(id INTEGER PRIMARY KEY, folder_id INTEGER NOT NULL REFERENCES folders(id), file_name TEXT NOT NULL,
               rel_path TEXT NOT NULL UNIQUE COLLATE NOCASE, size INTEGER NOT NULL, mtime_utc INTEGER NOT NULL, content_hash TEXT NOT NULL,
               width INTEGER NOT NULL, height INTEGER NOT NULL, orientation INTEGER NOT NULL DEFAULT 1, user_rotation INTEGER NOT NULL DEFAULT 0,
               taken TEXT, rating INTEGER NOT NULL DEFAULT 0, pick INTEGER NOT NULL DEFAULT 0, color INTEGER NOT NULL DEFAULT 0,
               place_id INTEGER, note TEXT, phash INTEGER, missing INTEGER NOT NULL DEFAULT 0, added_utc INTEGER NOT NULL);
        CREATE TABLE people(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, birth_year INTEGER, death_year INTEGER,
               relation TEXT, note TEXT, cover_face_id INTEGER);
        CREATE TABLE faces(id INTEGER PRIMARY KEY, photo_id INTEGER NOT NULL REFERENCES photos(id), x REAL, y REAL, w REAL, h REAL,
              person_id INTEGER REFERENCES people(id), state INTEGER NOT NULL, source INTEGER NOT NULL, det_score REAL,
              suggested_person_id INTEGER, suggested_score REAL, cluster_id INTEGER, created_utc INTEGER NOT NULL);
        CREATE TABLE places(id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES places(id), name TEXT NOT NULL, UNIQUE(parent_id, name));
        CREATE TABLE recordings(id INTEGER PRIMARY KEY, photo_id INTEGER NOT NULL REFERENCES photos(id), file_name TEXT NOT NULL,
                   duration_ms INTEGER NOT NULL, created_utc INTEGER NOT NULL);
        CREATE TABLE analysis(photo_id INTEGER NOT NULL, task TEXT NOT NULL, model_id TEXT NOT NULL, content_hash TEXT NOT NULL,
                 done_utc INTEGER NOT NULL, PRIMARY KEY(photo_id, task));
        CREATE TABLE saved_filters(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, json TEXT NOT NULL);
        CREATE INDEX idx_photos_folder ON photos(folder_id);
        CREATE INDEX idx_faces_photo ON faces(photo_id);
        CREATE INDEX idx_faces_person ON faces(person_id);
        CREATE INDEX idx_faces_state_cluster ON faces(state, cluster_id);
        """;

    /// <summary>Esquema de vectors.db.</summary>
    public const string CreateVectorsSql = """
        CREATE TABLE IF NOT EXISTS face_vectors(face_id INTEGER, model_id TEXT, vec BLOB, PRIMARY KEY(face_id, model_id));
        CREATE TABLE IF NOT EXISTS image_vectors(photo_id INTEGER, model_id TEXT, vec BLOB, PRIMARY KEY(photo_id, model_id));
        """;

    /// <summary>Esquema de thumbs.db.</summary>
    public const string CreateThumbsSql = """
        CREATE TABLE IF NOT EXISTS thumbs(photo_id INTEGER PRIMARY KEY, mtime_utc INTEGER, jpeg BLOB);
        """;

    /// <summary>Esquema de faces.db.</summary>
    public const string CreateFaceCropsSql = """
        CREATE TABLE IF NOT EXISTS crops(face_id INTEGER PRIMARY KEY, jpeg BLOB);
        """;

    /// <summary>
    /// Migración 2 (módulo `metadatos`): GPS de cada foto y cola de escritura a los ficheros.
    /// Los disparadores marcan la foto cuando cambia un dato editable; `argos_track()` permite
    /// suspenderlos durante el escaneo y la importación.
    /// </summary>
    public const string MigrateMetadataSql = """
        ALTER TABLE photos ADD COLUMN lat REAL;
        ALTER TABLE photos ADD COLUMN lon REAL;
        ALTER TABLE photos ADD COLUMN gps_state INTEGER NOT NULL DEFAULT 0;
        CREATE TABLE metadata_dirty(photo_id INTEGER PRIMARY KEY, since_utc INTEGER NOT NULL,
                                    attempts INTEGER NOT NULL DEFAULT 0, last_error TEXT,
                                    rev INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX idx_photos_gps_state ON photos(gps_state);
        CREATE TRIGGER trg_meta_photo AFTER UPDATE OF taken, rating, pick, color ON photos
          WHEN argos_track() BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev) VALUES (NEW.id, unixepoch(), 1)
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        CREATE TRIGGER trg_meta_face_ins AFTER INSERT ON faces
          WHEN argos_track() AND NEW.person_id IS NOT NULL BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev) VALUES (NEW.photo_id, unixepoch(), 1)
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        CREATE TRIGGER trg_meta_face_upd AFTER UPDATE OF person_id, x, y, w, h ON faces
          WHEN argos_track() AND (NEW.person_id IS NOT NULL OR OLD.person_id IS NOT NULL) BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev) VALUES (NEW.photo_id, unixepoch(), 1)
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        CREATE TRIGGER trg_meta_face_del AFTER DELETE ON faces
          WHEN argos_track() AND OLD.person_id IS NOT NULL BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev) VALUES (OLD.photo_id, unixepoch(), 1)
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        CREATE TRIGGER trg_meta_person AFTER UPDATE OF name ON people
          WHEN argos_track() BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev)
            SELECT DISTINCT photo_id, unixepoch(), 1 FROM faces WHERE person_id = NEW.id AND true
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        """;

    /// <summary>
    /// Migración 3 (tarea 101): encuadre del retrato de una persona en coordenadas relativas a la
    /// foto (0..1). Nulo significa el comportamiento anterior, recortando la cara.
    /// </summary>
    public const string MigratePortraitCropSql = """
        ALTER TABLE people ADD COLUMN cover_x REAL;
        ALTER TABLE people ADD COLUMN cover_y REAL;
        ALTER TABLE people ADD COLUMN cover_w REAL;
        ALTER TABLE people ADD COLUMN cover_h REAL;
        """;

    /// <summary>
    /// Migración 4 (tarea 118): registro de impresión. Una fila por trabajo; solo se añade, nunca
    /// se borra ni se reescribe.
    /// </summary>
    public const string MigratePrintLogSql = """
        CREATE TABLE print_log(id INTEGER PRIMARY KEY,
            when_utc INTEGER NOT NULL,
            photo_id INTEGER,
            rel_path TEXT,
            sheet_name TEXT NOT NULL,
            sheet_width_cm REAL NOT NULL,
            sheet_height_cm REAL NOT NULL,
            paper_size TEXT,
            paper_type TEXT,
            quality TEXT,
            dpi INTEGER NOT NULL,
            pixel_width INTEGER NOT NULL,
            pixel_height INTEGER NOT NULL,
            enlargement REAL NOT NULL,
            copies INTEGER NOT NULL,
            borderless INTEGER NOT NULL,
            printer TEXT NOT NULL,
            profile TEXT);
        CREATE INDEX idx_print_log_when ON print_log(when_utc);
        """;

    /// <summary>
    /// Migración 5 (tarea 129): datos de las notas de audio. La transcripción se guarda en
    /// `transcript_segments` y su índice FTS5 de contenido externo. `transcript_fts` se mantiene
    /// con los disparadores de la documentación de FTS5.
    /// </summary>
    public const string MigrateAudioNotesSql = """
        ALTER TABLE recordings ADD COLUMN title TEXT;
        ALTER TABLE recordings ADD COLUMN session_id INTEGER;
        ALTER TABLE recordings ADD COLUMN listened_utc INTEGER;
        ALTER TABLE recordings ADD COLUMN transcript_state INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE recordings ADD COLUMN transcript_text TEXT;
        ALTER TABLE recordings ADD COLUMN transcript_model TEXT;
        ALTER TABLE recordings ADD COLUMN transcript_error TEXT;
        CREATE TABLE transcript_segments(recording_id INTEGER NOT NULL REFERENCES recordings(id) ON DELETE CASCADE,
            start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, text TEXT NOT NULL);
        CREATE INDEX ix_transcript_segments_rec ON transcript_segments(recording_id, start_ms);
        CREATE VIRTUAL TABLE transcript_fts USING fts5(text, content='transcript_segments',
            content_rowid='rowid', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER transcript_segments_ai AFTER INSERT ON transcript_segments BEGIN
          INSERT INTO transcript_fts(rowid, text) VALUES (new.rowid, new.text);
        END;
        CREATE TRIGGER transcript_segments_ad AFTER DELETE ON transcript_segments BEGIN
          INSERT INTO transcript_fts(transcript_fts, rowid, text) VALUES ('delete', old.rowid, old.text);
        END;
        CREATE TRIGGER transcript_segments_au AFTER UPDATE ON transcript_segments BEGIN
          INSERT INTO transcript_fts(transcript_fts, rowid, text) VALUES ('delete', old.rowid, old.text);
          INSERT INTO transcript_fts(rowid, text) VALUES (new.rowid, new.text);
        END;
        """;

    /// <summary>
    /// Migración 6 (tarea 157): el lugar de la foto también se escribe en el fichero. Recrea el
    /// disparador para que un cambio de `place_id` marque la foto como pendiente.
    /// </summary>
    public const string MigratePlaceMetadataSql = """
        DROP TRIGGER IF EXISTS trg_meta_photo;
        CREATE TRIGGER trg_meta_photo AFTER UPDATE OF taken, rating, pick, color, place_id ON photos
          WHEN argos_track() BEGIN
            INSERT INTO metadata_dirty(photo_id, since_utc, rev) VALUES (NEW.id, unixepoch(), 1)
            ON CONFLICT(photo_id) DO UPDATE SET rev = rev + 1, attempts = 0, last_error = NULL;
          END;
        """;

    /// <summary>Pasos de migración ordenados de argos.db.</summary>
    public static readonly IReadOnlyList<(int Version, string Sql)> Migrations = new[]
    {
        (1, CreateArgosSql),
        (2, MigrateMetadataSql),
        (3, MigratePortraitCropSql),
        (4, MigratePrintLogSql),
        (5, MigrateAudioNotesSql),
        (6, MigratePlaceMetadataSql),
    };
}
