# Consultas SQL útiles de DICOM Migrator

Recopilación de las consultas más representativas usadas durante el proyecto, contra la base PostgreSQL de DICOM Migrator. Se pueden ejecutar desde pgAdmin, DBeaver o `psql`.

- Las marcadas **(lectura)** no cambian nada.
- Las marcadas **(escritura)** modifican datos: ejecútalas solo en la situación descrita, mejor con la aplicación parada y con una copia de seguridad reciente.
- Donde pone `'NOMBRE DE LA MIGRACION'`, `61` o un UID, pon el de tu caso. Para ver los nombres e ids:

```sql
SELECT "Id", "Name", "Status", "VerificationStatus" FROM "Migrations" ORDER BY "Id";
```

Para el informe completo de rendimiento de uno o varios lotes, listo para Excel, usa las funciones de [Informe-Rendimiento.sql](Informe-Rendimiento.sql) (ver [Informe-Rendimiento.md](Informe-Rendimiento.md)). Para los estudios fallidos con sus instancias y el motivo, [Informe-Fallidos.sql](Informe-Fallidos.sql) (ver [Informe-Fallidos.md](Informe-Fallidos.md)). Las consultas de esta página sirven para preguntas sueltas.

---

## 1. Rendimiento de una migración

### 1.1 Tiempo real de trabajo frente a tiempo de calendario (lectura)

Une los intervalos de todos los estudios en tramos de trabajo: un hueco de más de 5 minutos sin ningún estudio en curso (una pausa por ventana, una parada…) separa dos tramos. Devuelve cuántos tramos hubo, el tiempo trabajado, el de calendario y la diferencia.

```sql
WITH mig AS (SELECT "Id" FROM "Migrations" WHERE "Name" = 'NOMBRE DE LA MIGRACION'),
iv AS (
    SELECT s."MigrationStartDate" AS s, s."MigrationDate" AS e
    FROM "MigrationStudies" s JOIN mig ON s."MigrationId" = mig."Id"
    WHERE s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"),
ord AS (SELECT s, e, max(e) OVER (ORDER BY s, e ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev_end FROM iv),
grp AS (SELECT s, e, sum(CASE WHEN prev_end IS NULL OR s > prev_end + interval '5 minutes' THEN 1 ELSE 0 END)
                     OVER (ORDER BY s, e) AS g FROM ord),
tramos AS (SELECT min(s) AS s, max(e) AS e FROM grp GROUP BY g)
SELECT count(*)                                         AS tramos_de_trabajo,
       justify_interval(sum(e - s))                     AS tiempo_activo,
       justify_interval(max(e) - min(s))                AS tiempo_calendario,
       justify_interval((max(e) - min(s)) - sum(e - s)) AS tiempo_sin_trabajo,
       round(extract(epoch FROM sum(e - s)))::bigint    AS segundos_activos
FROM tramos;
```

### 1.2 Cada tramo de trabajo y la pausa que hubo antes (lectura)

Las mismas islas que la anterior, una fila por tramo: inicio, fin, duración, estudios y cuánto duró el parón previo. Sirve para ver las noches de una ventana horaria.

```sql
WITH mig AS (SELECT "Id" FROM "Migrations" WHERE "Name" = 'NOMBRE DE LA MIGRACION'),
iv AS (
    SELECT s."MigrationStartDate" AS s, s."MigrationDate" AS e
    FROM "MigrationStudies" s JOIN mig ON s."MigrationId" = mig."Id"
    WHERE s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"),
ord AS (SELECT s, e, max(e) OVER (ORDER BY s, e ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev_end FROM iv),
grp AS (SELECT s, e, sum(CASE WHEN prev_end IS NULL OR s > prev_end + interval '5 minutes' THEN 1 ELSE 0 END)
                     OVER (ORDER BY s, e) AS g FROM ord),
tramos AS (SELECT min(s) AS s, max(e) AS e, count(*) AS estudios FROM grp GROUP BY g)
SELECT row_number() OVER (ORDER BY s) AS tramo, s AS inicio, e AS fin,
       justify_interval(e - s) AS duracion, estudios,
       justify_interval(s - lag(e) OVER (ORDER BY s)) AS pausa_antes
FROM tramos ORDER BY s;
```

### 1.3 Ritmo: segundos por instancia, por 1.000 instancias e hilos trabajando (lectura)

Ritmo real (sobre el tiempo trabajado) y ritmo por hilo (sobre la suma de lo que tardó cada estudio). El cociente entre los dos es el número medio de hilos que trabajaban a la vez.

```sql
WITH mig AS (SELECT "Id" FROM "Migrations" WHERE "Name" = 'NOMBRE DE LA MIGRACION'),
st AS (
    SELECT s."MigrationStartDate" AS s, s."MigrationDate" AS e, coalesce(s."SourceInstanceCount", 0) AS inst
    FROM "MigrationStudies" s JOIN mig ON s."MigrationId" = mig."Id"
    WHERE s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"),
ord AS (SELECT s, e, max(e) OVER (ORDER BY s, e ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev_end FROM st),
grp AS (SELECT s, e, sum(CASE WHEN prev_end IS NULL OR s > prev_end + interval '5 minutes' THEN 1 ELSE 0 END)
                     OVER (ORDER BY s, e) AS g FROM ord),
activo AS (SELECT sum(extract(epoch FROM t.e - t.s)) AS seg FROM (SELECT min(s) s, max(e) e FROM grp GROUP BY g) t),
tot AS (SELECT count(*) AS estudios, sum(inst) AS instancias, sum(extract(epoch FROM e - s)) AS seg_hilos FROM st)
SELECT tot.estudios, tot.instancias, round(activo.seg) AS segundos_activos,
       round((activo.seg / nullif(tot.instancias, 0))::numeric, 3)           AS seg_por_instancia_real,
       round((activo.seg / nullif(tot.instancias, 0) * 1000)::numeric, 1)    AS seg_por_1000_instancias_real,
       round((tot.instancias / nullif(activo.seg, 0))::numeric, 1)           AS instancias_por_segundo,
       round((tot.seg_hilos / nullif(tot.instancias, 0) * 1000)::numeric, 1) AS seg_por_1000_instancias_por_hilo,
       round((tot.seg_hilos / nullif(activo.seg, 0))::numeric, 2)            AS hilos_trabajando_de_media
FROM tot, activo;
```

### 1.4 Comparar dos migraciones: duración por estudio y paralelismo (lectura)

Resumen rápido para comparar dos lotes. Ojo: «reloj_s» es tiempo de calendario, con pausas incluidas; para el tiempo sin pausas usa la 1.1.

```sql
SELECT m."Name",
       count(*)                                                                         AS estudios,
       min(s."MigrationStartDate")                                                      AS inicio,
       max(s."MigrationDate")                                                           AS fin,
       round(extract(epoch FROM max(s."MigrationDate") - min(s."MigrationStartDate")))  AS reloj_s,
       round(avg(extract(epoch FROM s."MigrationDate" - s."MigrationStartDate"))::numeric, 1) AS media_s,
       round((percentile_cont(0.5) WITHIN GROUP (ORDER BY extract(epoch FROM s."MigrationDate" - s."MigrationStartDate")))::numeric, 1) AS mediana_s,
       round((sum(extract(epoch FROM s."MigrationDate" - s."MigrationStartDate"))
              / nullif(extract(epoch FROM max(s."MigrationDate") - min(s."MigrationStartDate")), 0))::numeric, 2) AS paralelismo,
       round((sum(s."SourceInstanceCount")
              / nullif(extract(epoch FROM max(s."MigrationDate") - min(s."MigrationStartDate")), 0))::numeric, 1) AS imagenes_por_s
FROM "MigrationStudies" s JOIN "Migrations" m ON m."Id" = s."MigrationId"
WHERE m."Name" IN ('MIGRACION A', 'MIGRACION B')
  AND s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" IS NOT NULL
GROUP BY m."Name" ORDER BY m."Name";
```

### 1.5 Top 20 estudios con más instancias de una migración (lectura)

Con su tiempo de migración y su ritmo. Útil para ver cuánto pesan los TC y RM grandes.

```sql
SELECT s."StudyInstanceUid", s."AccessionNumber", s."StudyDate",
       s."ModalitiesInStudy"                                   AS modalidades,
       s."SourceSeriesCount"                                   AS series_origen,
       s."SourceInstanceCount"                                 AS instancias_origen,
       s."TargetInstanceCount"                                 AS instancias_destino,
       s."MigrationStatus"                                     AS estado,
       justify_interval(s."MigrationDate" - s."MigrationStartDate") AS tiempo_migracion,
       round((s."SourceInstanceCount"
              / nullif(extract(epoch FROM s."MigrationDate" - s."MigrationStartDate"), 0))::numeric, 1) AS instancias_por_segundo
FROM "MigrationStudies" s
JOIN "Migrations" m ON m."Id" = s."MigrationId"
WHERE m."Name" = 'NOMBRE DE LA MIGRACION' AND s."SourceInstanceCount" IS NOT NULL
ORDER BY s."SourceInstanceCount" DESC, s."Id"
LIMIT 20;
```

### 1.6 Configuración de varias migraciones (lectura)

Para comprobar, antes de comparar ritmos, que los lotes tienen los mismos hilos, prioridad y nivel de verificación.

```sql
SELECT "Id", "Name", "WorkerThreads", "TransferMethod", "VerificationLevel", "MaxRetries",
       "OldestFirst", "ModalityPriority", "Status", "VerificationStatus"
FROM "Migrations"
WHERE "Name" IN ('MIGRACION A', 'MIGRACION B')
ORDER BY "Id";
```

---

## 2. Fallos y auditoría

### 2.1 Estudios fallidos por tipo de error (lectura)

Agrupa los `Failed` por la causa: origen que no envió nada, parcial (el destino rechazó algunas imágenes, 0xB000), fallo de proceso del origen (0x0110) u otros.

```sql
SELECT CASE WHEN s."LastError" LIKE '%no procesó ninguna%' THEN '1 · origen no envió nada'
            WHEN s."LastError" LIKE '%0xB000%'             THEN '2 · parcial: el destino rechazó algunas'
            WHEN s."LastError" LIKE '%0x0110%'             THEN '3 · fallo de proceso del origen'
            ELSE left(s."LastError", 80) END AS tipo,
       count(*) AS estudios, sum(s."SourceInstanceCount") AS instancias
FROM "MigrationStudies" s JOIN "Migrations" m ON m."Id" = s."MigrationId"
WHERE m."Name" = 'NOMBRE DE LA MIGRACION' AND s."MigrationStatus" = 'Failed'
GROUP BY 1 ORDER BY 2 DESC;
```

### 2.2 C-MOVE minuto a minuto: correctos, sin envío, sin recursos y parciales (lectura)

Para ver si los fallos se concentran en un momento concreto, por ejemplo si los «0 instancias» coinciden con los «sin recursos» (0xA702) del origen.

```sql
SELECT date_trunc('minute', a."Timestamp") AS minuto,
       count(*) FILTER (WHERE a."Result" = 'OK')                         AS bien,
       count(*) FILTER (WHERE a."TechnicalMessage" LIKE '%no procesó%')  AS cero_instancias,
       count(*) FILTER (WHERE a."TechnicalMessage" LIKE '%0xA702%')      AS sin_recursos,
       count(*) FILTER (WHERE a."TechnicalMessage" LIKE '%0xB000%')      AS parciales
FROM "AuditLogs" a JOIN "Migrations" m ON m."Id" = a."MigrationId"
WHERE m."Name" = 'NOMBRE DE LA MIGRACION' AND a."Action" = 'C-MOVE'
GROUP BY 1 ORDER BY 1;
```

### 2.3 Historial completo de un estudio (lectura)

Todo lo que la auditoría registró de un estudio: intentos, reintentos, errores y verificación, con el tiempo entre ellos.

```sql
SELECT m."Name", a."Timestamp", a."Action", a."Level", a."Result", a."TechnicalMessage"
FROM "AuditLogs" a LEFT JOIN "Migrations" m ON m."Id" = a."MigrationId"
WHERE a."StudyInstanceUid" = 'UID DEL ESTUDIO'
ORDER BY a."Timestamp";
```

Con el final del UID basta si se cambia la condición por `a."StudyInstanceUid" LIKE '%.309254'`.

### 2.4 Avisos y errores de una migración, agrupados (lectura)

Recuento de todo lo que no fue `INFO` / `OK`, por acción y nivel.

```sql
SELECT m."Name", a."Action", a."Level", a."Result", count(*)
FROM "AuditLogs" a JOIN "Migrations" m ON m."Id" = a."MigrationId"
WHERE m."Name" = 'NOMBRE DE LA MIGRACION'
  AND (a."Level" <> 'INFO' OR a."Result" <> 'OK')
GROUP BY 1, 2, 3, 4 ORDER BY 1, 5 DESC;
```

### 2.5 Estudios que se movieron más de una vez (lectura)

Estudios con más de un C-MOVE en la auditoría: reintentos o reenvíos.

```sql
SELECT m."Name", count(*) AS estudios_movidos_mas_de_una_vez
FROM (SELECT "MigrationId", "StudyInstanceUid" FROM "AuditLogs"
      WHERE "Action" = 'C-MOVE' GROUP BY 1, 2 HAVING count(*) > 1) d
JOIN "Migrations" m ON m."Id" = d."MigrationId"
WHERE m."Name" = 'NOMBRE DE LA MIGRACION'
GROUP BY m."Name";
```

### 2.6 Qué imagen falta en el destino (lectura)

Lista las instancias de origen de un estudio (Nivel 2) y marca las que la verificación dio como faltantes en el destino.

```sql
SELECT m."Name", i."SeriesInstanceUid", i."SopInstanceUid",
       position(i."SopInstanceUid" IN coalesce(s."VerifyMissingUids", '')) > 0 AS falta_en_destino
FROM "MigrationStudies" s
JOIN "Migrations" m         ON m."Id" = s."MigrationId"
JOIN "MigrationInstances" i ON i."MigrationStudyId" = s."Id"
WHERE s."StudyInstanceUid" = 'UID DEL ESTUDIO'
ORDER BY m."Name", i."SeriesInstanceUid", i."SopInstanceUid";
```

---

## 3. Descubrimiento

### 3.1 Duración y particiones de un descubrimiento (lectura)

```sql
SELECT j."Name", j."WorkerThreads", j."PacsResultLimit", j."StartedDate", j."FinishedDate",
       round(extract(epoch FROM j."FinishedDate" - j."StartedDate")) AS segundos,
       count(p."Id") AS particiones,
       string_agg(DISTINCT p."Status", ', ') AS estados_particiones
FROM "DiscoveryJobs" j LEFT JOIN "DiscoveryPartitions" p ON p."DiscoveryJobId" = j."Id"
WHERE j."Name" = 'NOMBRE DEL DESCUBRIMIENTO'
GROUP BY j."Id" ORDER BY j."Id";
```

### 3.2 Buscar un estudio en el inventario descubierto (lectura)

Por fecha, hora y modalidad. Devuelve datos del paciente: úsala solo cuando haga falta.

```sql
SELECT "DiscoveryJobId", "StudyInstanceUid", "PatientId", "PatientName", "AccessionNumber"
FROM "DiscoveredStudies"
WHERE "StudyDate" = '20260323' AND "StudyTime" = '131520' AND "ModalitiesInStudy" = 'MR';
```

### 3.3 Forzar el recuento de estudios e instancias capturados (escritura)

Si los contadores de captura de los descubrimientos se quedan mal o la pantalla se queda «calculando». Al ponerlos a NULL, la aplicación los vuelve a contar en el siguiente arranque.

```sql
UPDATE "DiscoveryJobs" SET "CapturedStudies" = NULL, "CapturedInstances" = NULL;
```

---

## 4. Estado y mantenimiento de la base

### 4.1 Versión, tamaño de la base y tablas más grandes (lectura)

```sql
SELECT version();
SELECT pg_size_pretty(pg_database_size(current_database()));
SELECT relname, pg_size_pretty(pg_total_relation_size(relid)) AS tamaño
FROM pg_catalog.pg_statio_user_tables ORDER BY pg_total_relation_size(relid) DESC LIMIT 8;
```

### 4.2 Filas muertas, último VACUUM y último ANALYZE de las tablas grandes (lectura)

Para diagnosticar lentitud tras borrados o cargas masivas (borrar lotes, volver a descubrir, poblar una migración). Muchas `n_dead_tup` o un `last_vacuum` / `last_autovacuum` vacío tras una carga grande indican que falta un VACUUM.

```sql
SELECT relname, n_live_tup, n_dead_tup, last_vacuum, last_autovacuum, last_analyze, last_autoanalyze
FROM pg_stat_user_tables
WHERE relname IN ('DiscoveredInstances', 'DiscoveredStudies', 'MigrationInstances', 'MigrationStudies', 'AuditLogs');
```

### 4.3 VACUUM en curso y su avance (lectura)

```sql
SELECT relid::regclass, phase, heap_blks_scanned, heap_blks_total FROM pg_stat_progress_vacuum;
```

### 4.4 VACUUM manual antes de poblar una migración grande (mantenimiento)

Tras un descubrimiento con millones de instancias, y antes de poblar la migración. Deja las filas nuevas marcadas como visibles y actualiza las estadísticas. Sin él, el poblado tiene que hacer ese trabajo mientras lee y va mucho más lento.

```sql
VACUUM (ANALYZE) "DiscoveredInstances";
```

### 4.5 Índices inválidos tras un REINDEX interrumpido (lectura)

Un `REINDEX CONCURRENTLY` interrumpido deja un índice `…_ccnew` inválido, que hay que borrar a mano con `DROP INDEX CONCURRENTLY`.

```sql
SELECT indexrelid::regclass FROM pg_index WHERE NOT indisvalid;
```

### 4.6 Permiso de mantenimiento al usuario de la aplicación (escritura, PostgreSQL 17 o posterior)

Para que el mantenimiento automático de la aplicación pueda hacer VACUUM y REINDEX cuando el usuario de la aplicación no es dueño de las tablas. Lo ejecuta un superusuario.

```sql
GRANT pg_maintain TO dicom_app_migrator;
```

---

## 5. Operaciones puntuales

### 5.1 Desbloquear el usuario admin tras fallar la contraseña (escritura)

```sql
UPDATE "AppUsers" SET "FailedAttempts" = 0, "LockedUntil" = NULL WHERE "UserName" = 'admin';
```

### 5.2 Login que siempre vuelve a la pantalla de entrada (escritura)

Ocurrió con usuarios con `SecurityStamp` vacío después de una actualización. Les asigna uno nuevo.

```sql
UPDATE "AppUsers" SET "SecurityStamp" = md5(random()::text || "Id"::text) WHERE "SecurityStamp" = '';
```

### 5.3 Neutralizar una copia de producción restaurada en desarrollo (escritura)

Tras restaurar la base de producción en otra máquina: deja en pausa todo lo que estaba en marcha y desactiva las notificaciones, para que la copia no empiece a migrar ni a enviar correos.

```sql
BEGIN;
UPDATE "Migrations"    SET "Status" = 'Paused'             WHERE "Status" = 'Running';
UPDATE "Migrations"    SET "VerificationStatus" = 'Paused' WHERE "VerificationStatus" = 'Running';
UPDATE "Migrations"    SET "PopulateStatus" = 'Failed'     WHERE "PopulateStatus" = 'Running';
UPDATE "Migrations"    SET "MigrationAutoPaused" = false, "VerificationAutoPaused" = false,
                           "PausedByWindow" = false, "PausedByLicense" = false;
UPDATE "DiscoveryJobs" SET "Status" = 'Paused'        WHERE "Status" = 'Running';
UPDATE "DiscoveryJobs" SET "CaptureStatus" = 'Paused' WHERE "CaptureStatus" = 'Running';
UPDATE "NotificationSettings" SET "Enabled" = false;
UPDATE "NotificationOutbox"   SET "Status" = 'Failed' WHERE "Status" = 'Pending';
COMMIT;
```

Para comprobar el resultado:

```sql
SELECT "Id", "Name", "Status", "VerificationStatus" FROM "Migrations" ORDER BY "Id";
SELECT "Status", count(*) FROM "NotificationOutbox" GROUP BY 1;
```
