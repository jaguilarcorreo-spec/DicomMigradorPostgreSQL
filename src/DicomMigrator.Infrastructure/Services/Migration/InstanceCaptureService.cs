// ══════════════════════════════════════════════════════════════════════════════
//  InstanceCaptureService.cs
//  Nivel 2 de verificación — captura de UIDs de ORIGEN en el DESCUBRIMIENTO.
//  Enumera los SOPInstanceUID de cada estudio de un DiscoveryJob SIGUIENDO EL MÉTODO
//  DE CONSULTA del propio job: QIDO-instances si descubre por QIDO, C-FIND IMAGE si
//  descubre por C-FIND. Los jobs CSV (sin protocolo de consulta) caen al auto por
//  capacidad del nodo (QIDO si tiene DICOMweb, C-FIND IMAGE si no). Los persiste
//  (DiscoveredInstance). Idempotente (borra y reinserta por estudio).
//  Proceso gobernado por jobId (Start/Pause/Resume/Stop), espejando verificación.
//  Al crear una migración desde el inventario, estos UIDs se copian a
//  MigrationInstance (ver ImportFromInventoryAsync, Opción A).
// ══════════════════════════════════════════════════════════════════════════════
using DicomMigrator.Core.Interfaces;
using DicomMigrator.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DicomMigrator.Infrastructure.Services.Migration;

public class InstanceCaptureService(
    IDiscoveryJobRepository       jobRepo,
    IDiscoveredStudyRepository    discStudyRepo,
    IDiscoveredInstanceRepository discInstanceRepo,
    INodeRepository               nodeRepo,
    IDimseService                 dimse,
    IDicomWebService              dicomWeb,
    IServiceScopeFactory          scopeFactory,
    ILogger<InstanceCaptureService> logger) : IInstanceCaptureService
{
    // Registro en memoria de capturas en marcha (para pausar/reanudar). Estático
    // porque el servicio es Scoped pero el proceso debe sobrevivir entre peticiones.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, CancellationTokenSource> _captureCts = new();

    // ── Proceso gobernado (por job) ───────────────────────────────────────────
    public async Task StartCaptureAsync(int jobId, CancellationToken ct = default)
    {
        // Guardia de arranque ATÓMICA (mismo patrón que DiscoveryEngine/MigrationWorker/
        // VerificationService): reserva el slot en _captureCts en un solo paso. Antes había
        // una ventana entre "comprobar" (TryGetValue) y "reservar" (asignación) en la que dos
        // StartCaptureAsync concurrentes podían lanzar dos juegos de workers para el mismo job.
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (!_captureCts.TryAdd(jobId, linkedCts))
        {
            if (!_captureCts.TryGetValue(jobId, out var existing))
                continue; // el registro desapareció justo ahora (otra sesión terminó) — reintentar

            if (!existing.IsCancellationRequested)
            {
                linkedCts.Dispose();
                logger.LogWarning("La captura del job {Id} ya está en marcha", jobId);
                return;
            }

            // Entrada de una sesión ya cancelada (pausada/parada) cuyo handler aún no ha
            // limpiado: la reemplazamos atómicamente. Si cambió entretanto, reintentamos.
            if (_captureCts.TryUpdate(jobId, linkedCts, existing))
                break;
        }
        var token = linkedCts.Token;

        try
        {
            // Reanudar (estado previo "Paused") conserva el cronómetro; un inicio nuevo lo reinicia.
            var job0 = await jobRepo.GetByIdAsync(jobId);
            var resume = job0?.CaptureStatus == "Paused";
            await jobRepo.SetCaptureRunningAsync(jobId, resetTimer: !resume);
        }
        catch
        {
            // El arranque falló ANTES de lanzar la tarea de captura: liberar el slot
            // reservado para no dejar el job bloqueado (el continuation de abajo no
            // llegará a ejecutarse).
            if (_captureCts.TryRemove(jobId, out var reserved))
                reserved.Dispose();
            throw;
        }
        logger.LogInformation("Captura Nivel 2 iniciada · job {Id}", jobId);

        var task = Task.Run(() => CaptureForJobAsync(jobId, false, token), token);

        _ = task.ContinueWith(async t =>
        {
            try
            {
                var isCurrent = _captureCts.TryGetValue(jobId, out var current) && ReferenceEquals(current, linkedCts);
                if (!isCurrent) return;

                _captureCts.TryRemove(jobId, out var removed);
                removed?.Dispose();

                if (linkedCts.IsCancellationRequested)
                    return;   // Pause/Stop ya fijó el estado

                using var scope = scopeFactory.CreateScope();
                var jr = scope.ServiceProvider.GetRequiredService<IDiscoveryJobRepository>();
                var status = t.IsFaulted || t.Result?.ErrorMessage is not null ? "Failed" : "Completed";
                // Cuadre de los contadores de UIDs del job (se mantienen estudio a estudio;
                // esto corrige cualquier desvío). Un solo recuento al terminar. Si falla, se
                // quedan los acumulados, que ya son correctos salvo carreras raras.
                try { await scope.ServiceProvider.GetRequiredService<IDiscoveredInstanceRepository>().RecountForJobAsync(jobId); }
                catch (Exception rex) { logger.LogWarning(rex, "No se pudieron recalcular los contadores de UIDs del job {Id} (no crítico).", jobId); }
                await jr.FinishCaptureAsync(jobId, status);
                logger.LogInformation("Captura Nivel 2 {Status} · job {Id}", status, jobId);

                // ── Notificación por correo (v227) ──
                try
                {
                    var job = await jr.GetByIdAsync(jobId);
                    var r   = t.Result;
                    await scope.ServiceProvider.GetRequiredService<INotificationService>()
                        .RaiseAsync(NotificationEvents.CaptureFinished, job?.Name ?? $"#{jobId}", new (string, string)[]
                        {
                            ("Origen → Destino", $"{job?.SourcePacs?.Alias ?? "?"} → Inventario MOVE"),
                        }, jobId, "discovery",
                        kpis: new (string, string)[]
                        {
                            ("Capturados", (r?.StudiesCaptured ?? 0).ToString("N0")),
                            ("Saltados",   (r?.StudiesSkipped ?? 0).ToString("N0")),
                            ("Fallidos",   (r?.StudiesFailed ?? 0).ToString("N0")),
                            ("Instancias", (r?.InstancesCaptured ?? 0).ToString("N0")),
                        });
                }
                catch (Exception nex) { logger.LogWarning(nex, "Notificación de fin de captura (job {Id}) falló (no crítico).", jobId); }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error en el handler de finalización de captura · job {Id}", jobId);
            }
        }, TaskScheduler.Default);
    }

    public async Task PauseCaptureAsync(int jobId)
    {
        if (_captureCts.TryRemove(jobId, out var cts)) { cts.Cancel(); cts.Dispose(); }
        await jobRepo.UpdateCaptureStatusAsync(jobId, "Paused");
        logger.LogInformation("Captura Nivel 2 pausada · job {Id}", jobId);
    }

    // Reanudar = reiniciar: idempotente, salta los estudios ya capturados.
    public Task ResumeCaptureAsync(int jobId, CancellationToken ct = default)
        => StartCaptureAsync(jobId, ct);

    public async Task StopCaptureAsync(int jobId)
    {
        if (_captureCts.TryRemove(jobId, out var cts)) { cts.Cancel(); cts.Dispose(); }
        await jobRepo.UpdateCaptureStatusAsync(jobId, "Idle");
        logger.LogInformation("Captura Nivel 2 detenida · job {Id}", jobId);
    }

    // ── Captura (motor) ───────────────────────────────────────────────────────
    public async Task<InstanceCaptureResult> CaptureForJobAsync(
        int jobId, bool forceRecapture = false, CancellationToken ct = default)
    {
        var res = new InstanceCaptureResult();

        var job = await jobRepo.GetByIdAsync(jobId);
        if (job is null)
        {
            res.ErrorMessage = "Lote de descubrimiento no encontrado.";
            return res;
        }

        var origin = await nodeRepo.GetByIdAsync(job.SourcePacsId);
        if (origin is null)
        {
            res.ErrorMessage = "Nodo de origen (PACS del descubrimiento) no encontrado.";
            return res;
        }

        // Estudios a capturar, por tramos de Id y solo (Id, UID) (DISC-14). Sin forceRecapture
        // ya vienen sin los capturados: antes se recorría el inventario entero con la
        // exportación (más de 1 hora por millón de estudios en cada inicio o reanudación) y
        // se hacía una consulta por estudio para saltar los ya capturados. Cada tramo abre y
        // cierra su propio contexto, así que no queda un lector abierto durante los C-FIND.
        var studies = discStudyRepo.StreamCaptureCandidatesAsync(jobId, includeCaptured: forceRecapture, ct);
        var already = forceRecapture ? 0
            : job.CapturedStudies ?? await discInstanceRepo.CountCapturedStudiesForJobAsync(jobId);

        var threads = Math.Max(1, job.WorkerThreads);
        logger.LogInformation("Captura Nivel 2 · job {Id} · {Done} estudios ya capturados · origen {Alias} · {T} hilo(s)",
            jobId, already, origin.Alias, threads);

        // La enumeración sigue el MÉTODO DE CONSULTA del descubrimiento: si el job
        // descubre por QIDO, enumera por QIDO-instances; si por C-FIND, por C-FIND IMAGE.
        // Los jobs CSV no tienen protocolo de consulta → null = auto por capacidad del nodo.
        bool? preferQido = string.Equals(job.DiscoveryType, "CSV", StringComparison.OrdinalIgnoreCase)
            ? null
            : string.Equals(job.QueryMethod, "QIDO", StringComparison.OrdinalIgnoreCase);

        int captured = 0, skipped = already, failed = 0, instances = 0;
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();

        // Paraleliza con el MISMO nº de hilos definido en el job de descubrimiento.
        // Un fallo de un estudio no aborta el resto (se contabiliza y sigue); solo la
        // cancelación (pausa/parada) detiene el proceso. Cada operación abre su propio
        // DbContext vía factory, así que la concurrencia es segura.
        await Parallel.ForEachAsync(studies,
            new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct },
            async (study, token) =>
            {
                try
                {
                    var n = await CaptureForStudyAsync(origin, study.Id, study.Uid, preferQido, token);
                    Interlocked.Increment(ref captured);
                    Interlocked.Add(ref instances, n);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    failures.Add($"{study.Uid}: {ex.Message}");
                    logger.LogWarning(ex, "Captura Nivel 2 falló para estudio {Uid}", study.Uid);
                }
            });

        res.StudiesCaptured   = captured;
        res.StudiesSkipped    = skipped;
        res.StudiesFailed     = failed;
        res.InstancesCaptured = instances;
        res.Failures.AddRange(failures);

        logger.LogInformation("Captura Nivel 2 · job {Id} · capturados={C} saltados={S} fallidos={F} instancias={I}",
            jobId, res.StudiesCaptured, res.StudiesSkipped, res.StudiesFailed, res.InstancesCaptured);

        return res;
    }

    public async Task<int> CaptureForStudyAsync(
        DicomNode originNode, long discoveredStudyId, string studyInstanceUid,
        bool? preferQido = null, CancellationToken ct = default)
    {
        // La enumeración sigue el método del descubrimiento (preferQido): true = QIDO-instances,
        // false = C-FIND IMAGE. Si no se especifica (jobs CSV, o llamada suelta), se decide por
        // capacidad del nodo (regla 4A): QIDO si tiene DICOMweb, C-FIND IMAGE si no.
        var useQido = preferQido
            ?? (originNode.HasDicomWeb
                && !string.IsNullOrWhiteSpace(originNode.WebBaseUrl ?? originNode.QidoBaseUrl));

        var enumRes = useQido
            ? await dicomWeb.EnumerateInstancesAsync(originNode, studyInstanceUid, ct)
            : await dimse.EnumerateInstancesAsync(originNode, studyInstanceUid, ct);
        if (!enumRes.Success)
            throw new InvalidOperationException(enumRes.ErrorMessage
                ?? (useQido ? "QIDO-instances sin éxito." : "C-FIND IMAGE sin éxito."));

        // Idempotente: delete-then-insert, con los contadores del job, en una transacción.
        return await discInstanceRepo.ReplaceForStudyAsync(discoveredStudyId,
            enumRes.Instances.Select(i => (i.SeriesInstanceUid, i.SopInstanceUid)));
    }
}
