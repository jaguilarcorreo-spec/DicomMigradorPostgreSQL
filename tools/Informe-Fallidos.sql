-- ════════════════════════════════════════════════════════════════════════════════
-- Estudios fallidos en la migración o en la verificación, sus instancias y el motivo
--
-- Tres consultas de SOLO LECTURA, una por hoja del Excel. No crean nada en la base.
-- Cambia ARRAY[61, 62] por los ids de tus migraciones EN CADA consulta, y ejecútalas de
-- una en una. Uso y límites: Informe-Fallidos.md.
-- El resultado contiene datos de pacientes.
-- ════════════════════════════════════════════════════════════════════════════════


-- ── HOJA 1 · Resumen por migración, fase y motivo ───────────────────────────────
-- Para agrupar, el motivo se recorta y sus UIDs y números se sustituyen por «UID» y «N».
WITH p AS (SELECT ARRAY[61, 62] AS ids)
SELECT m."Name"  AS "Migración",
       CASE s."MigrationStatus" WHEN 'Failed' THEN 'Migración' ELSE 'Verificación' END AS "Fase",
       left(regexp_replace(regexp_replace(regexp_replace(coalesce(s."LastError", '(sin motivo registrado)'),
            ' Instancias rechazadas según el origen:.*$', ''),
            '[0-9]+(\.[0-9]+){4,}', 'UID', 'g'),
            '\m[0-9]+\M', 'N', 'g'), 300) AS "Motivo",
       count(*)                                     AS "Estudios",
       sum(coalesce(s."SourceInstanceCount", 0))    AS "Instancias de esos estudios",
       sum(CASE WHEN s."MigrationStatus" = 'VerifyFailed' THEN s."VerifyMissingCount" END)
                                                    AS "Faltan en destino (nivel 2)"
FROM p
JOIN "MigrationStudies" s ON s."MigrationId" = ANY (p.ids)
                         AND s."MigrationStatus" IN ('Failed', 'VerifyFailed')
JOIN "Migrations" m ON m."Id" = s."MigrationId"
GROUP BY 1, 2, 3
ORDER BY 1, 2, 4 DESC;


-- ── HOJA 2 · Estudios ───────────────────────────────────────────────────────────
WITH p AS (SELECT ARRAY[61, 62] AS ids)
SELECT m."Name"                 AS "Migración",
       CASE s."MigrationStatus" WHEN 'Failed' THEN 'Migración' ELSE 'Verificación' END AS "Fase",
       s."StudyInstanceUid"     AS "StudyInstanceUID",
       s."PatientId"            AS "PatientID",
       s."IssuerOfPatientId"    AS "Emisor del PatientID",
       s."AccessionNumber"      AS "Accession",
       s."StudyDate"            AS "Fecha del estudio",
       s."ModalitiesInStudy"    AS "Modalidades",
       s."SourceSeriesCount"    AS "Series origen",
       s."TargetSeriesCount"    AS "Series destino",
       s."SourceInstanceCount"  AS "Instancias origen",
       s."TargetInstanceCount"  AS "Instancias destino",
       CASE WHEN s."MigrationStatus" = 'VerifyFailed' AND s."VerifiedBy" = 'UidSet' THEN s."VerifyMissingCount" END
                                AS "Faltan en destino (nivel 2)",
       CASE WHEN s."MigrationStatus" = 'VerifyFailed' AND s."VerifiedBy" = 'UidSet' THEN s."VerifyExtraCount" END
                                AS "Sobran en destino (nivel 2)",
       CASE WHEN s."MigrationStatus" = 'VerifyFailed' THEN s."VerifiedBy" END AS "Comprobación",
       s."RetryCount"           AS "Intentos fallidos migración",
       s."VerifyRetryCount"     AS "Intentos fallidos verificación",
       to_char(s."MigrationDate",  'YYYY-MM-DD HH24:MI:SS') AS "Fecha de migración",
       to_char(s."LastUpdateDate", 'YYYY-MM-DD HH24:MI:SS') AS "Último cambio",
       s."LastError"            AS "Motivo"
FROM p
JOIN "MigrationStudies" s ON s."MigrationId" = ANY (p.ids)
                         AND s."MigrationStatus" IN ('Failed', 'VerifyFailed')
JOIN "Migrations" m ON m."Id" = s."MigrationId"
ORDER BY m."Name", 2, s."Id";


-- ── HOJA 3 · Instancias de los estudios fallidos ────────────────────────────────
-- Solo lee las instancias de los estudios fallidos (por índice), no la tabla entera.
-- Un estudio sin UIDs de origen guardados sale en una fila sin SOPInstanceUID, más una por
-- cada instancia rechazada que conste en su motivo.
WITH p AS (SELECT ARRAY[61, 62] AS ids),
f AS MATERIALIZED (
    SELECT s."Id", m."Name", s."MigrationStatus", s."StudyInstanceUid", s."PatientId", s."AccessionNumber",
           s."SourceInstanceCount", s."VerifiedBy", s."VerifyMissingCount", s."LastError",
           -- UIDs que la verificación de nivel 2 dio por faltantes (hasta 500 por estudio)
           CASE WHEN s."MigrationStatus" = 'VerifyFailed' AND s."VerifiedBy" = 'UidSet'
                THEN string_to_array(s."VerifyMissingUids", E'\n') END AS faltan,
           -- UIDs que el destino rechazó, si el origen los indicó (hasta 50 por estudio)
           CASE WHEN s."MigrationStatus" = 'Failed'
                THEN ARRAY(SELECT x[1] FROM regexp_matches(
                         substring(s."LastError" FROM 'Instancias rechazadas según el origen: ([0-9., ]+)'),
                         '[0-9]+(?:\.[0-9]+)+', 'g') AS x) END AS rechazadas,
           -- el destino rechazó esta cantidad y no guardó ninguna
           CASE WHEN s."MigrationStatus" = 'Failed'
                THEN substring(s."LastError" FROM 'rechazó las ([0-9]+) instancia\(s\) y no guardó ninguna')::int END AS rechazo_total
    FROM p
    JOIN "MigrationStudies" s ON s."MigrationId" = ANY (p.ids)
                             AND s."MigrationStatus" IN ('Failed', 'VerifyFailed')
    JOIN "Migrations" m ON m."Id" = s."MigrationId"
),
filas AS (
    SELECT f.*, i."SeriesInstanceUid" AS serie, i."SopInstanceUid" AS sop
    FROM f
    LEFT JOIN LATERAL (SELECT mi."SeriesInstanceUid", mi."SopInstanceUid"
                       FROM "MigrationInstances" mi WHERE mi."MigrationStudyId" = f."Id" OFFSET 0) i ON true
    UNION ALL
    -- rechazadas que no están entre las instancias guardadas del estudio
    SELECT f.*, NULL, r.uid
    FROM f CROSS JOIN LATERAL unnest(f.rechazadas) AS r(uid)
    WHERE NOT EXISTS (SELECT 1 FROM "MigrationInstances" mi
                      WHERE mi."MigrationStudyId" = f."Id" AND mi."SopInstanceUid" = r.uid)
)
SELECT "Name"             AS "Migración",
       CASE "MigrationStatus" WHEN 'Failed' THEN 'Migración' ELSE 'Verificación' END AS "Fase",
       "StudyInstanceUid" AS "StudyInstanceUID",
       "PatientId"        AS "PatientID",
       "AccessionNumber"  AS "Accession",
       serie              AS "SeriesInstanceUID",
       sop                AS "SOPInstanceUID",
       CASE
         WHEN sop IS NULL THEN 'Sin UIDs de origen guardados'
         WHEN sop = ANY (rechazadas) THEN 'Rechazada por el destino'
         WHEN rechazo_total >= "SourceInstanceCount" THEN 'Rechazada por el destino (estudio entero)'
         WHEN sop = ANY (faltan) THEN 'Falta en destino'
         WHEN "MigrationStatus" = 'VerifyFailed' AND "LastError" LIKE 'Estudio no encontrado en destino%'
              THEN 'Falta en destino (estudio entero)'
         WHEN "MigrationStatus" = 'VerifyFailed' AND "VerifiedBy" = 'UidSet'
              AND "VerifyMissingCount" = coalesce(cardinality(faltan), 0) THEN 'Está en destino'
         WHEN "VerifyMissingCount" > cardinality(faltan) THEN 'Sin determinar (lista de faltantes recortada)'
         ELSE 'Sin determinar'
       END                AS "Situación",
       "LastError"        AS "Motivo del estudio"
FROM filas
ORDER BY "Name", 2, "Id", serie, sop;
