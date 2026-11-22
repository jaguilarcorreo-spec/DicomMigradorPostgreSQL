-- ════════════════════════════════════════════════════════════════════════════════
-- Informe de rendimiento de migraciones (lo mismo que la pestaña «Rendimiento»)
--
-- Crea funciones de solo lectura en la base de DICOM Migrator. Cada una devuelve una
-- hoja del Excel para una o varias migraciones (lotes), con una fila por lote o por lote y
-- tramo. No modifican datos ni el esquema de la app (EF no las conoce ni las toca); se
-- pueden volver a crear con este mismo script y borrar con el bloque del final.
--
-- Uso (ids de las migraciones; zona horaria opcional):
--   SELECT * FROM rpt_rendimiento_resumen    (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_tipos      (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_dias       (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_horas      (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_franjas    (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_duraciones (ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_incidencias(ARRAY[61, 62]);
--   SELECT * FROM rpt_rendimiento_pausas     (ARRAY[61, 62]);
--
-- Zona horaria: la de la primera ventana horaria de la migración, como la pestaña; si no
-- tiene ventanas, la del servidor PostgreSQL. Para forzarla: (ARRAY[61], 'Europe/Madrid').
--
-- Jornadas: por defecto, cada jornada es un día natural (00:00-24:00). Con una ventana
-- nocturna (p. ej. 22:00-06:00) pasa la hora de inicio para que cada noche sea una fila:
--   SELECT * FROM rpt_rendimiento_dias(ARRAY[61, 62], NULL, 22);
-- La pestaña la deduce sola (busca el hueco más largo sin actividad); aquí se indica.
--
-- Mismas definiciones que la pestaña:
--   · Tiempo trabajado: periodos con algún estudio en curso; los huecos de menos de 5 min
--     cuentan como trabajo. «Sin auto-pausas» le quita las auto-pausas que caen dentro.
--   · Ritmo: imágenes migradas / tiempo trabajado (incluye las auto-pausas cortas).
--   · Hilos trabajando: suma de lo que duró cada estudio / tiempo trabajado.
--   · Tipo de estudio: modalidad principal (la primera que no sea SR, PR ni KO).
--   · De un estudio reintentado solo se conoce la duración de su último intento.
-- Diferencia: la pestaña agrupa las modalidades minoritarias en «Otras»; aquí sale cada
-- modalidad por separado (en Excel se pueden agrupar).
-- ════════════════════════════════════════════════════════════════════════════════


-- ── Zona horaria de una migración ───────────────────────────────────────────────
-- La ventana guarda un id IANA («Europe/Madrid») o, en algunas, uno de Windows
-- («Romance Standard Time»), que PostgreSQL no entiende: ese se traduce al de Madrid.
CREATE OR REPLACE FUNCTION rpt_rend_zona(p_mig int, p_tz text DEFAULT NULL)
RETURNS text LANGUAGE sql STABLE AS $$
    SELECT coalesce(
        nullif(p_tz, ''),
        (SELECT CASE WHEN EXISTS (SELECT 1 FROM pg_timezone_names z WHERE z.name = w."TimeZoneId") THEN w."TimeZoneId"
                     WHEN w."TimeZoneId" = 'Romance Standard Time' THEN 'Europe/Madrid' END
         FROM "ExecutionWindows" w WHERE w."MigrationId" = p_mig ORDER BY w."Id" LIMIT 1),
        current_setting('TimeZone'))
$$;


-- ── Modalidad principal (misma regla que StudyRepository.PrimaryModalitySql) ────
CREATE OR REPLACE FUNCTION rpt_rend_modalidad(p_modalities text)
RETURNS text LANGUAGE sql IMMUTABLE AS $$
    SELECT coalesce(
        (SELECT btrim(u.m) FROM unnest(string_to_array(upper(translate(coalesce(p_modalities, ''), '/,', chr(92) || chr(92))), chr(92)))
                WITH ORDINALITY AS u(m, o)
          WHERE btrim(u.m) NOT IN ('', 'SR', 'PR', 'KO') ORDER BY u.o LIMIT 1),
        nullif(btrim(split_part(upper(translate(coalesce(p_modalities, ''), '/,', chr(92) || chr(92))), chr(92), 1)), ''),
        '—')
$$;


-- ── Estado «ya migrado» ─────────────────────────────────────────────────────────
CREATE OR REPLACE FUNCTION rpt_rend_migrado(p_status text)
RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
    SELECT p_status IN ('Migrated', 'VerificationPending', 'Verified', 'VerifyFailed', 'VerifyRetryPending')
$$;


-- ── Tramos de trabajo (islas) ───────────────────────────────────────────────────
-- Une los intervalos de los estudios: empieza tramo nuevo si un estudio arranca más de
-- 5 min después del fin más tardío visto. p_verif = true: tramos de verificación.
CREATE OR REPLACE FUNCTION rpt_rend_islas(p_migs int[], p_verif boolean DEFAULT false)
RETURNS TABLE (migration_id int, inicio timestamptz, fin timestamptz)
LANGUAGE sql STABLE AS $$
    SELECT g.m, min(g.s), max(g.e)
    FROM (SELECT o.m, o.s, o.e,
                 sum(CASE WHEN o.prev IS NULL OR o.s > o.prev + interval '5 minutes' THEN 1 ELSE 0 END)
                     OVER (PARTITION BY o.m ORDER BY o.s, o.e) AS grp
          FROM (SELECT x.m, x.s, x.e,
                       max(x.e) OVER (PARTITION BY x.m ORDER BY x.s, x.e ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING) AS prev
                FROM (SELECT s."MigrationId" AS m, s."MigrationStartDate" AS s, s."MigrationDate" AS e
                      FROM "MigrationStudies" s
                      WHERE NOT p_verif AND s."MigrationId" = ANY (p_migs)
                        AND s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"
                        AND rpt_rend_migrado(s."MigrationStatus")
                      UNION ALL
                      SELECT s."MigrationId", s."VerificationStartDate", s."VerificationDate"
                      FROM "MigrationStudies" s
                      WHERE p_verif AND s."MigrationId" = ANY (p_migs)
                        AND s."VerificationStartDate" IS NOT NULL AND s."VerificationDate" >= s."VerificationStartDate") x) o) g
    GROUP BY g.m, g.grp
$$;


-- ── Eventos de la línea de tiempo (como PerformanceEventsSql) ───────────────────
-- Los de la auditoría más los guardados en MigrationPerformance (la purga borra los INFO
-- de más de 90 días). S arranque · C fin · W cierre de ventana · O apertura · L licencia ·
-- PA auto-pausa · PN auto-pausa por origen sin envío · PC por configuración · PM manual.
CREATE OR REPLACE FUNCTION rpt_rend_eventos(p_migs int[])
RETURNS TABLE (migration_id int, evento_id bigint, momento timestamptz, codigo text)
LANGUAGE sql STABLE AS $$
    SELECT DISTINCT ON (u.m, u.i) u.m, u.i, u.t, u.k
    FROM (
        SELECT a."MigrationId" AS m, a."Id" AS i, a."Timestamp" AS t,
               CASE a."Action"
                   WHEN 'START' THEN 'S' WHEN 'COMPLETE' THEN 'C' WHEN 'WINDOW_CLOSE' THEN 'W'
                   WHEN 'WINDOW_OPEN' THEN 'O' WHEN 'LICENSE' THEN 'L'
                   ELSE CASE WHEN coalesce(a."TechnicalMessage", '') LIKE 'Auto-pausa%'
                             THEN CASE WHEN a."TechnicalMessage" LIKE '%no envía imágenes%' THEN 'PN' ELSE 'PA' END
                             WHEN coalesce(a."TechnicalMessage", '') LIKE '%error de configuración%' THEN 'PC'
                             ELSE 'PM' END
               END AS k, 0 AS src
        FROM "AuditLogs" a
        WHERE a."MigrationId" = ANY (p_migs)
          AND a."Action" IN ('START', 'PAUSE', 'WINDOW_CLOSE', 'WINDOW_OPEN', 'LICENSE', 'COMPLETE')
        UNION ALL
        SELECT p."MigrationId", x.i, to_timestamp(x.t / 1000.0), x.k, 1
        FROM "MigrationPerformance" p
        CROSS JOIN LATERAL jsonb_to_recordset(p."Events") AS x(i bigint, t bigint, k text)
        WHERE p."MigrationId" = ANY (p_migs)
    ) u
    ORDER BY u.m, u.i, u.src
$$;


-- ── Pausas ──────────────────────────────────────────────────────────────────────
-- Empiezan con un cierre de ventana, una pausa o la verja de licencia y terminan con el
-- siguiente arranque. Una pausa estando ya en pausa no abre otra. Una pausa final sin
-- reanudar no cuenta (como en la pestaña).
CREATE OR REPLACE FUNCTION rpt_rend_pausas(p_migs int[])
RETURNS TABLE (migration_id int, inicio timestamptz, fin timestamptz, tipo text, sin_envio boolean)
LANGUAGE sql STABLE AS $$
    WITH e AS (
        SELECT ev.migration_id AS m, ev.evento_id AS i, ev.momento AS t, ev.codigo AS k,
               coalesce(sum(CASE WHEN ev.codigo = 'S' THEN 1 ELSE 0 END)
                        OVER (PARTITION BY ev.migration_id ORDER BY ev.momento, ev.evento_id
                              ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS seg
        FROM rpt_rend_eventos(p_migs) ev),
    abre AS (
        SELECT DISTINCT ON (e.m, e.seg) e.m, e.seg, e.t, e.k
        FROM e WHERE e.k IN ('W', 'L', 'PA', 'PN', 'PC', 'PM')
        ORDER BY e.m, e.seg, e.t, e.i),
    cierra AS (SELECT e.m, e.seg, e.t FROM e WHERE e.k = 'S')
    SELECT a.m, a.t, c.t,
           CASE a.k WHEN 'W' THEN 'Ventana horaria' WHEN 'L' THEN 'Licencia'
                    WHEN 'PA' THEN 'Auto-pausa' WHEN 'PN' THEN 'Auto-pausa'
                    WHEN 'PC' THEN 'Configuración' ELSE 'Manual' END,
           a.k = 'PN'
    FROM abre a JOIN cierra c ON c.m = a.m AND c.seg = a.seg
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Resumen»: una fila por migración (tarjetas de arriba de la pestaña + capacidad)
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_resumen(p_migs int[], p_tz text DEFAULT NULL)
RETURNS TABLE (
    "Id" int, "Migración" text, "Zona horaria" text, "Hilos configurados" int,
    "Primer estudio" timestamp, "Último estudio" timestamp,
    "Calendario (h)" numeric, "Tiempo trabajado (h)" numeric,
    "En auto-pausas cortas (h)" numeric, "Trabajado sin auto-pausas (h)" numeric,
    "Estudios del lote" bigint, "Migrados" bigint, "% migrados" numeric, "Fallidos" bigint,
    "Imágenes migradas" bigint, "Imágenes por estudio" numeric,
    "Ritmo (img/s)" numeric, "Ritmo sin auto-pausas (img/s)" numeric, "Estudios/h" numeric,
    "Segundos por estudio" numeric, "Segundos por 1.000 imágenes" numeric,
    "Hilos trabajando (media)" numeric, "Aprovechamiento hilos (%)" numeric,
    "Verificados" bigint, "Verificación fallida" bigint, "Tiempo verificando (h)" numeric, "Verificados/min" numeric,
    "Estudios por jornada de 24 h" numeric, "Imágenes por jornada de 24 h" numeric,
    "Auditoría incompleta" boolean)
LANGUAGE sql STABLE AS $$
    WITH mig AS (
        SELECT g."Id" AS id, g."Name" AS nombre, g."WorkerThreads" AS hilos, rpt_rend_zona(g."Id", p_tz) AS tz
        FROM "Migrations" g WHERE g."Id" = ANY (p_migs)),
    t AS (
        SELECT s."MigrationId" AS m,
               count(*) AS total,
               count(*) FILTER (WHERE rpt_rend_migrado(s."MigrationStatus")) AS migrados,
               count(*) FILTER (WHERE s."MigrationStatus" = 'Failed') AS fallidos,
               count(*) FILTER (WHERE s."MigrationStatus" = 'Verified') AS verificados,
               count(*) FILTER (WHERE s."MigrationStatus" = 'VerifyFailed') AS verif_fallida,
               coalesce(sum(s."SourceInstanceCount") FILTER (WHERE rpt_rend_migrado(s."MigrationStatus")), 0)::bigint AS imagenes,
               coalesce(sum(extract(epoch FROM s."MigrationDate" - s."MigrationStartDate"))
                        FILTER (WHERE d.ok), 0)::float8 AS hilo_s,
               min(s."MigrationStartDate") FILTER (WHERE d.ok) AS primero,
               max(s."MigrationDate") FILTER (WHERE d.ok) AS ultimo
        FROM "MigrationStudies" s
        CROSS JOIN LATERAL (SELECT s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"
                                   AND rpt_rend_migrado(s."MigrationStatus") AS ok) d
        WHERE s."MigrationId" = ANY (p_migs)
        GROUP BY 1),
    isl AS MATERIALIZED (SELECT * FROM rpt_rend_islas(p_migs, false)),
    act AS (SELECT i.migration_id AS m, sum(extract(epoch FROM i.fin - i.inicio))::float8 AS s FROM isl i GROUP BY 1),
    ver AS (SELECT i.migration_id AS m, sum(extract(epoch FROM i.fin - i.inicio))::float8 AS s
            FROM rpt_rend_islas(p_migs, true) i GROUP BY 1),
    pau AS MATERIALIZED (SELECT * FROM rpt_rend_pausas(p_migs)),
    auto_dentro AS (
        SELECT p.migration_id AS m,
               sum(extract(epoch FROM least(p.fin, i.fin) - greatest(p.inicio, i.inicio)))::float8 AS s
        FROM pau p JOIN isl i ON i.migration_id = p.migration_id AND i.inicio < p.fin AND i.fin > p.inicio
        WHERE p.tipo = 'Auto-pausa'
        GROUP BY 1),
    ev1 AS (SELECT e.migration_id AS m, min(e.momento) AS t FROM rpt_rend_eventos(p_migs) e GROUP BY 1),
    x AS (
        SELECT mig.*, t.*, coalesce(act.s, 0) AS act_s, coalesce(ver.s, 0) AS ver_s,
               coalesce(ad.s, 0) AS auto_s, ev1.t AS primer_evento
        FROM mig
        LEFT JOIN t   ON t.m = mig.id
        LEFT JOIN act ON act.m = mig.id
        LEFT JOIN ver ON ver.m = mig.id
        LEFT JOIN auto_dentro ad ON ad.m = mig.id
        LEFT JOIN ev1 ON ev1.m = mig.id)
    SELECT x.id, x.nombre, x.tz, x.hilos,
           (x.primero AT TIME ZONE x.tz), (x.ultimo AT TIME ZONE x.tz),
           round((extract(epoch FROM x.ultimo - x.primero) / 3600)::numeric, 2),
           round((x.act_s / 3600)::numeric, 2),
           round((x.auto_s / 3600)::numeric, 2),
           round((greatest(0, x.act_s - x.auto_s) / 3600)::numeric, 2),
           coalesce(x.total, 0), coalesce(x.migrados, 0),
           round((100.0 * coalesce(x.migrados, 0) / greatest(1, coalesce(x.total, 0)))::numeric, 1),
           coalesce(x.fallidos, 0), coalesce(x.imagenes, 0),
           round((x.imagenes::float8 / greatest(1, x.migrados))::numeric, 1),
           round((x.imagenes / nullif(x.act_s, 0))::numeric, 1),
           round((x.imagenes / nullif(x.act_s - x.auto_s, 0))::numeric, 1),
           round((x.migrados / nullif(x.act_s / 3600, 0))::numeric, 0),
           round((x.act_s / nullif(x.migrados, 0))::numeric, 2),
           round((1000 * x.act_s / nullif(x.imagenes, 0))::numeric, 1),
           round((x.hilo_s / greatest(1, x.act_s))::numeric, 1),
           round((100 * x.hilo_s / greatest(1, x.act_s) / greatest(1, x.hilos))::numeric, 0),
           coalesce(x.verificados, 0), coalesce(x.verif_fallida, 0),
           round((x.ver_s / 3600)::numeric, 2),
           round((x.verificados / nullif(x.ver_s / 60, 0))::numeric, 0),
           round((86400 * x.migrados / nullif(x.act_s, 0))::numeric, 0),
           round((86400 * x.imagenes / nullif(x.act_s, 0))::numeric, 0),
           x.primero IS NOT NULL AND (x.primer_evento IS NULL OR x.primer_evento > x.primero + interval '1 hour')
    FROM x
    ORDER BY x.id
$$;


-- ── Cada hora local de cada migración, sin redondear (base de las hojas por tiempo) ──
-- Estudios e imágenes cuentan en la hora en que terminó cada estudio. Segundos de pausa
-- solo dentro del periodo de la migración (del primer al último estudio).
CREATE OR REPLACE FUNCTION rpt_rend_horas(p_migs int[], p_tz text DEFAULT NULL, p_hora_inicio_jornada int DEFAULT 0)
RETURNS TABLE (migration_id int, nombre text, jornada date, fecha date, hora int,
               estudios bigint, imagenes bigint, trabajado_s float8, auto_s float8, pausa_s float8)
LANGUAGE sql STABLE AS $$
    WITH mig AS (SELECT g."Id" AS id, g."Name" AS nombre, rpt_rend_zona(g."Id", p_tz) AS tz
                 FROM "Migrations" g WHERE g."Id" = ANY (p_migs)),
    isl AS MATERIALIZED (SELECT * FROM rpt_rend_islas(p_migs, false)),
    lim AS (SELECT i.migration_id AS m, min(i.inicio) AS a, max(i.fin) AS b FROM isl i GROUP BY 1),
    -- Reparte un intervalo entre las horas (locales) que toca.
    tramos AS (
        SELECT i.migration_id AS m, 'T' AS clase, i.inicio AS a, i.fin AS b FROM isl i
        UNION ALL
        SELECT p.migration_id, CASE WHEN p.tipo = 'Auto-pausa' THEN 'A' ELSE 'P' END,
               greatest(p.inicio, l.a), least(p.fin, l.b)
        FROM rpt_rend_pausas(p_migs) p JOIN lim l ON l.m = p.migration_id
        WHERE least(p.fin, l.b) > greatest(p.inicio, l.a)),
    seg AS (
        SELECT r.m, h, r.clase, extract(epoch FROM least(r.b, h + interval '1 hour') - greatest(r.a, h))::float8 AS s
        FROM tramos r JOIN mig ON mig.id = r.m
        CROSS JOIN LATERAL generate_series(date_trunc('hour', r.a, mig.tz), r.b, interval '1 hour') AS h),
    tiempo AS (
        SELECT seg.m, seg.h,
               sum(seg.s) FILTER (WHERE seg.clase = 'T') AS t_s,
               sum(seg.s) FILTER (WHERE seg.clase = 'A') AS a_s,
               sum(seg.s) FILTER (WHERE seg.clase = 'P') AS p_s
        FROM seg WHERE seg.s > 0 GROUP BY 1, 2),
    img AS (
        SELECT s."MigrationId" AS m, date_trunc('hour', s."MigrationDate", mig.tz) AS h,
               count(*) AS est, coalesce(sum(s."SourceInstanceCount"), 0)::bigint AS im
        FROM "MigrationStudies" s JOIN mig ON mig.id = s."MigrationId"
        WHERE s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"
          AND rpt_rend_migrado(s."MigrationStatus")
        GROUP BY 1, 2),
    h AS (SELECT m, h FROM tiempo UNION SELECT m, h FROM img)
    SELECT mig.id, mig.nombre,
           ((h.h AT TIME ZONE mig.tz) - make_interval(hours => p_hora_inicio_jornada))::date,
           (h.h AT TIME ZONE mig.tz)::date,
           extract(hour FROM h.h AT TIME ZONE mig.tz)::int,
           coalesce(img.est, 0), coalesce(img.im, 0),
           coalesce(tiempo.t_s, 0), coalesce(tiempo.a_s, 0), coalesce(tiempo.p_s, 0)
    FROM h
    JOIN mig ON mig.id = h.m
    LEFT JOIN tiempo ON tiempo.m = h.m AND tiempo.h = h.h
    LEFT JOIN img    ON img.m = h.m AND img.h = h.h
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Por hora»: cada hora de cada jornada (base de los gráficos de ritmo)
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_horas(p_migs int[], p_tz text DEFAULT NULL, p_hora_inicio_jornada int DEFAULT 0)
RETURNS TABLE (
    "Id" int, "Migración" text, "Jornada" date, "Fecha" date, "Hora" int,
    "Estudios" bigint, "Imágenes" bigint,
    "Trabajado (min)" numeric, "Auto-pausa (min)" numeric, "Pausa (min)" numeric, "Ritmo (img/s)" numeric)
LANGUAGE sql STABLE AS $$
    SELECT r.migration_id, r.nombre, r.jornada, r.fecha, r.hora, r.estudios, r.imagenes,
           round((r.trabajado_s / 60)::numeric, 1), round((r.auto_s / 60)::numeric, 1), round((r.pausa_s / 60)::numeric, 1),
           round((r.imagenes / nullif(r.trabajado_s, 0))::numeric, 1)
    FROM rpt_rend_horas(p_migs, p_tz, p_hora_inicio_jornada) r
    ORDER BY r.migration_id, r.fecha, r.hora
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Por jornada»: «Ritmo de cada jornada / noche»
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_dias(p_migs int[], p_tz text DEFAULT NULL, p_hora_inicio_jornada int DEFAULT 0)
RETURNS TABLE (
    "Id" int, "Migración" text, "Jornada" date, "Día" text,
    "Estudios" bigint, "Imágenes" bigint,
    "Trabajado (h)" numeric, "Auto-pausa (h)" numeric, "Pausa (h)" numeric,
    "Ritmo (img/s)" numeric, "Estudios/h" numeric)
LANGUAGE sql STABLE AS $$
    SELECT r.migration_id, r.nombre, r.jornada,
           (ARRAY['dom', 'lun', 'mar', 'mié', 'jue', 'vie', 'sáb'])[extract(dow FROM r.jornada)::int + 1],
           sum(r.estudios)::bigint, sum(r.imagenes)::bigint,
           round((sum(r.trabajado_s) / 3600)::numeric, 2), round((sum(r.auto_s) / 3600)::numeric, 2),
           round((sum(r.pausa_s) / 3600)::numeric, 2),
           round((sum(r.imagenes) / nullif(sum(r.trabajado_s), 0))::numeric, 1),
           round((sum(r.estudios) / nullif(sum(r.trabajado_s) / 3600, 0))::numeric, 0)
    FROM rpt_rend_horas(p_migs, p_tz, p_hora_inicio_jornada) r
    GROUP BY r.migration_id, r.nombre, r.jornada
    ORDER BY r.migration_id, r.jornada
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Franja horaria»: «Fuerza por franja horaria» (media de las jornadas en cada hora,
-- contando solo el tiempo trabajado)
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_franjas(p_migs int[], p_tz text DEFAULT NULL)
RETURNS TABLE (
    "Id" int, "Migración" text, "Hora" text, "Jornadas con trabajo" bigint,
    "Estudios" bigint, "Imágenes" bigint, "Trabajado (h)" numeric,
    "Ritmo (img/s)" numeric, "Estudios/h" numeric)
LANGUAGE sql STABLE AS $$
    SELECT r.migration_id, r.nombre,
           lpad(r.hora::text, 2, '0') || ':00–' || lpad(((r.hora + 1) % 24)::text, 2, '0') || ':00',
           count(*) FILTER (WHERE r.trabajado_s > 0),
           sum(r.estudios)::bigint, sum(r.imagenes)::bigint,
           round((sum(r.trabajado_s) / 3600)::numeric, 2),
           round((sum(r.imagenes) / nullif(sum(r.trabajado_s), 0))::numeric, 1),
           round((sum(r.estudios) / nullif(sum(r.trabajado_s) / 3600, 0))::numeric, 0)
    FROM rpt_rend_horas(p_migs, p_tz) r
    GROUP BY r.migration_id, r.nombre, r.hora
    ORDER BY r.migration_id, r.hora
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Duración»: «Duración de cada estudio» (de principio a fin de su C-MOVE)
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_duraciones(p_migs int[])
RETURNS TABLE ("Id" int, "Migración" text, "Orden" int, "Duración" text, "Estudios" bigint, "% de migrados" numeric)
LANGUAGE sql STABLE AS $$
    WITH b(orden, etiqueta, desde, hasta) AS (VALUES
        (1, '< 2 s', 0, 2), (2, '2–5 s', 2, 5), (3, '5–15 s', 5, 15), (4, '15–60 s', 15, 60),
        (5, '1–5 min', 60, 300), (6, '5–15 min', 300, 900), (7, '> 15 min', 900, NULL)),
    -- Una sola pasada: cada estudio migrado, con su tramo de duración (NULL si no tiene fechas).
    d AS (
        SELECT x.m, count(*) AS migrados_total,
               count(*) FILTER (WHERE x.seg < 2) AS b1, count(*) FILTER (WHERE x.seg >= 2 AND x.seg < 5) AS b2,
               count(*) FILTER (WHERE x.seg >= 5 AND x.seg < 15) AS b3, count(*) FILTER (WHERE x.seg >= 15 AND x.seg < 60) AS b4,
               count(*) FILTER (WHERE x.seg >= 60 AND x.seg < 300) AS b5, count(*) FILTER (WHERE x.seg >= 300 AND x.seg < 900) AS b6,
               count(*) FILTER (WHERE x.seg >= 900) AS b7
        FROM (SELECT s."MigrationId" AS m,
                     CASE WHEN s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"
                          THEN extract(epoch FROM s."MigrationDate" - s."MigrationStartDate") END AS seg
              FROM "MigrationStudies" s
              WHERE s."MigrationId" = ANY (p_migs) AND rpt_rend_migrado(s."MigrationStatus")) x
        GROUP BY x.m)
    SELECT g."Id", g."Name", b.orden, b.etiqueta, coalesce(n.v, 0),
           round((100.0 * coalesce(n.v, 0) / greatest(1, coalesce(d.migrados_total, 0)))::numeric, 1)
    FROM "Migrations" g
    CROSS JOIN b
    LEFT JOIN d ON d.m = g."Id"
    LEFT JOIN LATERAL (SELECT (ARRAY[d.b1, d.b2, d.b3, d.b4, d.b5, d.b6, d.b7])[b.orden] AS v) n ON true
    WHERE g."Id" = ANY (p_migs)
    ORDER BY g."Id", b.orden
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Por tipo»: «Por tipo de estudio» (modalidad principal)
-- «Lote»: todos los estudios de la migración (lo que en la pestaña sale de la composición).
-- «Parte del tiempo»: el tiempo trabajado repartido según lo que consumió cada tipo.
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_tipos(p_migs int[])
RETURNS TABLE (
    "Id" int, "Migración" text, "Tipo" text,
    "Estudios migrados" bigint, "Estudios del lote" bigint,
    "Imágenes migradas" bigint, "Imágenes del lote" bigint, "Imágenes por estudio" numeric,
    "Media (s)" numeric, "Mediana (s)" numeric, "P95 (s)" numeric,
    "Parte del tiempo (%)" numeric, "Parte del tiempo (h)" numeric)
LANGUAGE sql STABLE AS $$
    WITH base AS (
        SELECT s."MigrationId" AS m, rpt_rend_modalidad(s."ModalitiesInStudy") AS tipo,
               coalesce(s."SourceInstanceCount", 0) AS inst,
               CASE WHEN s."MigrationStartDate" IS NOT NULL AND s."MigrationDate" >= s."MigrationStartDate"
                         AND rpt_rend_migrado(s."MigrationStatus")
                    THEN extract(epoch FROM s."MigrationDate" - s."MigrationStartDate")::float8 END AS seg
        FROM "MigrationStudies" s WHERE s."MigrationId" = ANY (p_migs)),
    g AS (
        SELECT base.m, base.tipo,
               count(base.seg) AS est, count(*) AS est_lote,
               coalesce(sum(base.inst) FILTER (WHERE base.seg IS NOT NULL), 0)::bigint AS im,
               sum(base.inst)::bigint AS im_lote,
               avg(base.seg) AS media,
               percentile_cont(0.5) WITHIN GROUP (ORDER BY base.seg) AS mediana,
               percentile_cont(0.95) WITHIN GROUP (ORDER BY base.seg) AS p95,
               coalesce(sum(base.seg), 0) AS hilo_s
        FROM base GROUP BY 1, 2),
    act AS (SELECT i.migration_id AS m, sum(extract(epoch FROM i.fin - i.inicio))::float8 AS s
            FROM rpt_rend_islas(p_migs, false) i GROUP BY 1),
    x AS (SELECT g.*, g.hilo_s / nullif(sum(g.hilo_s) OVER (PARTITION BY g.m), 0) AS parte, coalesce(act.s, 0) AS act_s
          FROM g LEFT JOIN act ON act.m = g.m)
    SELECT x.m, mig."Name", x.tipo, x.est, x.est_lote, x.im, x.im_lote,
           round((x.im::float8 / nullif(x.est, 0))::numeric, 1),
           round(x.media::numeric, 1), round(x.mediana::numeric, 1), round(x.p95::numeric, 1),
           round((100 * coalesce(x.parte, 0))::numeric, 1),
           round((coalesce(x.parte, 0) * x.act_s / 3600)::numeric, 2)
    FROM x JOIN "Migrations" mig ON mig."Id" = x.m
    ORDER BY x.m, x.est DESC, x.est_lote DESC
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Incidencias»: el recuadro «Incidencias» de la pestaña
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_incidencias(p_migs int[])
RETURNS TABLE ("Id" int, "Migración" text, "Orden" int, "Incidencia" text, "Número" bigint, "Duración (h)" numeric, "Detalle" text)
LANGUAGE sql STABLE AS $$
    WITH mig AS (SELECT g."Id" AS id, g."Name" AS nombre FROM "Migrations" g WHERE g."Id" = ANY (p_migs)),
    p AS (SELECT pp.migration_id AS m, pp.tipo, count(*) AS n, count(*) FILTER (WHERE pp.sin_envio) AS n_sin_envio,
                 sum(extract(epoch FROM pp.fin - pp.inicio)) / 3600 AS h
          FROM rpt_rend_pausas(p_migs) pp GROUP BY 1, 2),
    a AS (SELECT au."MigrationId" AS m,
                 count(*) FILTER (WHERE au."Action" = 'C-MOVE' AND au."Level" = 'WARN' AND au."TechnicalMessage" LIKE 'Fallo intento%') AS reintentados,
                 count(*) FILTER (WHERE au."Action" = 'C-MOVE' AND au."TechnicalMessage" LIKE 'Origen sin envío%') AS sin_envio
          FROM "AuditLogs" au WHERE au."MigrationId" = ANY (p_migs) GROUP BY 1),
    s AS (SELECT st."MigrationId" AS m,
                 count(*) FILTER (WHERE st."MigrationStatus" = 'Failed') AS fallidos,
                 count(*) FILTER (WHERE st."MigrationStatus" = 'Failed' AND (st."LastError" LIKE '%0xB000%' OR st."LastError" LIKE '%rechazó%instancia%')) AS parciales,
                 count(*) FILTER (WHERE st."MigrationStatus" = 'Failed' AND st."LastError" LIKE '%no procesó ninguna%') AS no_envio,
                 count(*) FILTER (WHERE st."MigrationStatus" = 'VerifyFailed') AS verif_fallida
          FROM "MigrationStudies" st WHERE st."MigrationId" = ANY (p_migs) GROUP BY 1)
    SELECT mig.id, mig.nombre, r.orden, r.incidencia, coalesce(r.n, 0), round(coalesce(r.h, 0)::numeric, 2), r.detalle
    FROM mig
    LEFT JOIN a ON a.m = mig.id
    LEFT JOIN s ON s.m = mig.id
    CROSS JOIN LATERAL (VALUES
        (1, 'Pausas por ventana horaria',
            (SELECT p.n FROM p WHERE p.m = mig.id AND p.tipo = 'Ventana horaria'),
            (SELECT p.h FROM p WHERE p.m = mig.id AND p.tipo = 'Ventana horaria'),
            'se reanudan solas'),
        (2, 'Auto-pausas',
            (SELECT p.n FROM p WHERE p.m = mig.id AND p.tipo = 'Auto-pausa'),
            (SELECT p.h FROM p WHERE p.m = mig.id AND p.tipo = 'Auto-pausa'),
            coalesce((SELECT p.n_sin_envio FROM p WHERE p.m = mig.id AND p.tipo = 'Auto-pausa'), 0) || ' por origen sin envío · '
                || coalesce(a.sin_envio, 0) || ' C-MOVE devueltos sin gastar intento'),
        (3, 'Pausas manuales',
            (SELECT p.n FROM p WHERE p.m = mig.id AND p.tipo = 'Manual'),
            (SELECT p.h FROM p WHERE p.m = mig.id AND p.tipo = 'Manual'),
            coalesce((SELECT p.n FROM p WHERE p.m = mig.id AND p.tipo = 'Configuración'), 0) || ' por configuración · '
                || coalesce((SELECT p.n FROM p WHERE p.m = mig.id AND p.tipo = 'Licencia'), 0) || ' por licencia'),
        (4, 'C-MOVE reintentados', a.reintentados, NULL::numeric, 'fallaron y volvieron a la cola gastando un intento'),
        (5, 'Fallidos al terminar', s.fallidos, NULL::numeric,
            coalesce(s.parciales, 0) || ' parciales (el destino rechazó imágenes) · ' || coalesce(s.no_envio, 0) || ' sin envío · '
                || (coalesce(s.fallidos, 0) - coalesce(s.parciales, 0) - coalesce(s.no_envio, 0)) || ' otros'),
        (6, 'Verificación fallida', s.verif_fallida, NULL::numeric, 'ver la pestaña Estudios')
    ) AS r(orden, incidencia, n, h, detalle)
    ORDER BY mig.id, r.orden
$$;


-- ════════════════════════════════════════════════════════════════════════════════
-- HOJA «Pausas»: cada pausa con su inicio y fin en hora local
-- ════════════════════════════════════════════════════════════════════════════════
CREATE OR REPLACE FUNCTION rpt_rendimiento_pausas(p_migs int[], p_tz text DEFAULT NULL)
RETURNS TABLE ("Id" int, "Migración" text, "Tipo" text, "Origen sin envío" boolean,
               "Inicio" timestamp, "Fin" timestamp, "Duración (min)" numeric)
LANGUAGE sql STABLE AS $$
    SELECT g."Id", g."Name", p.tipo, p.sin_envio,
           p.inicio AT TIME ZONE rpt_rend_zona(g."Id", p_tz), p.fin AT TIME ZONE rpt_rend_zona(g."Id", p_tz),
           round((extract(epoch FROM p.fin - p.inicio) / 60)::numeric, 1)
    FROM rpt_rend_pausas(p_migs) p JOIN "Migrations" g ON g."Id" = p.migration_id
    ORDER BY g."Id", p.inicio
$$;


-- ── Para quitarlo todo ──────────────────────────────────────────────────────────
-- DROP FUNCTION IF EXISTS rpt_rendimiento_pausas(int[], text), rpt_rendimiento_incidencias(int[]),
--     rpt_rendimiento_tipos(int[]), rpt_rendimiento_duraciones(int[]), rpt_rendimiento_franjas(int[], text),
--     rpt_rendimiento_dias(int[], text, int), rpt_rendimiento_horas(int[], text, int),
--     rpt_rendimiento_resumen(int[], text), rpt_rend_horas(int[], text, int), rpt_rend_pausas(int[]), rpt_rend_eventos(int[]),
--     rpt_rend_islas(int[], boolean), rpt_rend_migrado(text), rpt_rend_modalidad(text), rpt_rend_zona(int, text);
