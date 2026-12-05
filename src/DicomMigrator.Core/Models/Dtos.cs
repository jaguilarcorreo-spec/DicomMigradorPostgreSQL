namespace DicomMigrator.Core.Models;

// ══════════════════════════════════════════════════════════════════════════════
// REUTILIZADOS DEL DICOMPACSTESTER (sin cambios)
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>Qué usa un nodo DICOM: si algo lo usa, no se puede eliminar (las claves son Restrict).</summary>
public record NodeUsage(List<string> Migrations, List<string> DiscoveryJobs)
{
    public bool InUse => Migrations.Count > 0 || DiscoveryJobs.Count > 0;
}

/// <summary>Resultado de C-ECHO. Idéntico al del Tester.</summary>
public class EchoResult
{
    public bool    Success      { get; set; }
    public int?    DicomStatus  { get; set; }
    public long    DurationMs   { get; set; }
    public string? ErrorMessage { get; set; }
    public List<string> Logs    { get; set; } = [];
}

/// <summary>Health of a single DICOM node as last probed by C-ECHO.</summary>
public class NodeHealth
{
    public string   Alias      { get; set; } = "";
    public bool     Reachable  { get; set; }
    public long     DurationMs { get; set; }
    public string?  Error      { get; set; }
    public DateTime CheckedAt  { get; set; }
}

/// <summary>Combined origin + destination health for a migration.</summary>
public class ConnectionHealth
{
    public int        MigrationId { get; set; }
    public NodeHealth? Origin     { get; set; }
    public NodeHealth? Destination{ get; set; }
    public DateTime    CheckedAt  { get; set; }
}

/// <summary>Parámetros de C-FIND. Idéntico al del Tester.</summary>
public class CFindQuery
{
    public string  Level              { get; set; } = "STUDY";
    public string? PatientId          { get; set; }
    public string? PatientName        { get; set; }
    public string? StudyDate          { get; set; }
    public string? AccessionNumber    { get; set; }
    public string? StudyInstanceUid   { get; set; }
    public string? SeriesInstanceUid  { get; set; }
    public string? SopInstanceUid     { get; set; }
    public string? Modality           { get; set; }
    public string? ModalitiesInStudy  { get; set; }
    /// <summary>Rango horario DICOM "HHMMSS-HHMMSS" para acotar la consulta por hora
    /// (subdivisión del descubrimiento). Vacío/nulo = sin filtro de hora.</summary>
    public string? StudyTime          { get; set; }
    public int?    MaxResults         { get; set; }
}

/// <summary>Resultado de C-FIND. Idéntico al del Tester.</summary>
public class CFindResult
{
    public bool    Success      { get; set; }
    public int?    DicomStatus  { get; set; }
    public long    DurationMs   { get; set; }
    public List<DicomStudyDto> Studies { get; set; } = [];
    public string? ErrorMessage { get; set; }
    public List<string> Logs    { get; set; } = [];
    /// <summary>True if the query failed because the remote PACS REJECTED the association
    /// (AE Title no autorizado, etc.) — a permanent configuration problem that will fail
    /// on every retry, as opposed to a transient network/timeout issue.</summary>
    public bool    ConfigurationError { get; set; }
}

/// <summary>Referencia a una instancia DICOM (Nivel 2 de verificación).</summary>
public class DicomInstanceRef
{
    public string SeriesInstanceUid { get; set; } = string.Empty;
    public string SopInstanceUid    { get; set; } = string.Empty;
}

/// <summary>Resultado de enumerar las instancias (SOP UIDs) de un estudio
/// mediante C-FIND a nivel IMAGE. Base del Nivel 2 de verificación.</summary>
public class CFindInstancesResult
{
    public bool    Success      { get; set; }
    public int?    DicomStatus  { get; set; }
    public long    DurationMs   { get; set; }
    public string? ErrorMessage { get; set; }
    public List<DicomInstanceRef> Instances { get; set; } = [];
    /// <summary>Ver CFindResult.ConfigurationError.</summary>
    public bool    ConfigurationError { get; set; }
}

/// <summary>Resumen de una captura de UIDs de origen (Nivel 2, Fase 1b).</summary>
public class InstanceCaptureResult
{
    public int StudiesCaptured   { get; set; }
    public int StudiesSkipped    { get; set; }
    public int StudiesFailed     { get; set; }
    public int InstancesCaptured { get; set; }
    public string? ErrorMessage  { get; set; }
    public List<string> Failures { get; set; } = [];
}

/// <summary>DTO de estudio DICOM. Idéntico al del Tester.</summary>
public class DicomStudyDto
{
    public string? PatientId         { get; set; }
    public string? PatientName       { get; set; }
    public string? StudyDate         { get; set; }
    public string? AccessionNumber   { get; set; }
    public string? StudyInstanceUid  { get; set; }
    public string? ModalitiesInStudy { get; set; }
    public string? StudyDescription  { get; set; }
    public string? SeriesInstanceUid { get; set; }
    public string? Modality          { get; set; }
    public string? SopInstanceUid    { get; set; }
    public int?    NumberOfInstances { get; set; }
    public int?    NumberOfSeries    { get; set; }

    // ── Claves de retorno adicionales (v207) ──────────────────────────────────
    // Atributos opcionales (Tipo 3): el PACS puede devolverlos vacíos.
    public string? StudyTime         { get; set; }   // (0008,0030)
    public string? InstitutionName   { get; set; }   // (0008,0080)
    public string? RetrieveAETitle   { get; set; }   // (0008,0054)
    public string? PatientBirthDate  { get; set; }   // (0010,0030)
    public string? PatientSex        { get; set; }   // (0010,0040)
    public string? IssuerOfPatientId { get; set; }   // (0010,0021)
}

/// <summary>Parámetros de QIDO-RS. Idéntico al del Tester con Offset añadido.</summary>
public class QidoQuery
{
    public string  Level             { get; set; } = "studies";
    public string? StudyInstanceUid  { get; set; }
    public string? SeriesInstanceUid { get; set; }
    public string? PatientId         { get; set; }
    public string? PatientName       { get; set; }
    public string? StudyDate         { get; set; }
    public string? AccessionNumber   { get; set; }
    public string? Modality          { get; set; }
    public string? ModalitiesInStudy { get; set; }
    /// <summary>Rango horario DICOM "HHMMSS-HHMMSS" (QIDO range matching sobre StudyTime).
    /// Vacío/nulo = sin filtro de hora.</summary>
    public string? StudyTime         { get; set; }
    public int     Limit             { get; set; } = 100;
    public int     Offset            { get; set; } = 0;
    public string? IncludeField      { get; set; }
}

/// <summary>Resultado de QIDO-RS. Idéntico al del Tester.</summary>
public class QidoResult
{
    public bool    Success      { get; set; }
    public int     HttpStatus   { get; set; }
    public long    DurationMs   { get; set; }
    /// <summary>Elementos que traía la respuesta, incluidos los descartados (sirve para
    /// saber si una página vino llena al paginar).</summary>
    public int     ResultCount  { get; set; }
    /// <summary>Elementos de la respuesta que no se pudieron leer (sin StudyInstanceUID o
    /// con estructura inesperada): no están en Studies.</summary>
    public int     SkippedCount { get; set; }
    public string? RawJson      { get; set; }
    public List<DicomStudyDto>          Studies         { get; set; } = [];
    public Dictionary<string, string>   ResponseHeaders { get; set; } = [];
    public string? ErrorMessage { get; set; }
    public string  RequestUrl   { get; set; } = string.Empty;
    /// <summary>True si el fallo fue HTTP 401/403 (credenciales rechazadas) — un problema
    /// de configuración permanente, no una caída temporal del PACS destino.</summary>
    public bool    ConfigurationError { get; set; }
}

/// <summary>Petición de C-MOVE. Idéntico al del Tester.</summary>
public class CMoveRequest
{
    public string  Level            { get; set; } = "STUDY";
    public string  StudyInstanceUid { get; set; } = string.Empty;
    public string? SeriesInstanceUid { get; set; }
    public string? SopInstanceUid   { get; set; }
    public string  DestinationAet   { get; set; } = string.Empty;
}

/// <summary>Resultado de C-MOVE. Idéntico al del Tester.</summary>
public class CMoveResult
{
    public bool    Success           { get; set; }
    public int?    DicomStatus       { get; set; }
    public long    DurationMs        { get; set; }
    public int     Completed         { get; set; }
    public int     Failed            { get; set; }
    public int     Warning           { get; set; }
    public int     Remaining         { get; set; }
    /// <summary>True si llegó la respuesta FINAL (no Pending) del C-MOVE. Si es false con
    /// Completed &gt; 0, el C-MOVE se cortó a medias: el estudio NO está migrado entero.</summary>
    public bool    FinalResponseReceived { get; set; }
    /// <summary>Comentario de error (0000,0902) del PACS, p. ej. "VNAPRE is a unknown move
    /// destination". Va aparte de ErrorMessage para no alterar la detección de errores de
    /// conexión, que se basa en el texto de ErrorMessage.</summary>
    public string? ErrorComment      { get; set; }
    /// <summary>Instancias que el destino no guardó, según el origen: lista Failed SOP Instance
    /// UID List (0008,0058) de la respuesta del C-MOVE. Opcional: muchos PACS no la envían.</summary>
    public List<string> FailedSopInstanceUids { get; set; } = [];
    public int     ReceivedCount     { get; set; }   // instancias realmente llegadas al SCP
    public string  DownloadDirectory { get; set; } = string.Empty;
    public string? ErrorMessage      { get; set; }
    /// <summary>True if the C-MOVE failed because the SOURCE PACS could not be reached
    /// (association rejected, connection lost, timeout) rather than because the study
    /// is genuinely missing. Such studies should be retried as a transient error, not
    /// counted as a permanent migration failure.</summary>
    public bool    ConnectionError   { get; set; }
    /// <summary>True if the SOURCE PACS rejected the association (AE Title no autorizado,
    /// etc.) — a permanent configuration problem, distinct from ConnectionError (which
    /// covers genuinely transient network/timeout failures).</summary>
    public bool    ConfigurationError { get; set; }
    public List<string> Logs         { get; set; } = [];
}

/// <summary>Resultado de WADO-RS + STOW-RS (transferencia DICOMweb).</summary>
public class WadoStowResult
{
    public bool    Success       { get; set; }
    public int     HttpStatus    { get; set; }
    public long    DurationMs    { get; set; }
    public long    TotalBytes    { get; set; }
    public int     ObjectCount   { get; set; }
    public string? ErrorMessage  { get; set; }
    public List<string> Logs     { get; set; } = [];
}

/// <summary>Progreso de descarga WADO-RS. Idéntico al del Tester.</summary>
public class WadoProgress
{
    public string Phase          { get; set; } = "";
    public int    ObjectsWritten { get; set; }
    public long   BytesReceived  { get; set; }
    public long   TotalBytes     { get; set; }
    public int    Percent        => TotalBytes > 0 ? (int)(BytesReceived * 100 / TotalBytes) : -1;
}

// ══════════════════════════════════════════════════════════════════════════════
// NUEVOS DTOs ESPECÍFICOS DE MIGRACIÓN
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>Resultado de un C-FIND o QIDO-RS usado para verificar un estudio en destino.</summary>
public class VerificationResult
{
    public bool    StudyFoundInDest      { get; set; }
    public bool    SeriesCountMatch      { get; set; }
    public bool    InstanceCountMatch    { get; set; }
    public int?    DestSeriesCount       { get; set; }
    public int?    DestInstanceCount     { get; set; }
    public long    DurationMs            { get; set; }
    public string? ErrorMessage          { get; set; }
    /// <summary>True if the verification query itself could not complete (PACS down,
    /// timeout, network/transport error) — as opposed to the study being genuinely
    /// absent or mismatched. In this case the study should NOT be marked VerifyFailed;
    /// it stays verifiable and is retried (the destination couldn't be reached).</summary>
    public bool    ConnectionError       { get; set; }
    /// <summary>True if ConnectionError is due to a PERMANENT configuration problem
    /// (association/credenciales rechazadas por el destino) rather than a genuinely
    /// transient network issue — no tiene sentido esperar a que se "recupere" solo.</summary>
    public bool    ConfigurationError    { get; set; }
    /// <summary>True si el destino SÍ respondió, pero con un error a la consulta de este
    /// estudio (estado DIMSE de fallo, HTTP 400/404/413/500…, o empezó a responder y no
    /// terminó). No es una caída: es un fallo del estudio que gasta intento y, agotados,
    /// acaba en VerifyFailed con el motivo (DCM-2). Antes se trataba como ConnectionError
    /// y el estudio se repetía para siempre, auto-pausando toda la verificación.</summary>
    public bool    DestQueryFailed       { get; set; }
    // ── Nivel 2 (comparación de conjuntos de UIDs) ──
    public bool    Level2Checked         { get; set; }
    /// <summary>Comprobación realmente aplicada: UidSet | Counts | ExistenceOnly.</summary>
    public string? VerifiedBy            { get; set; }
    public int     SourceUidCount        { get; set; }
    public int     DestUidCount          { get; set; }
    public int     MissingCount          { get; set; }
    public int     ExtraCount            { get; set; }
    public List<string> MissingUids      { get; set; } = [];
    public List<string> Logs            { get; set; } = [];
}

/// <summary>Resultado de importación de CSV de estudios.</summary>
public class CsvImportResult
{
    public int     TotalRows       { get; set; }
    public int     ValidRows       { get; set; }
    public int     InvalidRows     { get; set; }
    public int     DuplicateRows   { get; set; }
    public int     ImportedRows    { get; set; }
    public List<string> Errors     { get; set; } = [];
    public List<string> Warnings   { get; set; } = [];
}

/// <summary>Totales por migración para el Excel de resumen (BD-4): sumas de instancias y
/// primeras/últimas fechas de migración y verificación, calculados en la base.</summary>
public sealed class MigrationExportTotals
{
    public int       MigrationId     { get; set; }
    public long      SourceInstances { get; set; }
    public long      TargetInstances { get; set; }
    public DateTime? MigrationStart   { get; set; }
    public DateTime? MigrationEnd     { get; set; }
    public DateTime? VerificationStart { get; set; }
    public DateTime? VerificationEnd   { get; set; }
}

/// <summary>Estadísticas resumen de una migración para el dashboard.</summary>
public class MigrationStats
{
    public int  MigrationId          { get; set; }
    public long Total                { get; set; }
    public long Pending              { get; set; }
    public long Queued               { get; set; }
    public long Migrating            { get; set; }
    public long Migrated             { get; set; }
    public long VerificationPending  { get; set; }
    public long Verified             { get; set; }
    public long Failed               { get; set; }
    public long RetryPending         { get; set; }
    public long VerifyFailed         { get; set; }
    public long VerifyRetryPending   { get; set; }
    public long Cancelled            { get; set; }

    /// <summary>Sum of individual study transfer times (accumulated CPU time), in seconds.</summary>
    public double TotalMigrationSeconds     { get; set; }

    /// <summary>Sum of individual study verification times (accumulated CPU time), in seconds.</summary>
    public double TotalVerificationSeconds  { get; set; }

    /// <summary>Wall-clock time: first MigrationStartDate to last MigrationDate, in seconds.</summary>
    public double WallMigrationSeconds      { get; set; }

    /// <summary>Wall-clock time: first VerificationStartDate to last VerificationDate, in seconds.</summary>
    public double WallVerificationSeconds   { get; set; }

    public double ProgressPercent =>
        Total > 0 ? Math.Round((Migrated + Verified + VerificationPending) * 100.0 / Total, 1) : 0;

    public double VerificationPercent =>
        Total > 0 ? Math.Round(Verified * 100.0 / Total, 1) : 0;

    public double MigrationOnlyPercent =>
        Total > 0 ? Math.Round((Migrated + VerificationPending) * 100.0 / Total, 1) : 0;

    public double? EstimatedDaysRemaining { get; set; }
    public double? AvgStudiesPerDay       { get; set; }
}

/// <summary>Filtro avanzado para consulta de estudios de una migración.</summary>
public class StudyFilter
{
    public string? StudyInstanceUid  { get; set; }
    public string? PatientId         { get; set; }
    public string? AccessionNumber   { get; set; }
    public string? StudyDateFrom     { get; set; }
    public string? StudyDateTo       { get; set; }
    public string? Modality          { get; set; }
    public string? Status            { get; set; }
    public bool?   HasError          { get; set; }
    public int?    MinRetries        { get; set; }
    public int?    MaxRetries        { get; set; }
    public int     PageSize          { get; set; } = 50;
    public int     PageNumber        { get; set; } = 1;

    // ── Paginación keyset (cursor) ──────────────────────────────────────────
    // Para grandes volúmenes, en vez de OFFSET (que recorre y descarta las filas
    // anteriores), se pagina con un cursor: "dame las siguientes N filas después
    // de esta". El cursor es el par (DiscoveryDate, Id) de la última fila vista.
    // Null = primera página.
    public DateTime? CursorDiscoveryDate { get; set; }
    public long?     CursorId            { get; set; }
}

// ── Discovery Engine (RF-020) ───────────────────────────────────────────────
public class DiscoveryStats
{
    public int    JobId                { get; set; }
    public int    TotalPartitions      { get; set; }
    public int    CompletedPartitions  { get; set; }
    public int    SubdividedPartitions { get; set; }
    public int    PendingPartitions    { get; set; }
    public int    RunningPartitions    { get; set; }
    public int    FailedPartitions     { get; set; }
    public int    TruncatedPartitions  { get; set; }

    public int    TotalRequests        { get; set; }
    public int    OkRequests           { get; set; }
    public int    FailedRequests       { get; set; }

    public int    StudiesDiscovered    { get; set; }
    public int    StudiesNew           { get; set; }
    public int    StudiesExisting      { get; set; }

    public double ElapsedSeconds       { get; set; }
    public double? EstimatedRemainingSeconds { get; set; }

    /// <summary>
    /// Partitions that have been fully processed — no more work pending on them.
    /// Includes: Completed, Subdivided (work delegated to children), Failed, PossiblyTruncated.
    /// Excludes: Pending, Running.
    /// </summary>
    public int ProcessedPartitions =>
        CompletedPartitions + SubdividedPartitions + FailedPartitions + TruncatedPartitions;

    public double ProgressPercent =>
        TotalPartitions > 0
            ? Math.Round(ProcessedPartitions * 100.0 / TotalPartitions, 1)
            : 0;
}

public class DiscoveredStudyFilter
{
    public int?    DiscoveryJobId { get; set; }
    public string? StudyInstanceUid { get; set; }
    public string? PatientId      { get; set; }
    public string? AccessionNumber { get; set; }
    public string? StudyDateFrom  { get; set; }
    public string? StudyDateTo    { get; set; }
    public string? Modality       { get; set; }
    /// <summary>Reglas de la creación de migración. Solo las aplica el poblado.</summary>
    public InventoryFilter? Rules { get; set; }
    public int     PageSize       { get; set; } = 50;
    public int     PageNumber     { get; set; } = 1;
}

public class CsvImportStats
{
    public int     TotalLines  { get; set; }
    public int     Inserted    { get; set; }
    public int     Updated     { get; set; }
    public int     Skipped     { get; set; }   // blank or duplicate UID in same file
    public int     Errors      { get; set; }   // lines with missing/invalid UID
    public List<string> ErrorDetails { get; set; } = [];
}

// ══════════════════════════════════════════════════════════════════════════════
// RENDIMIENTO DE UNA MIGRACIÓN (pestaña «Rendimiento» de la ficha)
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>Datos en bruto para la pestaña Rendimiento: todo sale de los estudios de la
/// migración (fechas de inicio y fin, imágenes, modalidad, estado) y de su auditoría
/// (pausas, auto-pausas, reintentos). Sin tablas nuevas. Fechas en UTC; la pantalla las pasa
/// a la zona horaria de la migración.</summary>
public sealed class MigrationPerformanceData
{
    public long Total { get; set; }
    public long Migrated { get; set; }
    public long Failed { get; set; }
    public long Verified { get; set; }
    public long VerifyFailed { get; set; }
    /// <summary>Imágenes (SourceInstanceCount) de los estudios migrados.</summary>
    public long Images { get; set; }
    /// <summary>Suma de lo que tardó cada estudio migrado (tiempo de hilo).</summary>
    public double ThreadSeconds { get; set; }
    public DateTime? FirstStartUtc { get; set; }
    public DateTime? LastEndUtc { get; set; }
    public long FailedPartial { get; set; }
    public long FailedNoSend { get; set; }
    /// <summary>Tramos de trabajo: unión de los intervalos inicio → fin de los estudios
    /// migrados; los huecos de menos de 5 min cuentan como trabajo.</summary>
    public List<PerfInterval> Islands { get; set; } = [];
    public List<PerfInterval> VerifyIslands { get; set; } = [];
    /// <summary>Estudios e imágenes por tramo de 15 min (UTC) según la hora en que terminó cada estudio.</summary>
    public List<PerfBin> Bins { get; set; } = [];
    public List<PerfType> Types { get; set; } = [];
    /// <summary>Estudios por duración: &lt;2 s, 2-5 s, 5-15 s, 15-60 s, 1-5 min, 5-15 min, &gt;15 min.</summary>
    public long[] DurationBuckets { get; set; } = new long[7];
    /// <summary>Arranques, pausas, cierres de ventana… en orden: los guardados en
    /// MigrationPerformance más los que sigan en la auditoría.</summary>
    public List<PerfEvent> Events { get; set; } = [];
    /// <summary>C-MOVE fallidos que volvieron a la cola (gastando intento).</summary>
    public long RetriedMoves { get; set; }
    /// <summary>C-MOVE «sin envío» devueltos sin gastar intento (episodio del origen).</summary>
    public long NoSendReturns { get; set; }
}

public sealed record PerfInterval(DateTime StartUtc, DateTime EndUtc);
public sealed record PerfBin(DateTime StartUtc, long Studies, long Images);
/// <summary>Por tipo (modalidad principal, o «+» = el resto): duraciones en segundos.</summary>
public sealed record PerfType(string Key, long Studies, long Images, double AvgSeconds, double MedianSeconds,
                              double P95Seconds, double ThreadSeconds);
/// <summary>Evento de la línea de tiempo. <paramref name="Kind"/>: S arranque, C fin, W cierre
/// de ventana, O apertura, L licencia, PA auto-pausa, PN auto-pausa por origen sin envío,
/// PC pausa por configuración, PM pausa manual.</summary>
public sealed record PerfEvent(DateTime Utc, string Kind);
