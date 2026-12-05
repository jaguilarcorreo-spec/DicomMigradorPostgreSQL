using DicomMigrator.Core.Models;

namespace DicomMigrator.Core.Interfaces;

// ══════════════════════════════════════════════════════════════════════════════
// REPOSITORIOS
// ══════════════════════════════════════════════════════════════════════════════

public interface INodeRepository
{
    Task<List<DicomNode>> GetAllAsync();
    Task<DicomNode?> GetByIdAsync(int id);
    Task<DicomNode> CreateAsync(DicomNode node);
    Task<DicomNode> UpdateAsync(DicomNode node);
    /// <summary>Migraciones (como origen o destino) y lotes de descubrimiento que usan el nodo.</summary>
    Task<NodeUsage> GetUsageAsync(int id);
    /// <summary>Elimina el nodo. Si alguna migración o lote lo usa, lanza InvalidOperationException.</summary>
    Task DeleteAsync(int id);
}

// ── Notificaciones por correo (v227) ────────────────────────────────────────
public interface INotificationRepository
{
    /// <summary>Config (fila única). Devuelve valores por defecto si aún no se ha guardado.</summary>
    Task<NotificationSettings> GetSettingsAsync();
    Task SaveSettingsAsync(NotificationSettings settings);
    Task AddToOutboxAsync(NotificationOutbox item);
    /// <summary>Correos pendientes con intentos por debajo del máximo, más antiguos primero.</summary>
    Task<List<NotificationOutbox>> GetPendingAsync(int maxAttempts, int take = 50);
    Task MarkSentAsync(long id);
    Task MarkAttemptAsync(long id, int attempts, string error, bool giveUp);
}

/// <summary>Servicio de notificaciones: encola eventos, procesa el outbox y envía pruebas.</summary>
public interface INotificationService
{
    /// <summary>Encola un correo para un evento SI está activado en la config. No lanza:
    /// una notificación nunca debe romper el proceso que la origina.</summary>
    Task RaiseAsync(string eventKind, string entityName,
        IReadOnlyList<(string Label, string Value)> facts,
        int? refId = null, string? refType = null,
        IReadOnlyList<(string Label, string Value)>? kpis = null,
        CancellationToken ct = default);

    /// <summary>Envía un correo de prueba con la config actual. Devuelve (ok, error).</summary>
    Task<(bool ok, string? error)> SendTestAsync(CancellationToken ct = default);

    /// <summary>Vacía el outbox: envía los pendientes por SMTP con reintentos. Lo llama el
    /// servicio de fondo periódicamente.</summary>
    Task ProcessOutboxAsync(CancellationToken ct = default);
}

public interface IMigrationRepository
{
    Task<List<Migration>> GetAllAsync();
    Task<Migration?> GetByIdAsync(int id);
    Task<Migration> CreateAsync(Migration migration);
    Task<Migration> UpdateAsync(Migration migration);
    Task<bool> UpdateStatusAsync(int id, string status);
    /// <summary>Update VerificationStatus (Idle|Running|Paused|Completed), independent of Status.</summary>
    Task<bool> UpdateVerificationStatusAsync(int id, string verificationStatus);
    /// <summary>Set/clear the flag marking the MIGRATION as auto-paused by connection errors.</summary>
    Task SetMigrationAutoPausedAsync(int id, bool autoPaused);
    /// <summary>Marca o desmarca la migración como pausada por su ventana horaria (CONC-8).</summary>
    Task SetPausedByWindowAsync(int id, bool pausedByWindow);
    /// <summary>Marca o desmarca la migración como pausada por licencia no válida (OPS-5).</summary>
    Task SetPausedByLicenseAsync(int id, bool pausedByLicense);
    /// <summary>Set/clear the flag marking the VERIFICATION as auto-paused by connection errors.</summary>
    Task SetVerificationAutoPausedAsync(int id, bool autoPaused);
    /// <summary>All migrations currently auto-paused (migration or verification) due to
    /// connection errors, with origin/dest nodes loaded — for the auto-resume watcher.</summary>
    Task<List<Migration>> GetAutoPausedAsync();
    // ── Poblado desde inventario en segundo plano (v225) ─────────────────────
    /// <summary>Marca el inicio del poblado: PopulateStatus=Running, total y job de origen.</summary>
    Task SetPopulateRunningAsync(int id, int total, int sourceJobId);
    /// <summary>Actualiza el nº de estudios ya poblados (para la barra de progreso).</summary>
    Task UpdatePopulateProgressAsync(int id, int done);
    /// <summary>Finaliza el poblado con Completed o Failed (+ mensaje opcional de error).</summary>
    Task FinishPopulateAsync(int id, string status, string? error = null);
    /// <summary>Migraciones con PopulateStatus=Running (para reanudar huérfanas al arrancar).</summary>
    Task<List<Migration>> GetPopulatingAsync();
    /// <summary>Reemplaza POR COMPLETO los tramos horarios de una migración. Pasar una
    /// lista vacía elimina toda restricción horaria. Es la vía explícita para editar
    /// ventanas: UpdateAsync nunca las borra, para que un guardado de otros campos no
    /// se lleve por delante la configuración horaria.</summary>
    Task SetWindowsAsync(int migrationId, IReadOnlyList<ExecutionWindow> windows);
    /// <summary>Borra la migración con sus estudios, instancias y auditoría, por lotes (DISC-13).
    /// <paramref name="progress"/> recibe los estudios borrados hasta el momento.</summary>
    Task DeleteAsync(int id, IProgress<long>? progress = null);
}

/// <summary>Poblado de una migración desde el inventario de un Discovery Job, en segundo
/// plano y con progreso (v225). Evita bloquear la petición al insertar estudios y copiar
/// UIDs Nivel 2 de inventarios grandes.</summary>
public interface IMigrationPopulateService
{
    /// <summary>Arranca el poblado en background. Vuelve de inmediato; el avance se
    /// consulta por las columnas Populate* de la migración.</summary>
    Task StartAsync(int migrationId, int sourceJobId, CancellationToken ct = default);

    /// <summary>True si esa migración tiene un poblado en marcha en esta instancia.</summary>
    bool IsRunning(int migrationId);
}

/// <summary>Servicio de captura de UIDs de ORIGEN (Nivel 2 de verificación).</summary>
public interface IInstanceCaptureService
{
    /// <summary>Captura los UIDs de origen de todos los estudios de un job de
    /// descubrimiento (salta los ya capturados salvo forceRecapture).</summary>
    Task<InstanceCaptureResult> CaptureForJobAsync(int jobId, bool forceRecapture = false, CancellationToken ct = default);

    /// <summary>Captura (enumera + persiste) los UIDs de origen de un estudio descubierto.</summary>
    Task<int> CaptureForStudyAsync(DicomNode originNode, long discoveredStudyId, string studyInstanceUid, bool? preferQido = null, CancellationToken ct = default);

    // ── Proceso gobernado (Start/Pause/Resume/Stop), por job ──────────────────
    Task StartCaptureAsync(int jobId, CancellationToken ct = default);
    Task PauseCaptureAsync(int jobId);
    Task ResumeCaptureAsync(int jobId, CancellationToken ct = default);
    Task StopCaptureAsync(int jobId);
}

/// <summary>Repositorio de instancias (UIDs) de ORIGEN capturadas en el descubrimiento (Nivel 2).</summary>
public interface IDiscoveredInstanceRepository
{
    /// <summary>Sustituye los UIDs capturados de un estudio (borra y reinserta) y ajusta los
    /// contadores CapturedStudies / CapturedInstances de su job, todo en una transacción.
    /// Devuelve cuántos UIDs quedan guardados.</summary>
    Task<int> ReplaceForStudyAsync(long discoveredStudyId,
        IEnumerable<(string SeriesInstanceUid, string SopInstanceUid)> instances);
    /// <summary>Recalcula desde las instancias los contadores de UIDs del job (un recorrido
    /// de sus instancias: con decenas de millones, minutos). Al terminar la enumeración y
    /// para los jobs sin contadores.</summary>
    Task RecountForJobAsync(int jobId, CancellationToken ct = default);
    /// <summary>Calcula los contadores de los jobs que aún no los tienen (NULL). Devuelve cuántos.</summary>
    Task<int> RecountMissingAsync(CancellationToken ct = default);
    Task<int> CountForStudyAsync(long discoveredStudyId);
    /// <summary>Nº de estudios de un job que ya tienen UIDs capturados (para la barra de progreso de enumeración).</summary>
    Task<int> CountCapturedStudiesForJobAsync(int jobId);
    /// <summary>Nº total de instancias (UIDs) capturadas de un job (acumulado).</summary>
    Task<int> CountInstancesForJobAsync(int jobId);
}

/// <summary>Repositorio de instancias (UIDs) de ORIGEN para verificación Nivel 2.</summary>
public interface IInstanceRepository
{
    /// <summary>Inserta el conjunto de instancias (Series/SOP UID) de un estudio.</summary>
    Task<int> AddRangeAsync(long migrationStudyId,
        IEnumerable<(string SeriesInstanceUid, string SopInstanceUid)> instances);

    /// <summary>Nº de instancias capturadas para un estudio.</summary>
    Task<int> CountForStudyAsync(long migrationStudyId);

    /// <summary>True si la migración tiene UIDs (instancias) copiados, es decir, si es
    /// Nivel 2. Comprueba existencia (EXISTS), sin contar: con millones de instancias el
    /// recuento costaba más de medio segundo y se repetía en cada refresco del detalle.</summary>
    Task<bool> HasAnyForMigrationAsync(int migrationId);

    /// <summary>Conjunto de SOPInstanceUID capturados de un estudio (para comparar en verificación).</summary>
    Task<HashSet<string>> GetSopUidsForStudyAsync(long migrationStudyId);

    /// <summary>Borra las instancias capturadas de un estudio (para re-captura).</summary>
    Task DeleteForStudyAsync(long migrationStudyId);
}

public interface IStudyRepository
{
    /// <summary>Página de estudios para la pestaña Estudios. Sin VerifyMissingUids (UI-15):
    /// pedirla aparte con GetMissingUidsAsync al abrir el informe de un estudio.</summary>
    Task<List<MigrationStudy>> GetPagedAsync(int migrationId, StudyFilter filter);
    /// <summary>Lista de SOPInstanceUID que faltan en destino de un estudio (informe Nivel 2).</summary>
    Task<string?> GetMissingUidsAsync(long studyId);
    /// <summary>Recalcula la composición del lote (estudios e imágenes por mes y modalidad
    /// principal) en una sola consulta y la guarda en MigrationComposition. Se llama sola
    /// al terminar BulkInsertAsync e ImportFromInventoryAsync.</summary>
    Task RecomputeCompositionAsync(int migrationId, CancellationToken ct = default);
    /// <summary>Composición guardada del lote; vacía si aún no se ha calculado.</summary>
    Task<List<MigrationCompositionRow>> GetCompositionAsync(int migrationId);
    /// <summary>Datos de la pestaña Rendimiento (ver MigrationPerformanceData). Recorre los
    /// estudios de la migración: no va en el refresco automático, solo al abrir la pestaña o
    /// con ↺. <paramref name="ownModalities"/>: modalidades con fila propia en la tabla por
    /// tipo; el resto se agrupa en «+» (Otras), como en la pestaña Gráficas.</summary>
    Task<MigrationPerformanceData> GetPerformanceAsync(int migrationId, IReadOnlyList<string> ownModalities,
        CancellationToken ct = default);
    /// <summary>Copia a MigrationPerformance los eventos de la línea de tiempo de la migración
    /// que haya en la auditoría (acumulando, sin repetir), para que sobrevivan a la purga.</summary>
    Task SavePerformanceEventsAsync(int migrationId, CancellationToken ct = default);
    /// <summary>
    /// Keyset (cursor) pagination — scales to millions of rows without the OFFSET
    /// penalty. Returns the next PageSize rows after the cursor in the filter.
    /// Order is DiscoveryDate DESC, Id DESC (Id breaks ties for a stable cursor).
    /// </summary>
    Task<List<MigrationStudy>> GetPageKeysetAsync(int migrationId, StudyFilter filter);
    Task<int> CountAsync(int migrationId, StudyFilter filter);
    Task<MigrationStudy?> GetByIdAsync(long id);
    Task<MigrationStudy?> GetByUidAsync(int migrationId, string studyInstanceUid);
    /// <summary>Stream studies matching the filter in pages without loading the full set into memory.</summary>
    IAsyncEnumerable<MigrationStudy> StreamForExportAsync(int migrationId, StudyFilter filter, CancellationToken ct = default);
    /// <summary>Totales por migración para el Excel de resumen, en una sola consulta agregada
    /// (BD-4). Clave: MigrationId; las migraciones sin estudios no aparecen.</summary>
    Task<Dictionary<int, MigrationExportTotals>> GetExportTotalsAsync(CancellationToken ct = default);

    /// <summary>Bulk-insert discovered studies (ignores existing UIDs).</summary>
    Task<int> BulkInsertAsync(int migrationId, IEnumerable<MigrationStudy> studies);
    /// <summary>Import studies from the Discovery inventory into a migration, applying optional
    /// filter. Works in batches, reporting progress via <paramref name="onProgress"/>
    /// (studies done, total) and honouring cancellation. Idempotent (skips existing).</summary>
    Task<int> ImportFromInventoryAsync(int migrationId, DiscoveredStudyFilter filter,
        Func<int, int, Task>? onProgress = null, CancellationToken ct = default);

    /// <summary>Pick next pending study for a worker (atomic lock).</summary>
    Task<MigrationStudy?> AcquireNextPendingAsync(int migrationId, string workerId,
        IEnumerable<string> modalityPriority, int retryDelaySeconds = 60,
        DateOnly? startFromDate = null, bool oldestFirst = false);

    /// <summary>Atomically acquire the next study to verify ('Migrated' or due
    /// 'VerifyRetryPending'), using the SEPARATE verification lock so it never
    /// collides with migration workers. Sets VerificationPending + verify lock.</summary>
    Task<MigrationStudy?> AcquireNextForVerificationAsync(int migrationId, string workerId,
        int retryDelaySeconds = 60);

    /// <summary>Finalize a verification attempt with retry logic mirroring migration:
    /// Verified on success; VerifyRetryPending if retries remain; Failed if exhausted.
    /// Solo si el estudio sigue 'VerificationPending' (CONC-10); false si cambió entretanto.</summary>
    Task<bool> CompleteVerificationAsync(long id, bool success, int maxRetries,
        int? targetSeries, int? targetInstances, string? error = null,
        int missingCount = 0, int extraCount = 0, string? missingUids = null,
        string? verifiedBy = null);

    /// <summary>Release the verification lock and return the study to 'Migrated'
    /// WITHOUT consuming a retry — used when the destination couldn't be reached
    /// (connection error), so the study is verified again later, not failed. Only acts while
    /// the study is still 'VerificationPending' (never undoes a recorded result).</summary>
    Task ReleaseVerificationLockAsync(long id);

    /// <summary>True if the migration still has studies to verify: any in 'Migrated',
    /// 'VerificationPending' (in flight) or 'VerifyRetryPending' (awaiting retry).</summary>
    Task<bool> HasVerificationWorkPendingAsync(int migrationId);

    /// <summary>True si queda trabajo de migración: algún estudio Pending, Migrating o
    /// RetryPending (EXISTS; para que un worker decida si sale).</summary>
    Task<bool> HasMigrationWorkPendingAsync(int migrationId);

    /// <summary>Recalcula ModalityRank de los estudios en cola según la prioridad de
    /// modalidades de la migración (CONC-9). Devuelve cuántos cambiaron.</summary>
    Task<int> RecomputeModalityRankAsync(int migrationId, IReadOnlyList<string> modalityPriority);

    /// <summary>Cierra un intento de migración: solo si el estudio sigue 'Migrating' y
    /// bloqueado por <paramref name="workerId"/> (CONC-10). False si cambió entretanto (lo
    /// rescató otro proceso, o lo reinició o canceló una acción manual): no se pisa.</summary>
    Task<bool> UpdateStatusAsync(long id, string status, string workerId, string? error = null);
    Task UpdateVerificationAsync(long id, string status, int? targetSeries, int? targetInstances);
    Task UpdateVerificationStartAsync(long id);
    /// <summary>Return up to 'limit' studies currently in VerificationPending state.
    /// Always reads from the start (no offset): callers drain the set by changing
    /// each study's status as they process it, so re-querying brings the remainder.</summary>
    Task<List<MigrationStudy>> GetNextVerificationBatchAsync(int migrationId, int limit, CancellationToken ct = default);
    /// <summary>Bulk-transition all Migrated studies of a migration to VerificationPending
    /// in a single UPDATE. Returns the number of studies affected.</summary>
    Task<int> EnqueueAllMigratedForVerificationAsync(int migrationId);
    /// <summary>Mark study as VerificationPending without setting VerificationStartDate — timer starts when worker picks it up.</summary>
    Task EnqueueForVerificationAsync(long id);
    /// <summary>Marca el estudio 'Migrating' CONSERVANDO el lock del worker (LockedByWorker
    /// + LockDate renovado), para que un 'Migrating' huérfano tras una caída sea rescatable.
    /// False si el estudio ya no está 'Queued' para ese worker (CONC-10): no hay que migrarlo.</summary>
    Task<bool> MarkMigratingAsync(long id, string workerId);
    /// <summary>Latido del C-MOVE: renueva LockDate si el estudio sigue 'Migrating' y
    /// bloqueado por ese worker. False si ya no lo tiene.</summary>
    Task<bool> RenewMigrationLockAsync(long id, string workerId);
    /// <summary>Devuelve a 'Pending' los estudios 'Queued'/'Migrating' de esa migración
    /// bloqueados por ese worker (al terminar el worker).</summary>
    Task ReleaseLocksAsync(int migrationId, string workerId);
    /// <summary>Devuelve a 'Pending' TODOS los estudios 'Queued'/'Migrating' de la migración
    /// (de cualquier worker), sin consumir reintento. Solo es seguro llamarlo cuando no hay
    /// workers de migración vivos para ella (arranque/reanudación). Devuelve cuántos rescató.</summary>
    Task<int> ReleaseOrphanMigrationLocksAsync(int migrationId);
    /// <summary>Libera TODOS los locks huérfanos de una migración (de cualquier worker),
    /// devolviendo a 'Pending'/'Migrated' los estudios que quedaron en estado intermedio
    /// ('Queued'/'Migrating' o en verificación) tras una caída del proceso. Pensado para el
    /// arranque en instancia única, donde un proceso recién iniciado no tiene workers vivos,
    /// por lo que cualquier lock existente es necesariamente huérfano. No espera a la caducidad.</summary>
    Task ReleaseOrphanLocksAsync(int migrationId);
    /// <summary>Return a single study to 'Pending' and clear its migration lock without
    /// consuming a retry — used on a SOURCE connection error (transient).</summary>
    Task ReleaseMigrationLockAsync(long id);
    /// <summary>Aparta un estudio a 'RetryPending' sin gastar intento (RetryCount igual) y quita
    /// su lock: se volverá a tomar cuando no quede ningún 'Pending' y haya pasado el retardo de
    /// reintento. Para un estudio sin envío durante un episodio del origen: devolverlo a
    /// 'Pending' hacía que otro worker lo tomara al instante, en bucle.</summary>
    Task DeferMigrationAsync(long id);
    Task RetryFailedAsync(int migrationId);
    /// <summary>Requeue studies that FAILED VERIFICATION (VerifyFailed) back to
    /// 'Migrated' so the verification workers retry them, resetting VerifyRetryCount.</summary>
    Task RetryVerifyFailedAsync(int migrationId);
    // ── Acciones manuales sobre un estudio (CONC-10) ─────────────────────────
    // Atómicas y solo desde estados de reposo: comprueban el estado en el mismo UPDATE. Así
    // no pisan a un worker que acaba de tomar el estudio (antes la pantalla decidía con el
    // estado que tenía cargado y se escribía solo por Id). False = el estudio ya no estaba
    // en un estado que lo permita.
    /// <summary>Pending / RetryPending → Cancelled.</summary>
    Task<bool> CancelStudyAsync(long id);
    /// <summary>Failed / Cancelled / Migrated / Verified → Pending, como nuevo (contadores a 0).</summary>
    Task<bool> ResetStudyAsync(long id);
    /// <summary>Failed → RetryPending (sin gastar intento, como «Reintentar fallidos»).</summary>
    Task<bool> RetryStudyAsync(long id);
    Task<MigrationStats> GetStatsAsync(int migrationId);
    /// <summary>Recuentos por estado de TODAS las migraciones en una sola consulta
    /// (índice MigrationId+MigrationStatus). Sin tiempos: para listas y totales. Las
    /// migraciones sin estudios no aparecen en el diccionario.</summary>
    Task<Dictionary<int, MigrationStats>> GetCountsByMigrationAsync();
    Task ExportToCsvAsync(int migrationId, StudyFilter filter, Stream output);

    /// <summary>Delete all studies of a migration (reset to pre-discovery state).</summary>
    Task DeleteAllAsync(int migrationId, IProgress<long>? progress = null);
}

public interface IAuditLogRepository
{
    Task<List<MigrationAuditLog>> GetAsync(int migrationId, int limit = 200);
    /// <summary>Fetch the most recent N audit log entries across ALL migrations in a single query.</summary>
    Task<List<MigrationAuditLog>> GetRecentAsync(int limit = 200);
    Task AddAsync(MigrationAuditLog log);
}

public interface ILocalConfigRepository
{
    Task<LocalConfiguration> GetAsync();
    Task<LocalConfiguration> SaveAsync(LocalConfiguration config);
}

// ── Discovery Engine (RF-020) ───────────────────────────────────────────────
/// <summary>Usuarios locales de la aplicación (autenticación).</summary>
public interface IUserRepository
{
    Task<AppUser?> GetByUserNameAsync(string userName);
    Task<AppUser?> GetByIdAsync(int id);
    Task<List<AppUser>> GetAllAsync();
    Task<AppUser> AddAsync(AppUser user);
    Task UpdateAsync(AppUser user);
    /// <summary>Nº de usuarios dados de alta. Se usa para sembrar el primer administrador.</summary>
    Task<int> CountAsync();
    /// <summary>Cambia el sello de seguridad: invalida todas las sesiones del usuario
    /// (al cerrar sesión). Ver AppUser.SecurityStamp.</summary>
    Task RotateSecurityStampAsync(int userId);
    /// <summary>Asigna un sello al usuario si aún no tiene (usuarios creados antes de que
    /// existiera el sello) y devuelve el sello vigente. Con dos accesos simultáneos, ambos
    /// obtienen el mismo.</summary>
    Task<string> EnsureSecurityStampAsync(int userId);
    /// <summary>Login fallido: suma 1 a FailedAttempts de forma atómica (los fallos en
    /// paralelo no se pierden) y, si se indica, bloquea la cuenta hasta esa fecha (SEC-6).</summary>
    Task RecordFailedLoginAsync(int userId, DateTime? lockUntil);
    /// <summary>Login correcto: pone a cero los fallos, quita el bloqueo, anota la fecha y,
    /// si se indica, guarda el hash regenerado de la MISMA contraseña (no cambia el sello).</summary>
    Task RecordSuccessfulLoginAsync(int userId, string? rehashedPassword);
}

public interface IDiscoveryJobRepository
{
    Task<List<DiscoveryJob>> GetAllAsync();
    Task<DiscoveryJob?> GetByIdAsync(int id);
    Task<DiscoveryJob> CreateAsync(DiscoveryJob job);
    Task<DiscoveryJob> UpdateAsync(DiscoveryJob job);
    Task<bool> UpdateStatusAsync(int id, string status);
    /// <summary>Cambia solo el límite de resultados del job (DISC-7: el PACS corta antes).</summary>
    Task SetPacsResultLimitAsync(int id, int limit);
    /// <summary>Update CaptureStatus (Idle|Running|Paused|Completed|Failed) for Nivel 2 UID capture.</summary>
    Task<bool> UpdateCaptureStatusAsync(int id, string captureStatus);
    /// <summary>Marca la enumeración como Running. Si resetTimer, reinicia el cronómetro
    /// (inicio=ahora, fin=null); si no (reanudación), conserva las marcas.</summary>
    Task<bool> SetCaptureRunningAsync(int id, bool resetTimer);
    /// <summary>Fija el estado final de la enumeración (Completed|Failed) y la marca de fin.</summary>
    Task<bool> FinishCaptureAsync(int id, string captureStatus);
    /// <summary>Reset a job to as-if-never-started: partitions back to Pending, counters zeroed, discovered studies and request logs removed. Config preserved.</summary>
    Task ResetJobAsync(int id, IProgress<long>? progress = null);
    /// <summary>Reset all Failed partitions back to Pending so workers pick them up on the next run. Returns number of partitions reset.</summary>
    Task<int> RetryFailedPartitionsAsync(int jobId);
    /// <summary>Parse a CSV stream and upsert studies into the discovery inventory. Returns (inserted, updated, skipped, errors).</summary>
    Task<CsvImportStats> ImportFromCsvAsync(int jobId, Stream csvStream, CancellationToken ct = default);
    /// <summary>Borra el job con su inventario (estudios e instancias), peticiones y particiones,
    /// por lotes (DISC-13). <paramref name="progress"/> recibe los estudios borrados.</summary>
    Task DeleteAsync(int id, IProgress<long>? progress = null);

    // Partitions
    Task<List<DiscoveryPartition>> GetPartitionsAsync(int jobId);
    /// <summary>Paged partitions. Returns (items, totalCount).</summary>
    Task<(List<DiscoveryPartition> items, int total)> GetPartitionsPagedAsync(int jobId, int pageNumber, int pageSize);
    Task AddPartitionsAsync(IEnumerable<DiscoveryPartition> partitions);
    /// <summary>Delete all partitions of a job. Used when the job's date range changes,
    /// so stale partitions from a previous configuration don't linger.</summary>
    Task DeletePartitionsAsync(int jobId);
    Task<DiscoveryPartition?> AcquireNextPendingPartitionAsync(int jobId, string workerId);
    /// <summary>Devuelve a 'Pending' las particiones 'Running' huérfanas del job (sin consumir
    /// AttemptCount). Solo es seguro sin workers vivos del job. Devuelve cuántas rescató.</summary>
    Task<int> ReleaseOrphanPartitionsAsync(int jobId);
    /// <summary>Devuelve a 'Pending' UNA partición que su worker no pudo cerrar (fallo pasajero
    /// de la BD), sin consumir AttemptCount. Solo si sigue en 'Running'.</summary>
    Task ReleasePartitionAsync(long partitionId);
    Task UpdatePartitionAsync(DiscoveryPartition partition);

    // Stats
    Task<DiscoveryStats> GetStatsAsync(int jobId);
    Task AddRequestLogAsync(DiscoveryRequest request);
}

public interface IDiscoveredStudyRepository
{
    Task<List<DiscoveredStudy>> GetPagedAsync(DiscoveredStudyFilter filter);
    /// <summary>Agregados por partición (columnas SERIE/INSTANCE UIDs): suma de series y nº de
    /// UIDs capturados, solo de las particiones indicadas (la página que se ve): contar las de
    /// todo el job recorría todas sus instancias.</summary>
    Task<Dictionary<int, (int Series, int Instances)>> GetPartitionUidStatsAsync(int jobId, IReadOnlyCollection<int> partitionIds);
    Task<int> CountAsync(DiscoveredStudyFilter filter);
    /// <summary>Upsert by StudyInstanceUID. Returns (inserted, updated) counts.</summary>
    Task<(int inserted, int updated)> UpsertAsync(IEnumerable<DiscoveredStudy> studies);
    /// <summary>Return all studies matching the filter (no paging) for export.</summary>
    Task<List<DiscoveredStudy>> GetAllForExportAsync(DiscoveredStudyFilter filter);
    /// <summary>Stream studies in pages without loading the entire result set into memory.</summary>
    IAsyncEnumerable<DiscoveredStudy> StreamForExportAsync(DiscoveredStudyFilter filter, CancellationToken ct = default);
    /// <summary>(Id, UID) de los estudios de un job que hay que capturar (Nivel 2), por tramos
    /// de Id. Sin <paramref name="includeCaptured"/>, solo los que aún no tienen ningún UID
    /// capturado, descartados en la propia consulta (DISC-14).</summary>
    IAsyncEnumerable<(long Id, string Uid)> StreamCaptureCandidatesAsync(int jobId, bool includeCaptured, CancellationToken ct = default);
    /// <summary>Return (minStudyDate, maxStudyDate) for a discovery job's inventory. Nulls if no studies or no dates.</summary>
    Task<(string? min, string? max)> GetStudyDateRangeAsync(int discoveryJobId);
    /// <summary>Qué estudios del inventario entrarían con estas reglas y cuáles no.</summary>
    Task<InventoryPreview> PreviewFilterAsync(int jobId, InventoryFilter rules, CancellationToken ct = default);
    /// <summary>Estudios que las reglas dejan fuera, con el motivo, por tramos.</summary>
    IAsyncEnumerable<(DiscoveredStudy Study, string Reason)> StreamExcludedAsync(int jobId, InventoryFilter rules, CancellationToken ct = default);
}

// ══════════════════════════════════════════════════════════════════════════════
// SERVICIOS DICOM  (los mismos del Tester, reutilizados directamente)
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>
/// Wrapper de los servicios DIMSE del DicomPacsTester.
/// Reutiliza DimseTestService y CMoveService sin modificación.
/// </summary>
public interface IDimseService
{
    Task<EchoResult>  EchoAsync(DicomNode node, CancellationToken ct = default);
    Task<CFindResult> FindAsync(DicomNode node, CFindQuery query, CancellationToken ct = default);
    /// <summary>Enumera las instancias (SOPInstanceUID + SeriesInstanceUID) de un
    /// estudio vía C-FIND a nivel IMAGE. Base del Nivel 2 de verificación.</summary>
    Task<CFindInstancesResult> EnumerateInstancesAsync(DicomNode node, string studyInstanceUid, CancellationToken ct = default);
    Task<CMoveResult> MoveAsync(DicomNode node, CMoveRequest request, CancellationToken ct = default);
}

/// <summary>Live connectivity status of a migration's origin and destination nodes,
/// probed with C-ECHO and cached briefly so the UI can show health without hammering
/// the PACS on every refresh.</summary>
public interface IConnectionHealthService
{
    /// <summary>Get cached health for a migration's nodes, probing if the cache is
    /// stale (older than the cache window). Returns origin and destination status.</summary>
    Task<ConnectionHealth> GetHealthAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Force a fresh probe now, ignoring the cache.</summary>
    Task<ConnectionHealth> ProbeNowAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Probe a single node directly (used by auto-resume to check recovery).</summary>
    Task<NodeHealth> ProbeNodeAsync(DicomNode node, CancellationToken ct = default);

    /// <summary>Comprueba el destino con el MISMO protocolo con el que verifica la
    /// verificación: QIDO-RS si el nodo tiene DICOMweb, C-ECHO si no (CONC-6). Sin caché.</summary>
    Task<NodeHealth> ProbeVerificationTargetAsync(DicomNode node, CancellationToken ct = default);
}

/// <summary>
/// Wrapper de los servicios DICOMweb del DicomPacsTester.
/// Reutiliza DicomWebTestService sin modificación.
/// </summary>
public interface IDicomWebService
{
    Task<QidoResult>     QidoAsync(DicomNode node, QidoQuery query, CancellationToken ct = default);
    /// <summary>Enumera las instancias (SOPInstanceUID + SeriesInstanceUID) de un estudio vía QIDO-RS.</summary>
    Task<CFindInstancesResult> EnumerateInstancesAsync(DicomNode node, string studyInstanceUid, CancellationToken ct = default);
    Task<WadoStowResult> WadoStowAsync(DicomNode origin, DicomNode dest,
                                       string studyUid, CancellationToken ct = default);
}

// ══════════════════════════════════════════════════════════════════════════════
// SERVICIOS DE MIGRACIÓN  (nuevos, específicos de este proyecto)
// ══════════════════════════════════════════════════════════════════════════════

public interface IDiscoveryService
{
    /// <summary>Discover studies via C-FIND and insert into study table.</summary>
    Task<CsvImportResult> DiscoverViaCFindAsync(int migrationId, CFindQuery query, CancellationToken ct = default);

    /// <summary>Discover studies via QIDO-RS and insert into study table.</summary>
    Task<CsvImportResult> DiscoverViaQidoAsync(int migrationId, QidoQuery query, CancellationToken ct = default);

    /// <summary>Import studies from a CSV stream and insert into study table.</summary>
    Task<CsvImportResult> ImportFromCsvAsync(int migrationId, Stream csv, CancellationToken ct = default);
}

public interface IVerificationService
{
    /// <summary>Cancela todas las verificaciones activas al apagar el proceso (sin tocar BD).</summary>
    void CancelAllForShutdown();

    /// <summary>Verify a single migrated study against the destination node.</summary>
    Task<VerificationResult> VerifyStudyAsync(DicomNode destNode, MigrationStudy study,
                                               CancellationToken ct = default);

    /// <summary>Start the verification process: launches worker threads that acquire
    /// 'Migrated' studies one by one (atomic verify-lock), verify them, and retry on
    /// mismatch up to MaxRetries. Runs independently of migration. Idempotent.</summary>
    Task StartVerificationAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Pausa la verificación: cancela los workers al momento; el estudio que se
    /// estuviera verificando vuelve a 'Migrated' sin gastar intento, igual que los no
    /// tomados, y se verifica al reanudar.</summary>
    Task PauseVerificationAsync(int migrationId);

    /// <summary>Resume a paused verification.</summary>
    Task ResumeVerificationAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Stop verification entirely (cancel workers, set status Idle).</summary>
    Task StopVerificationAsync(int migrationId);
}

public interface IMigrationWorker
{
    /// <summary>Start worker threads for a migration. Devuelve false si la licencia no
    /// permite migrar: la migración queda en pausa por licencia y se iniciará sola al haber
    /// una licencia válida (OPS-5). True también si ya estaba en marcha.</summary>
    Task<bool> StartAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Cancela todos los workers activos al apagar el proceso (sin tocar BD).</summary>
    void CancelAllForShutdown();

    /// <summary>Pausa los workers de una migración: cancela su token, el C-MOVE en curso
    /// se corta y el estudio vuelve a 'Pending' sin gastar intento. <paramref name="byWindow"/>:
    /// la pausa la hace el planificador al cerrarse la ventana horaria, y se reanudará
    /// sola al abrirse; si no, es una pausa manual que solo se reanuda a mano.</summary>
    Task PauseAsync(int migrationId, bool byWindow = false);

    /// <summary>Resume workers for a paused migration. Mismo resultado que StartAsync.</summary>
    Task<bool> ResumeAsync(int migrationId, CancellationToken ct = default);

    /// <summary>Aplica el veredicto de licencia en caché (OPS-5): si no permite migrar, pausa
    /// de forma ordenada las migraciones en marcha (pausa por licencia, con aviso); si lo
    /// permite, reanuda las que estaban en pausa por licencia. Devuelve cuántas cambió.</summary>
    Task<int> EnforceLicenseAsync(CancellationToken ct = default);
}

public interface IWindowScheduler
{
    /// <summary>Returns true if this single tramo is currently open.</summary>
    bool IsWindowOpen(ExecutionWindow window);

    /// <summary>Evalúa el conjunto de tramos de una migración: está abierto si lo está
    /// CUALQUIERA de ellos. Una colección vacía o nula significa "sin restricción
    /// horaria" y devuelve true.</summary>
    bool IsWindowOpen(IEnumerable<ExecutionWindow>? windows);

    /// <summary>Background service that starts/pauses migrations based on their windows.</summary>
    Task RunAsync(CancellationToken ct = default);
}

// ── Discovery Engine (RF-020) ───────────────────────────────────────────────
public interface IDiscoveryEngine
{
    /// <summary>Generate daily partitions for a Temporal job based on its date range.</summary>
    Task GeneratePartitionsAsync(int jobId, CancellationToken ct = default);

    /// <summary>Start the discovery worker(s) for a job. Runs in background.</summary>
    Task StartAsync(int jobId, CancellationToken ct = default);

    /// <summary>Pause the discovery job gracefully.</summary>
    Task PauseAsync(int jobId);

    /// <summary>Resume a paused job from the next pending partition.</summary>
    Task ResumeAsync(int jobId, CancellationToken ct = default);
}
