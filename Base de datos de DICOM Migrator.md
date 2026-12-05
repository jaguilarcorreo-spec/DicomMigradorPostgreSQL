MOVE · DICOM Migrator 1.9.9 · PostgreSQL 16+ · EF Core 10

# Base de datos de DICOM Migrator

Esquema físico, índices, ciclo de vida de los estados y flujo de datos entre tablas. El esquema sale del snapshot de migraciones EF (28 migraciones, la última `FiltroInventario`) y lo he contrastado con la base local. Los estados y flujos salen del código de los servicios y repositorios.

**18** tablas **11** claves foráneas **9** relaciones sin clave foránea **22** índices · 6 únicos · 3 parciales **5** tablas de una sola fila

[1 · Esquema físico](#er) [2 · Índices](#indices) [3 · Estados](#estados) [4 · Flujo de datos](#flujo)

## 1 · Esquema físico

AppDbContextModelSnapshot

Las 18 tablas con todas sus columnas y tipos de PostgreSQL, en tres bloques. Las tablas de otro bloque aparecen reducidas a las columnas que intervienen en la relación.

── clave foránea real, con su acción al borrar ┄┄ relación solo en el código, sin clave foránea PK · FK · UK clave primaria, foránea, o parte de un índice único null admite nulos

### Nodos, seguridad y configuración

Tablas sin relaciones entre sí. `LocalConfigurations`, `LicenseStates` y `NotificationSettings` tienen una sola fila; `LicenseStates` y `NotificationSettings` usan un Id fijo, sin secuencia.

```mermaid
erDiagram
DicomNodes {
  int Id PK
  varchar(100) Alias
  int AssociationTimeoutSeconds
  text AuthType
  text AuthUsername "null"
  timestamptz CreatedAt
  text Description
  text EncryptedSecret "null · EN CLARO"
  bool HasDicomWeb
  int HttpTimeoutSeconds
  bool IsActive
  varchar(16) LocalAet
  int MaxConcurrentAssociations
  text NodeType
  int OperationTimeoutSeconds
  text QidoBaseUrl "null"
  varchar(16) RemoteAet
  text RemoteHost
  int RemotePort
  text StowBaseUrl "null"
  timestamptz UpdatedAt
  bool UseTls
  bool ValidateTls
  text WadoBaseUrl "null"
  text WebBaseUrl "null"
  text WebQidoPath "null"
  text WebStowPath "null"
  text WebWadoPath "null"
}
LocalConfigurations {
  int Id PK
  text Description
  varchar(16) LocalAet
  text LocalHostname
  int LocalPort
  int MaxConcurrentMigrations
  timestamptz UpdatedAt
}
AppUsers {
  int Id PK
  timestamptz CreatedDate
  varchar(120) DisplayName "null"
  int FailedAttempts
  bool IsActive
  timestamptz LastLoginDate "null"
  timestamptz LockedUntil "null"
  bool MustChangePassword
  varchar(256) PasswordHash
  varchar(20) Role
  varchar(64) SecurityStamp
  varchar(64) UserName UK
}
LicenseStates {
  int Id PK
  bigint ActivatedSerial
  timestamptz ActivatedUtc "null"
  timestamptz ExpiresUtc "null"
  bigint HighestSerial
  timestamptz LastSeenUtc
  varchar(64) LicId "null"
  text Token "null"
  timestamptz UpdatedUtc
}
NotificationSettings {
  int Id PK
  text BaseUrl "null"
  bool Enabled
  text FromAddress "null"
  bool NotifyAutoPaused
  bool NotifyCaptureFinished
  bool NotifyDiscoveryCompleted
  bool NotifyDiscoveryFailed
  bool NotifyMigrationCompleted
  bool NotifyMigrationFailed
  bool NotifyPopulateFinished
  bool NotifyVerificationCompleted
  bool NotifyVerificationFailed
  text Recipients "null"
  text SmtpHost "null"
  text SmtpPassword "null · EN CLARO"
  int SmtpPort
  bool SmtpUseStartTls
  text SmtpUser "null"
  timestamptz UpdatedUtc
}
NotificationOutbox {
  bigint Id PK
  int Attempts
  text BodyHtml
  timestamptz CreatedUtc
  varchar(40) EventKind
  timestamptz LastAttemptUtc "null"
  text LastError "null"
  text Recipients
  timestamptz SentUtc "null"
  varchar(20) Status
  text Subject
}
```

### Inventario (descubrimiento)

Un job recorre el PACS por particiones (día; si la respuesta llega truncada, franjas horarias cada vez más cortas y, en último caso, modalidad) y guarda cada estudio una vez por job. La captura de nivel 2 añade los SOPInstanceUID de cada estudio.

```mermaid
erDiagram
DicomNodes {
  int Id PK
  varchar(100) Alias
}
DiscoveryJobs {
  int Id PK
  int SourcePacsId FK
  int CapturedInstances "null"
  int CapturedStudies "null"
  timestamptz CaptureFinishedDate "null"
  timestamptz CaptureStartedDate "null"
  text CaptureStatus
  text CreatedBy "null"
  timestamptz CreatedDate
  text Description "null"
  varchar(20) DiscoveryType
  date EndDate "null"
  timestamptz FinishedDate "null"
  text Modalities "null"
  varchar(200) Name
  int PacsResultLimit
  varchar(10) QueryMethod
  date StartDate "null"
  timestamptz StartedDate "null"
  varchar(20) Status
  int WorkerThreads
}
DiscoveryPartitions {
  int Id PK
  int DiscoveryJobId FK
  int AttemptCount
  float8 DurationMs "null"
  date EndDate "null"
  timestamptz FinishedAt "null"
  text LastError "null"
  timestamptz LockDate "null"
  text LockedByWorker "null"
  varchar(16) Modality "null"
  varchar(20) PartitionType
  date StartDate "null"
  timestamptz StartedAt "null"
  varchar(20) Status
  int StudiesFound
  int StudiesInserted
  int StudiesUpdated
  text StudyTimeFrom "null"
  text StudyTimeTo "null"
}
DiscoveryRequests {
  bigint Id PK
  int DiscoveryJobId "ref. sin FK"
  int PartitionId "null · ref. sin FK"
  int SourcePacsId "ref. sin FK"
  int Attempt
  float8 DurationMs
  text Error "null"
  text Filters "null"
  varchar(10) QueryType
  timestamptz RequestDate
  varchar(10) Result
  int StudiesReturned
}
DiscoveredStudies {
  bigint Id PK
  int DiscoveryJobId UK "null · ref. sin FK"
  int PartitionId "null · ref. sin FK"
  int SourcePacsId "ref. sin FK"
  text AccessionNumber "null"
  timestamptz DiscoveryDate
  text InstitutionName "null"
  text IssuerOfPatientId "null"
  timestamptz LastUpdatedDate "null"
  text ModalitiesInStudy "null"
  int NumberOfStudyRelatedInstances "null"
  int NumberOfStudyRelatedSeries "null"
  text PatientBirthDate "null"
  text PatientId "null"
  text PatientName "null"
  text PatientSex "null"
  text RetrieveAETitle "null"
  text StudyDate "null"
  text StudyDescription "null"
  varchar(64) StudyInstanceUid UK
  text StudyTime "null"
}
DiscoveredInstances {
  bigint Id PK
  bigint DiscoveredStudyId FK, UK
  varchar(64) SeriesInstanceUid
  varchar(64) SopInstanceUid UK
}
DicomNodes ||--o{ DiscoveryJobs : "SourcePacsId · RESTRICT"
DiscoveryJobs ||--o{ DiscoveryPartitions : "CASCADE"
DiscoveredStudies ||--o{ DiscoveredInstances : "CASCADE"
DiscoveryJobs |o..o{ DiscoveredStudies : "DiscoveryJobId · sin FK"
DiscoveryPartitions |o..o{ DiscoveredStudies : "PartitionId · sin FK"
DicomNodes ||..o{ DiscoveredStudies : "SourcePacsId · sin FK"
DiscoveryJobs ||..o{ DiscoveryRequests : "DiscoveryJobId · sin FK"
DiscoveryPartitions |o..o{ DiscoveryRequests : "PartitionId · sin FK"
```

`DiscoveryJobs.CapturedStudies` y `CapturedInstances` son los estudios del inventario del job con UIDs capturados y el número de UIDs. Los usan la lista de Discovery y la ficha del job, que antes los contaban recorriendo `DiscoveredInstances` (con decenas de millones de filas, de decenas de segundos a minutos cada vez):

- **Al enumerar un estudio**, el borrado y la reinserción de sus UIDs y el ajuste de los dos contadores van en la misma transacción, así que no se desvían.
- **Al terminar la enumeración** se recalculan desde las instancias como cuadre (un recorrido de las instancias del job).
- **Al limpiar el job** se ponen a 0; al borrarlo desaparecen con él.
- **NULL** significa «sin calcular»: los jobs anteriores a estas columnas. El mantenimiento los calcula en segundo plano unos 30 s después de arrancar el servicio; mientras, la ficha cuenta como antes y la lista muestra «calculando…» y se recarga sola cada 10 s hasta tenerlos.

Las series y los UIDs por partición de la ficha se cuentan solo para la página de particiones que se ve (100), no para todo el job.

### Migración

Una migración copia estudios del inventario (o los importa directamente) y guarda en `MigrationInstances` los UID de origen para la verificación de nivel 2. `MigrationComposition` guarda la composición del lote para la pestaña Gráficas, y `MigrationPerformance` la línea de tiempo de la ejecución para la pestaña Rendimiento.

```mermaid
erDiagram
DicomNodes {
  int Id PK
  varchar(100) Alias
}
DiscoveryJobs {
  int Id PK
  varchar(200) Name
}
DiscoveredStudies {
  bigint Id PK
  int DiscoveryJobId UK "null · ref. sin FK"
  varchar(64) StudyInstanceUid UK
}
Migrations {
  int Id PK
  int DestNodeId FK
  int OriginNodeId FK
  int PopulateSourceJobId "null · ref. sin FK"
  timestamptz CreatedAt
  text CreatedBy
  text Description
  varchar(20) DiscoveryMethod
  timestamptz FinishedAt "null"
  text InventoryDateFrom "null"
  text InventoryDateTo "null"
  text InventoryFilter "null · JSON"
  int MaxRetries
  bool MigrationAutoPaused
  text ModalityPriority
  varchar(200) Name
  bool OldestFirst
  bool PausedByLicense
  bool PausedByWindow
  int PopulateDone
  text PopulateError "null"
  text PopulateStatus
  int PopulateTotal
  int RetryDelaySeconds
  date StartFromDate "null"
  timestamptz StartedAt "null"
  varchar(20) Status
  varchar(30) TransferMethod
  timestamptz UpdatedAt
  bool VerificationAutoPaused
  int VerificationLevel
  text VerificationStatus
  int WorkerThreads
}
ExecutionWindows {
  int Id PK
  int MigrationId FK
  bool AllDay
  text EnabledDays
  time EndTime
  varchar(20) Kind
  time StartTime
  varchar(50) TimeZoneId
}
MigrationStudies {
  bigint Id PK
  int MigrationId FK, UK
  text AccessionNumber "null"
  timestamptz DiscoveryDate
  text IssuerOfPatientId "null"
  text LastError "null"
  timestamptz LastUpdateDate
  timestamptz LockDate "null"
  text LockedByWorker "null"
  timestamptz MigrationDate "null"
  timestamptz MigrationStartDate "null"
  varchar(30) MigrationStatus
  text ModalitiesInStudy "null"
  smallint ModalityRank
  text PatientId "null"
  int RetryCount
  int SourceInstanceCount "null"
  int SourceSeriesCount "null"
  text StudyDate "null"
  varchar(64) StudyInstanceUid UK
  int TargetInstanceCount "null"
  int TargetSeriesCount "null"
  timestamptz VerificationDate "null"
  timestamptz VerificationStartDate "null"
  text VerifiedBy "null"
  int VerifyExtraCount
  timestamptz VerifyLockDate "null"
  text VerifyLockedByWorker "null"
  int VerifyMissingCount
  text VerifyMissingUids "null"
  int VerifyRetryCount
}
MigrationInstances {
  bigint Id PK
  bigint MigrationStudyId FK, UK
  varchar(64) SeriesInstanceUid
  varchar(64) SopInstanceUid UK
}
MigrationComposition {
  bigint Id PK
  int MigrationId FK, UK
  varchar(6) Month UK
  varchar(16) Modality UK
  int Studies
  bigint Images
  timestamptz ComputedAt
}
MigrationPerformance {
  int MigrationId PK, FK
  jsonb Events
  timestamptz UpdatedAt
}
AuditLogs {
  bigint Id PK
  int MigrationId FK
  varchar(40) Action
  varchar(10) Level
  varchar(10) Result
  text StudyInstanceUid "null"
  text TechnicalMessage "null"
  timestamptz Timestamp
  text UserOrProcess "null"
}
DicomNodes ||--o{ Migrations : "OriginNodeId · RESTRICT"
DicomNodes ||--o{ Migrations : "DestNodeId · RESTRICT"
Migrations ||--o{ ExecutionWindows : "CASCADE"
Migrations ||--o{ MigrationStudies : "CASCADE"
Migrations ||--o{ AuditLogs : "CASCADE"
MigrationStudies ||--o{ MigrationInstances : "CASCADE"
Migrations ||--o{ MigrationComposition : "CASCADE"
Migrations ||--o| MigrationPerformance : "CASCADE"
DiscoveryJobs |o..o{ Migrations : "PopulateSourceJobId · sin FK"
DiscoveredStudies |o..o{ MigrationStudies : "copia por StudyInstanceUid"
```

`MigrationComposition` tiene una fila por mes de la fecha del estudio (`Month`, `YYYYMM`; vacío si falta o no es válida) y modalidad principal (la primera de `ModalitiesInStudy` que no sea SR, PR ni KO), con el número de estudios y la suma de `SourceInstanceCount`. Se recalcula entera, en una sola consulta, al terminar de añadir estudios al lote (poblado desde inventario o alta directa) y se borra al vaciarlo. No cambia con el avance de la migración. Son pocas filas (modalidades × meses) sea cual sea el número de estudios.

La pestaña Rendimiento se calcula al abrirla con consultas de lectura sobre `MigrationStudies` (inicio y fin de cada C-MOVE y de cada verificación, imágenes, modalidad principal) y sobre la línea de tiempo de la migración: arranques, pausas, cierres y aperturas de ventana, verja de licencia y fin. Esa línea de tiempo sale de `AuditLogs`, pero el mantenimiento diario purga la auditoría INFO de más de 90 días; por eso se copia a `MigrationPerformance`, una fila por migración con un JSONB compacto: `[{"i": Id de auditoría, "t": milisegundos Unix UTC, "k": código}, …]`. El código ya clasifica el evento (`S` arranque, `C` fin, `W` cierre de ventana, `O` apertura, `L` licencia, `PA` auto-pausa, `PN` auto-pausa por origen sin envío, `PC` pausa por error de configuración, `PM` pausa manual), así que no se guarda el mensaje: unos 45 bytes por evento, del orden de 2 MB en el peor caso de un lote de un millón de estudios con auto-pausas todas las noches.

Se escribe en dos momentos, siempre acumulando y sin repetir eventos (por el Id de auditoría): al terminar la migración (tras volcar el búfer de auditoría) y en el mantenimiento diario, justo antes de purgar, para las migraciones que van a perder eventos; así también quedan cubiertas las que duran más de 90 días o no llegan a terminar. Si ese guardado falla, la purga no se ejecuta. La pestaña lee la unión de lo guardado y lo que siga en `AuditLogs`. Los recuentos de reintentos y de C-MOVE «sin envío» son WARN y no se purgan.

`StudyDate` se guarda como texto DICOM `YYYYMMDD`, no como fecha: el orden y los filtros por fecha dependen de que el PACS siempre devuelva ese formato exacto (lo advierte el propio código de `AcquireNextPendingAsync`).

`ModalityRank` es la posición de la modalidad principal del estudio en la lista de prioridad de la migración (999 si no está o si la migración no tiene prioridad). La modalidad principal es la primera de `ModalitiesInStudy` que no sea SR, PR ni KO (un estudio «SR\US» cuenta como US); es la misma que agrupa la pestaña Gráficas. Se recalcula al iniciar o reanudar la migración, solo en las filas `Pending` o `RetryPending` cuyo valor cambia, y es la primera columna del orden de la cola.

## 2 · Índices

22 índices

Además de las claves primarias. Los marcados como *convención* no están en `AppDbContext`: EF los crea solo para cada clave foránea.

| Tabla | Índice | Columnas | Tipo | Para qué sirve |
| --- | --- | --- | --- | --- |
| MigrationStudies | IX_MigrationStudies_MigrationId_StudyInstanceUid | MigrationId, StudyInstanceUid | único | Un estudio no puede estar dos veces en la misma migración. |
| MigrationStudies | IX_MigrationStudies_MigrationId_MigrationStatus | MigrationId, MigrationStatus | normal | Recuentos por estado del panel y comprobaciones de trabajo pendiente. |
| MigrationStudies | IX_MigStudies_queue_newest | MigrationId, ModalityRank, RetryCount, StudyDate DESC, Id | parcial | Solo filas `Pending`. Cola de migración con los estudios más recientes primero: el worker toma el primero libre recorriendo el índice en orden, sin ordenar los pendientes. |
| MigrationStudies | IX_MigStudies_queue_oldest | MigrationId, ModalityRank, RetryCount, StudyDate, Id | parcial | Igual, para las migraciones con «más antiguos primero». |
| MigrationStudies | IX_MigStudies_verify_queue | MigrationId, Id | parcial | Solo filas `Migrated`: cola de verificación. |
| MigrationStudies | IX_MigStudies_Mig_DiscDate | MigrationId, DiscoveryDate, Id | normal | Orden de la lista de estudios y de la exportación CSV por fecha de alta, con `Id` como desempate: la fecha se repite por lotes enteros del poblado, y el `Id` da un orden total que permite paginar por clave sin `OFFSET`. |
| MigrationInstances | IX_MigInstances_Study_Sop | MigrationStudyId, SopInstanceUid | único | UID de origen por estudio para la verificación de nivel 2; evita duplicados al copiar. |
| MigrationComposition | IX_MigComposition_Mig_Month_Mod | MigrationId, Month, Modality | único | Composición del lote de una migración (pestaña Gráficas): una fila por mes y modalidad. |
| DiscoveredStudies | IX_DiscoveredStudies_DiscoveryJobId_StudyInstanceUid | DiscoveryJobId, StudyInstanceUid | único | Un estudio una sola vez por job: es la clave del `INSERT … ON CONFLICT` con que el descubrimiento guarda el inventario. |
| DiscoveredStudies | IX_DiscoveredStudies_Job_StudyDate | DiscoveryJobId, StudyDate | normal | Filtro por fechas del inventario de un job y su rango de fechas. |
| DiscoveredStudies | IX_DiscoveredStudies_Job_Id | DiscoveryJobId, Id | normal | Recorrer el inventario de un job por tramos de `Id`, sin `OFFSET`: exportación CSV y lista de estudios a capturar (nivel 2). |
| DiscoveredInstances | IX_DiscInstances_Study_Sop | DiscoveredStudyId, SopInstanceUid | único | UID capturados por estudio (nivel 2), sin duplicados. |
| DiscoveryPartitions | IX_DiscoveryPartitions_DiscoveryJobId_Status | DiscoveryJobId, Status | normal | Los workers toman la siguiente partición `Pending` del job. |
| DiscoveryRequests | IX_DiscoveryRequests_DiscoveryJobId | DiscoveryJobId | normal | Registro de consultas al PACS por job. |
| AuditLogs | IX_AuditLogs_MigrationId_Timestamp | MigrationId, Timestamp | normal | Auditoría de una migración ordenada por fecha. |
| AuditLogs | IX_AuditLogs_Timestamp | Timestamp | normal | Purga de entradas antiguas y vista global reciente. |
| AppUsers | IX_AppUsers_UserName | UserName | único | Inicio de sesión; nombres de usuario no repetidos. |
| NotificationOutbox | IX_NotificationOutbox_Status_Id | Status, Id | normal | El repartidor toma los correos `Pending` en orden de llegada. |
| Migrations | IX_Migrations_OriginNodeId | OriginNodeId | convención | Clave foránea al nodo de origen. |
| Migrations | IX_Migrations_DestNodeId | DestNodeId | convención | Clave foránea al nodo de destino. |
| ExecutionWindows | IX_ExecutionWindows_MigrationId | MigrationId | convención | Clave foránea a la migración. |
| DiscoveryJobs | IX_DiscoveryJobs_SourcePacsId | SourcePacsId | convención | Clave foránea al PACS de origen. |

- **Cola de migración:** los dos índices tienen las mismas columnas con distinto orden de fecha, por eso llevan nombre propio en `AppDbContext` (sin él, EF los fundiría en uno). Los `RetryPending` no están en ellos: se toman con una segunda consulta solo cuando no queda ningún `Pending`.
- **Sin índice a propósito:** `ModalitiesInStudy`. El filtro de modalidad busca por subcadena (filtrar por `CT` trae también `RTSTRUCT`), y un B-tree no resuelve búsquedas en mitad del texto; `pg_trgm` necesitaría al menos tres caracteres. El filtro va casi siempre acotado por job, que sí usa índice.
- **Sin índice a propósito:** `PatientId` y `AccessionNumber` de `MigrationStudies`, `PartitionId` y `SourcePacsId` de `DiscoveredStudies`. Los filtros de paciente y accesión también buscan por subcadena, y ninguna consulta busca por partición ni filtra el inventario por PACS. Cada índice de `MigrationStudies` se reescribe en cada cambio de estado de cada estudio: quitar los de paciente y accesión reduce a menos de la mitad lo que se escribe en esos cambios (medido con 1 millón de estudios).

## 3 · Ciclo de vida de los estados

Repositorios y servicios

Valores reales que el código asigna a cada columna de estado y qué los provoca. Las transiciones de rescate devuelven a la cola el trabajo que se quedó a medias si el proceso muere de golpe.

### MigrationStudies.MigrationStatus

```mermaid
stateDiagram-v2
  [*] --> Pending : poblado o importación
  Pending --> Queued : un worker lo adquiere y lo bloquea
  RetryPending --> Queued : pasado RetryDelaySeconds, si no queda ningún Pending
  Queued --> Pending : bloqueo caducado (10 min) o rescate al iniciar
  Queued --> Migrating : empieza el C-MOVE, conserva el bloqueo
  Migrating --> Migrated : C-MOVE correcto
  Migrating --> RetryPending : falla y quedan intentos
  Migrating --> RetryPending : episodio del origen, sin gastar intento
  Migrating --> Failed : falla sin intentos
  Migrating --> Pending : pausa o error de conexión
  Migrating --> Pending : 15 min sin latido o rescate al iniciar
  Failed --> RetryPending : Reintentar fallidos o Reintentar el estudio
  Failed --> Pending : Reiniciar
  Pending --> Cancelled : Cancelar
  Migrated --> VerificationPending : un verificador lo adquiere
  VerifyRetryPending --> VerificationPending : pasado el retardo
  VerificationPending --> Migrated : destino inaccesible, pausa o bloqueo caducado
  VerificationPending --> Verified : cuadra con el origen
  VerificationPending --> VerifyRetryPending : no cuadra o el destino responde con error, y quedan intentos
  VerificationPending --> VerifyFailed : no cuadra o el destino responde con error, sin intentos
  VerifyFailed --> Migrated : Reintentar verificación
  Verified --> [*]
```

- **Adquisición atómica:** un solo `UPDATE … WHERE Id = (SELECT … ORDER BY … LIMIT 1 FOR UPDATE SKIP LOCKED) RETURNING *` pasa el estudio a `Queued` (o a `VerificationPending` en la verificación) y lo bloquea. Cada worker obtiene uno distinto sin esperar a los demás. Orden de la cola de migración: `ModalityRank`, `RetryCount`, `StudyDate` (según «más antiguos primero») e `Id`.
- **Rescate tras una caída:** `MarkMigratingAsync` conserva `LockedByWorker` y `LockDate`, y un latido renueva `LockDate` cada minuto mientras dura el C-MOVE. Un estudio en `Migrating` sin latido durante 15 minutos vuelve a `Pending`. Además, al iniciar o reanudar la migración, `ReleaseOrphanMigrationLocksAsync` devuelve a `Pending` todos los `Queued` y `Migrating`, tras esperar hasta 60 s a que terminen los workers de la ejecución anterior. Ninguno de los dos rescates consume reintentos.
- **Nombres de los workers:** llevan el número de ejecución (`WORKER-3.12`), así que un worker de una ejecución anterior no libera ni pisa los estudios de la nueva. La liberación de bloqueos al terminar un worker filtra además por migración.
- **Acciones manuales:** «Cancelar» lleva `Pending` o `RetryPending` sin bloqueo a `Cancelled`; «Reiniciar» devuelve `Failed`, `Cancelled`, `Verified` o `Migrated` a `Pending`, con `RetryCount`, `VerifyRetryCount`, error y resultado de verificación a cero; «Reintentar» lleva `Failed` a `RetryPending`. Cada una comprueba el estado en el mismo `UPDATE`: si un worker acaba de tomar el estudio, no hace nada.
- **Transiciones condicionadas:** `Queued → Migrating` solo si el estudio sigue bloqueado por ese worker; el cierre del C-MOVE (`Migrated`, `RetryPending` o `Failed`) solo si sigue en `Migrating` con su bloqueo; y el resultado de una verificación solo si sigue en `VerificationPending`. Así ningún proceso pisa un estado que ha cambiado entretanto.
- **Contadores:** `RetryCount` y `VerifyRetryCount` cuentan los intentos fallidos, incluido el último. `MaxRetries` es el número de intentos en total, igual en la migración y en la verificación: con 3, el tercer fallo deja el estudio en `Failed` o `VerifyFailed` con el contador a 3 (antes la verificación hacía un cuarto intento y `Failed` se quedaba en 2). `RetryCount` sube al pasar a `RetryPending` o a `Failed`; un rechazo del destino idéntico al del intento anterior (mismo estado, contadores e instancias rechazadas) pasa directamente a `Failed`, sin agotar los intentos; «Reintentar fallidos» y «Reintentar» de un estudio lo ponen a 0, así que el estudio vuelve a tener todos sus intentos. Un C-MOVE «sin instancias» durante un episodio del origen (6 estudios distintos sin ninguna instancia en los últimos 10 C-MOVE) no lo sube: el estudio pasa a `RetryPending` con el mismo `RetryCount`, así que se vuelve a tomar al final de la cola y no en bucle. `VerifyRetryCount` sube en cada verificación fallida y «Reintentar verificación» lo pone a 0.
- **Verificación sin respuesta frente a respuesta con error:** si el destino no responde (caído, red, HTTP 502/503/504/429/408), el estudio vuelve a `Migrated` sin gastar `VerifyRetryCount`. Si responde con un error a la consulta del estudio (estado DIMSE de fallo, HTTP 400/413/500…), cuenta como intento fallido.
- `VerifiedBy` no es un estado: indica qué comprobación se aplicó (`UidSet`, `Counts` o `ExistenceOnly`).

### Migrations.Status

```mermaid
stateDiagram-v2
  [*] --> Draft : creada
  Draft --> Running : Iniciar
  Running --> Paused : Pausar o auto-pausa por conexión
  Running --> Paused : ventana cerrada, PausedByWindow = true
  Running --> Paused : error de configuración (0xA801, rechazo permanente)
  Running --> Paused : los workers salen con estudios por migrar
  Paused --> Running : Reanudar o auto-reanudar
  Paused --> Running : ventana abierta o sin ventanas, solo con PausedByWindow
  Running --> Paused : licencia no válida, PausedByLicense = true
  Paused --> Running : licencia válida de nuevo, solo con PausedByLicense
  Running --> Migrated : todo migrado sin fallos
  Running --> Failed : quedan estudios Failed
  Migrated --> Completed : no queda nada por migrar ni por verificar
  Running --> Cancelled : Parar
  Paused --> Cancelled : Parar
  Failed --> Running : Iniciar
  Cancelled --> Running : Iniciar
  Completed --> [*]
```

El comentario del modelo lista `Ready`, pero ningún código lo asigna; y omite `Migrated`, que sí se usa («migrada, pendiente de verificar»).

- **Auto-pausa por conexión** (`MigrationAutoPaused = true`): 5 fallos transitorios seguidos (origen caído o saturado, destino que no responde). La auto-reanudación comprueba con C-ECHO el origen y el destino; si se reanuda y vuelve a pausarse sin migrar nada, no se repite el correo y cada intento espera el doble (1, 2, 4… hasta 30 min).
- **Error de configuración:** pausa sin `MigrationAutoPaused`, así que no se reanuda sola.
- **Licencia** (`PausedByLicense`): se evalúa al arrancar, cada `License:CheckIntervalHours` horas (12 por defecto) y al instalarla. Si no permite migrar, las migraciones en `Running` se pausan de forma ordenada con la marca, y un inicio o reanudación queda en `Paused` con la marca en vez de quedarse en `Running` sin workers. Al volver a ser válida, se reanudan las marcadas. Un inicio o una pausa manual borran la marca.
- **Ventana horaria** (`PausedByWindow`): el planificador mira el estado cada minuto, no la transición. Si la migración está en `Running` con la ventana cerrada, la pausa y pone `PausedByWindow = true`; si está en `Paused` con esa marca y la ventana abierta (o ya no tiene ventanas), la reanuda. Cualquier inicio, reanudación o pausa manual borra la marca, así que una pausa manual no se reanuda al abrirse la ventana. Al estar en la base, sobrevive a un reinicio.
- **Paso a `Completed`:** lo hace quien termine último. La verificación, al acabar sin nada pendiente con la migración ya en `Migrated`; o la migración, al terminar con la verificación al día.

### Migrations.VerificationStatus

```mermaid
stateDiagram-v2
  [*] --> Idle
  Idle --> Running : Iniciar verificación
  Running --> Paused : Pausar, auto-pausa o error de configuración
  Running --> Paused : los workers salen con estudios por verificar
  Paused --> Running : Reanudar o auto-reanudar
  Running --> Completed : nada que verificar y la migración no está en marcha
  Running --> Idle : Parar
  Paused --> Idle : Parar
  Completed --> Running : Iniciar verificación
  Completed --> Running : la migración se inicia, se reanuda o termina
```

Va por separado de `Status`: se puede migrar y verificar a la vez.

- **Espera:** con la migración en `Running` y estudios por migrar, los verificadores no salen al vaciar su cola; esperan (sondeo cada 30 s) a que lleguen más `Migrated`.
- **`Completed` puede significar «al día»:** si la verificación termina con estudios aún por migrar (migración en pausa o sin iniciar), queda en `Completed` sin correo ni promoción, y la migración la relanza al iniciarse, reanudarse o terminar. Una verificación en `Paused` o `Idle` no se relanza sola.
- **Auto-pausa** (`VerificationAutoPaused = true`): la auto-reanudación comprueba el destino con el protocolo con el que se verifica (QIDO-RS si tiene DICOMweb, C-ECHO si no). Credenciales o AE Title rechazados, un HTTP 404 en la búsqueda QIDO-RS (URL mal configurada) o 5 estudios seguidos con error de consulta pausan sin auto-pausa: no se reanuda sola.

### DiscoveryJobs.Status

```mermaid
stateDiagram-v2
  [*] --> Draft : creado
  Draft --> Running : Iniciar
  Running --> Paused : Pausar
  Paused --> Running : Reanudar
  Running --> Completed : todas las particiones consultadas
  Running --> Paused : quedan particiones sin consultar
  Running --> Paused : error inesperado que detiene los workers
  Draft --> Completed : importación CSV
  Completed --> [*]
```

Si los workers terminan y aún quedan particiones `Pending` o `Running`, el job no se da por completado: queda en `Paused` para reanudarlo. `Failed` y `Cancelled` están documentados, pero ningún código los asigna.

- **Fallos de la base de datos:** un fallo pasajero (conexión perdida, PostgreSQL reiniciándose) no detiene a los workers: la partición vuelve a `Pending` sin gastar intento y se reintenta con espera creciente hasta que la base responde. Los errores de datos, en cambio, marcan la partición `Failed`.
- **Error inesperado:** si aun así los workers se detienen (5 errores inesperados seguidos, o un fallo al cerrar el job), se rescatan las particiones `Running` y el job pasa a `Paused`, en lugar de quedarse `Running` sin workers.
- **Reinicio del servicio:** al arrancar se reanudan los jobs que estaban en `Running`.

### DiscoveryPartitions.Status

```mermaid
stateDiagram-v2
  [*] --> Pending : generada o hija de otra
  Pending --> Running : un worker la adquiere (FOR UPDATE SKIP LOCKED)
  Running --> Completed : respuesta completa
  Running --> Subdivided : truncada, se crean hijas
  Running --> PossiblyTruncated : truncada sin poder subdividir, con huecos o con elementos ilegibles
  Running --> Failed : error
  Running --> Pending : pausa
  Running --> Pending : rescate de huérfana
  Running --> Pending : fallo pasajero de la base de datos
  Failed --> Pending : Reintentar particiones fallidas
  Completed --> Pending : el PACS corta antes del límite (DISC-7)
```

- **Reparto:** cada worker toma la siguiente partición `Pending` con un solo `UPDATE … WHERE Id = (SELECT … ORDER BY StartDate, Modality, Id LIMIT 1 FOR UPDATE SKIP LOCKED) RETURNING *`: cada uno obtiene una distinta. Un worker sin partición espera mientras otro tenga una entre manos, porque puede crear hijas.
- **Guardado del inventario:** un único `INSERT … ON CONFLICT (DiscoveryJobId, StudyInstanceUid) DO UPDATE`, tras fundir los repetidos del lote. Un estudio ya presente en el job solo rellena sus campos vacíos, pasa a la partición que lo ha redescubierto y anota `LastUpdatedDate`.
- **Tipos:** `Day` → `DayTime` (4 franjas de 6 h, luego bisección hasta 5 min) → `DayTimeModality` (franja mínima aún truncada: una hija por modalidad, último nivel). Un `Day` truncado crea además una `DayModalityCheck` por modalidad, sin filtro de hora, para encontrar los estudios sin `StudyTime`, que ninguna franja horaria ve; no se subdivide.
- **Tope real del PACS (DISC-7):** al terminar, si varias particiones `Completed` tienen exactamente el mismo `StudiesFound`, que es el máximo del job y menor que `PacsResultLimit` (y más que las que quedan justo por debajo), el PACS corta ahí: `DiscoveryJobs.PacsResultLimit` baja a ese número, esas particiones vuelven a `Pending` (`AttemptCount` a 0) y se da otra ronda. Queda una fila `WARN` en `DiscoveryRequests` con el ajuste. Los tipos antiguos `DayModality` y `DayModalityTime` se siguen procesando en los jobs que ya los tenían.
- **`PossiblyTruncated`:** la partición está truncada en el último nivel; o se subdividió, pero la subdivisión no garantiza cubrir todo (estudios sin hora, reparto por modalidad), y entonces las hijas se procesan igual; o la respuesta traía elementos que no se pudieron leer. El motivo queda en `LastError`.

Una partición que se queda en `Running` tras una caída vuelve a `Pending` al iniciar o reanudar el job (tras esperar hasta 60 s a los workers anteriores) y al acabar cada ronda de workers, con un máximo de 3 rondas. No consume `AttemptCount`.

### DiscoveryJobs.CaptureStatus

```mermaid
stateDiagram-v2
  [*] --> Idle
  Idle --> Running : Iniciar captura
  Running --> Paused : Pausar
  Paused --> Running : Reanudar
  Running --> Completed
  Running --> Failed
  Running --> Idle : Parar
  Paused --> Idle : Parar
```

### Migrations.PopulateStatus

```mermaid
stateDiagram-v2
  [*] --> Idle
  Idle --> Running : crear migración desde inventario
  Running --> Completed
  Running --> Failed
```

`PopulateSourceJobId` permite reanudarlo si el servicio se reinicia a mitad.

`InventoryFilter` guarda, en JSON, las reglas que eligieron los estudios del inventario y los recuentos al crear la migración (`Total`, `Included`). `NULL` = sin filtro, entró todo. El poblado las lee de aquí, también al reanudarse; si no se pueden leer, termina en `Failed` sin insertar nada más. La creación con filtro deja un registro `INVENTORY_FILTER` en `AuditLogs`.

### NotificationOutbox.Status

```mermaid
stateDiagram-v2
  [*] --> Pending : evento notificado
  Pending --> Sent : enviado
  Pending --> Pending : falla, Attempts + 1
  Pending --> Failed : 5 intentos fallidos
```

## 4 · Flujo de datos entre tablas

Procesos → tablas

Qué proceso escribe en cada tabla, en el orden en que circulan los datos: del PACS de origen al inventario, del inventario a la migración, y de ahí a auditoría y notificaciones.

```mermaid
flowchart LR
  pDesc([Pantalla Descubrimiento]) --> tJobs[(DiscoveryJobs)]
  pDesc -- importación CSV --> tDS
  pEng([DiscoveryEngine]) --> tPart[(DiscoveryPartitions)]
  pEng --> tReq[(DiscoveryRequests)]
  pEng -- upsert --> tDS[(DiscoveredStudies)]
  pCap([Captura nivel 2]) --> tDI[(DiscoveredInstances)]
  tDS -. lee .-> pPop([Poblado de migración])
  tDI -. lee .-> pPop
  pPop --> tMS[(MigrationStudies)]
  pPop --> tMI[(MigrationInstances)]
  pDsv([Descubrimiento directo<br/>C-FIND · QIDO · CSV]) --> tMS
  pWrk([MigrationWorker]) --> tMS
  pVer([VerificationService]) --> tMS
  tMI -. lee .-> pVer
  pWrk --> tMig[(Migrations)]
  pVer --> tMig
  pWrk --> pBuf([AuditLogBuffer])
  pVer --> pBuf
  pBuf -- por lotes --> tAud[(AuditLogs)]
  pMnt([Mantenimiento diario]) -- purga INFO de más de 90 días --> tAud
  pMnt -- antes de purgar, guarda la línea de tiempo --> tPerf[(MigrationPerformance)]
  pWrk -- al terminar, línea de tiempo --> tPerf
  pMnt -- VACUUM y REINDEX de índices inflados --> tMI
  pMnt -- VACUUM y REINDEX de índices inflados --> tDI
  pBorr([Borrar o limpiar migración o job, por lotes]) --> pVac([VACUUM diferido])
  pVac -.-> tMS
  pVac -.-> tDS
  pWrk --> pNot([NotificationService])
  pVer --> pNot
  pEng --> pNot
  pNot --> tOut[(NotificationOutbox)]
  pDis([Repartidor de correo]) -- Sent o Failed --> tOut
  pLog([Inicio de sesión]) -- fallos y último acceso --> tUsr[(AppUsers)]
  pUsr([Pantalla Usuarios]) --> tUsr
```

**Borrado por lotes:** borrar o limpiar un job, o borrar una migración o vaciar sus estudios, se hace en tandas de 1.000 estudios (cada uno arrastra sus instancias) y de 20.000 filas de auditoría o peticiones, cada tanda en su propia sentencia con un límite de 10 minutos. El job o la migración se borran al final: si algo falla a mitad, lo ya borrado no se pierde y repetir la operación continúa. Antes era un único `DELETE` en cascada con el límite de 30 s: con unos 13 millones de instancias fallaba y se revertía entero.

**Borrar un nodo:** la ficha del nodo (Nodos DICOM) solo lo elimina si ninguna migración (como origen o destino) ni ningún lote de descubrimiento lo usa; si no, dice cuáles lo usan. Es la misma regla que imponen las claves `RESTRICT` desde `Migrations` y `DiscoveryJobs`, comprobada antes para dar un mensaje claro. Borrar un nodo no toca ninguna otra tabla.

La auditoría no se escribe en el momento: va a un búfer en memoria que se vuelca por lotes. Si el proceso muere de golpe, se pierden las entradas aún no volcadas.

El mantenimiento actúa sobre las siete tablas de más movimiento (`MigrationStudies`, `MigrationInstances`, `DiscoveredStudies`, `DiscoveredInstances`, `DiscoveryPartitions`, `DiscoveryRequests` y `AuditLogs`). El diagrama solo dibuja las flechas principales.

Esquema: Infrastructure/Migrations/AppDbContextModelSnapshot.cs, contrastado con la base local (pg_constraint, pg_indexes, pg_stat_user_tables). Estados y flujos: repositorios y servicios de Infrastructure y páginas de Web, leídos del directorio de trabajo del proyecto (commit 73b8d68, 3 dic 2026).