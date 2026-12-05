using DicomMigrator.Core.Interfaces;
using DicomMigrator.Core.Models;
using DicomMigrator.Infrastructure.Data;
using DicomMigrator.Infrastructure.Repositories;
using DicomMigrator.Infrastructure.Services.DicomWeb;
using DicomMigrator.Infrastructure.Services.Dimse;
using DicomMigrator.Infrastructure.Services.Migration;
using DicomMigrator.Web.Services;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

// ── Serilog bootstrap logger (idéntico al Tester) ───────────────────────────
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Iniciando DicomMigrator...");

    // Modo CLI: imprime el fingerprint de ESTA máquina y sale. El cliente lo envía al
    // fabricante para que emita una licencia ligada a la máquina. No toca la BD.
    //   DicomMigrator.exe --fingerprint
    if (args.Any(a => string.Equals(a, "--fingerprint", StringComparison.OrdinalIgnoreCase)))
    {
        Console.WriteLine(DicomMigrator.Infrastructure.Services.Licensing.MachineFingerprint.Compute());
        Log.CloseAndFlush();
        return;
    }

    // Modo CLI para el instalador: crea rol y base si faltan (con superusuario en la
    // variable DICOMMIGRATOR_SETUP_ADMIN_CONNSTR) y prueba la conexión. Ver DatabaseProvisioner.
    //   DicomMigrator.exe --setup-db
    if (args.Any(a => string.Equals(a, "--setup-db", StringComparison.OrdinalIgnoreCase)))
    {
        Environment.ExitCode = await DatabaseProvisioner.RunAsync();
        Log.CloseAndFlush();
        return;
    }

    var builder = WebApplication.CreateBuilder(args);

    // Permite ejecutar la app como Servicio de Windows (modo desatendido), integrándose
    // con el Service Control Manager (start/stop/reinicio). No tiene efecto cuando se
    // arranca a mano con 'dotnet run' o como consola, así que no afecta al desarrollo.
    // Para registrarla como servicio, ver DEPLOYMENT.md.
    builder.Host.UseWindowsService(o => o.ServiceName = "DicomMigrator");

    // Margen de apagado del host. Debe quedar POR DEBAJO del plazo que el Service Control
    // Manager de Windows concede al servicio; si se supera, Windows corta el proceso y se
    // produce OperationCanceledException. 15 s es holgado para el cierre ordenado (flush de
    // auditoría + cancelación de workers) sin acercarse al límite de Windows.
    builder.Services.Configure<HostOptions>(o =>
        o.ShutdownTimeout = TimeSpan.FromSeconds(15));

    // ── Serilog (mismo patrón que el Tester) ─────────────────────────────────
    // Nivel inicial tomado de configuración (Serilog:MinimumLevel:Default); el switch
    // permite además cambiarlo en caliente desde la UI (Logs y auditoría).
    LogLevelService.InitializeFromConfig(builder.Configuration["Serilog:MinimumLevel:Default"]);

    // Nivel inicial de las tres categorías de diagnóstico (v218). Si no se indican en
    // appsettings se quedan en Warning, que es como se comportaba antes.
    LogLevelService.InitializeCategoriesFromConfig(
        builder.Configuration["Diagnostics:SqlLevel"],
        builder.Configuration["Diagnostics:HttpLevel"],
        builder.Configuration["Diagnostics:DicomLevel"]);

    var logPath = Path.Combine(AppContext.BaseDirectory, "logs", "dicommigrator-.log");

    builder.Host.UseSerilog((ctx, services, cfg) =>
        cfg.MinimumLevel.ControlledBy(LogLevelService.Switch)
           .MinimumLevel.Override("Microsoft",            LogEventLevel.Warning)
           .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
           .MinimumLevel.Override("System",               LogEventLevel.Warning)
           // ── Excepciones al capado anterior (v218) ───────────────────────────
           // Serilog resuelve el override por el prefijo MÁS LARGO que case con el
           // SourceContext, así que estas tres ganan a "Microsoft" y a "System".
           // Al ser LoggingLevelSwitch se mueven en caliente desde la página /logs.
           .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogLevelService.SqlSwitch)
           .MinimumLevel.Override("System.Net.Http.HttpClient",    LogLevelService.HttpSwitch)
           // Dos prefijos a propósito: fo-dicom nombra sus categorías
           // "FellowOakDicom.Network" en las versiones recientes y "Dicom.Network" en
           // las antiguas de la rama 5.x, y no está garantizado cuál usa la 5.2.x.
           // Poner ambos no cuesta nada y evita que el interruptor no haga nada.
           // "Dicom" NO afecta a los logs propios: Serilog compara contra el prefijo
           // "Dicom." y "DicomMigrator.Infrastructure…" no empieza por ahí.
           .MinimumLevel.Override("FellowOakDicom",                LogLevelService.DicomSwitch)
           .MinimumLevel.Override("Dicom",                         LogLevelService.DicomSwitch)
           // fo-dicom registra a nivel ERROR, con stack trace completo, CADA intento de
           // conexión fallido de su DicomClient ("An error occurred while sending DICOM
           // requests" → SocketException 10060/10061). Son los fallos de conexión
           // transitorios que la app YA clasifica y maneja (no consumen reintentos,
           // auto-pausa + auto-reanudación) y sobre los que además escribe sus propios
           // mensajes concisos, así que ese volcado es puro ruido. Se silencia SOLO esa
           // sub-categoría subiéndola a Fatal; por prefijo más largo gana a los overrides
           // de "FellowOakDicom"/"Dicom" de arriba sin afectar al resto del diálogo DICOM.
           // Se ponen los dos nombres por la misma razón que el bloque anterior (5.x usa
           // "FellowOakDicom.Network.Client"; ramas antiguas, "Dicom.Network.Client").
           .MinimumLevel.Override("FellowOakDicom.Network.Client", LogEventLevel.Fatal)
           .MinimumLevel.Override("Dicom.Network.Client",          LogEventLevel.Fatal)
           .WriteTo.File(
               logPath,
               rollingInterval: Serilog.RollingInterval.Day,
               retainedFileCountLimit: 30,
               fileSizeLimitBytes: 52_428_800,
               rollOnFileSizeLimit: true,
               outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
           .WriteTo.Console()
           .ReadFrom.Services(services)
           .Enrich.FromLogContext());

    // ── Blazor ───────────────────────────────────────────────────────────────
    builder.Services.AddRazorComponents()
        .AddInteractiveServerComponents();

    // ── Autenticación por cookie ─────────────────────────────────────────────
    // Cookie y no JWT: la aplicación se renderiza en el servidor y el navegador
    // es el único cliente. HttpOnly para que no sea legible desde JavaScript.
    builder.Services.AddCascadingAuthenticationState();
    builder.Services
        .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
        .AddCookie(o =>
        {
            o.Cookie.Name        = "DicomMigrator.Auth";
            o.Cookie.HttpOnly    = true;
            o.Cookie.SameSite    = SameSiteMode.Lax;
            // Always exigiría HTTPS; con SameAsRequest la aplicación sigue siendo
            // usable en un despliegue HTTP local. En red, configura HTTPS.
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.LoginPath          = "/login";
            o.AccessDeniedPath   = "/login";
            o.ExpireTimeSpan     = TimeSpan.FromHours(8);
            o.SlidingExpiration  = true;
            // En cada petición: la sesión solo vale si el usuario sigue activo y su sello
            // de seguridad no ha cambiado (rol, contraseña, desactivación o cierre de
            // sesión). Si no, se rechaza y se borra la cookie (SEC-2).
            o.Events.OnValidatePrincipal = async ctx =>
            {
                if (ctx.Principal is null) return;
                if (!await DicomMigrator.Web.Services.SessionValidator.IsValidAsync(ctx.Principal, ctx.HttpContext.RequestServices))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            };
        });
    builder.Services.AddAuthorization(o =>
        // Exportaciones (datos de paciente): además de sesión, exigen no tener pendiente
        // el cambio de contraseña obligatorio (SEC-5).
        o.AddPolicy(DicomMigrator.Web.Services.PendingPasswordChange.PasswordChangedPolicy, p => p
            .RequireAuthenticatedUser()
            .RequireAssertion(c => !DicomMigrator.Web.Services.PendingPasswordChange.IsPending(c.User))));
    // Revalida cada 30 s las sesiones de los circuitos de Blazor ya abiertos (SEC-2).
    builder.Services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider,
        DicomMigrator.Web.Services.SessionRevalidatingAuthStateProvider>();

    // ── EF Core / PostgreSQL ─────────────────────────────────────────────────
    // PostgreSQL es el único motor soportado. El servidor arbitra la concurrencia
    // (MVCC), por lo que no hay PRAGMAs ni interceptor de conexión, y las claves
    // foráneas están siempre activas.
    //
    // La cadena de conexión se resuelve en este orden de prioridad (gana el último):
    //   1) appsettings.json            → SIN contraseña (apto para el repo público)
    //   2) appsettings.Development.json → cadena real para desarrollo local (git-ignored)
    //   3) Variable de entorno          → para producción, sin tocar ficheros:
    //        ConnectionStrings__Default=Host=...;Username=...;Password=...
    //      (el doble guion bajo "__" es el separador de secciones en .NET)
    var configuredConnStr = builder.Configuration.GetConnectionString("Default");
    var connStr = configuredConnStr
        ?? "Host=localhost;Port=5432;Database=dicommigrator;Username=postgres;Password=postgres";

    // Aviso temprano y claro si no hay NINGUNA cadena configurada (ni siquiera en
    // appsettings.json): se está usando el fallback con credenciales por defecto
    // (postgres/postgres), pensado solo para un primer arranque local sin configurar
    // nada. En cualquier despliegue real hay que definir ConnectionStrings:Default.
    if (configuredConnStr is null)
    {
        Console.WriteLine("[AVISO] No hay ConnectionStrings:Default configurada — usando el fallback " +
            "con credenciales por defecto (postgres/postgres) en localhost. Defínela en " +
            "appsettings.Development.json (local) o en la variable de entorno " +
            "ConnectionStrings__Default (producción) antes de exponer la aplicación.");
    }
    // Aviso temprano y claro si la contraseña quedó vacía (p. ej. se desplegó solo con
    // el appsettings.json del repo sin definir el secreto). Evita un 28P01 críptico.
    else if (System.Text.RegularExpressions.Regex.IsMatch(connStr, @"Password=\s*(;|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
    {
        Console.WriteLine("[AVISO] La cadena de conexión no tiene contraseña. Defínela en " +
            "appsettings.Development.json (local) o en la variable de entorno " +
            "ConnectionStrings__Default (producción).");
    }

    // IDbContextFactory en lifetime Singleton (el valor por defecto y el recomendado
    // para Blazor Server): los contextos que crea NO dependen del scope del circuito,
    // así que una operación async que termina justo cuando el circuito se desconecta
    // ya no provoca ObjectDisposedException sobre el IServiceProvider del scope.
    // Cada repositorio sigue creando y disponiendo su propio contexto por operación.
    builder.Services.AddDbContextFactory<AppDbContext>(opt => opt
        // EnableRetryOnFailure: reintenta las operaciones que fallan por un error transitorio
        // de PostgreSQL (reinicio, conexión cortada) en vez de propagarlo al primer intento.
        // Las transacciones explícitas deben ir dentro de la estrategia de ejecución
        // (db.Database.CreateExecutionStrategy().ExecuteAsync, como SetWindowsAsync), que repite
        // el bloque entero; las exportaciones leen por páginas, así que el buffering que impone
        // la estrategia no carga tablas enteras.
        .UseNpgsql(connStr, o => o
            .SetPostgresVersion(18, 0)
            .EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null))
        .ConfigureWarnings(w => w.Ignore(
            Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.FirstWithoutOrderByAndFilterWarning)));

    // ── Repositorios ─────────────────────────────────────────────────────────
    builder.Services.AddScoped<DicomMigrator.Infrastructure.Data.DatabaseMaintenance>();
    // VACUUM en segundo plano tras borrados masivos (lo piden los repositorios).
    builder.Services.AddSingleton<DicomMigrator.Infrastructure.Data.DeferredVacuum>();
    builder.Services.AddScoped<INodeRepository,        NodeRepository>();
    builder.Services.AddScoped<IMigrationRepository,   MigrationRepository>();
    builder.Services.AddScoped<IStudyRepository,       StudyRepository>();
    builder.Services.AddScoped<IInstanceRepository, InstanceRepository>();
    builder.Services.AddScoped<IUserRepository, UserRepository>();
    builder.Services.AddScoped<UserAuthService>();
    builder.Services.AddSingleton<LoginThrottle>();   // contadores de intentos de acceso (SEC-6)
    builder.Services.AddSingleton<NodeEchoCache>();   // último C-ECHO de cada nodo (pantalla Nodos DICOM)

    // ── Licencias ────────────────────────────────────────────────────────────
    // Verificación de firma Ed25519 con clave pública embebida, fingerprint de
    // máquina y anti-rollback contra PostgreSQL (tabla LicenseState).
    builder.Services.AddSingleton(new DicomMigrator.Infrastructure.Services.Licensing.LicenseOptions
    {
        FilePath = builder.Configuration["License:Path"],
    });
    builder.Services.AddSingleton<DicomMigrator.Infrastructure.Services.Licensing.LicenseStatusCache>();
    builder.Services.AddSingleton<IMachineFingerprintProvider,
        DicomMigrator.Infrastructure.Services.Licensing.MachineFingerprint>();
    builder.Services.AddScoped<ILicenseStateRepository, LicenseStateRepository>();
    builder.Services.AddScoped<ILicenseService,
        DicomMigrator.Infrastructure.Services.Licensing.LicenseService>();
    builder.Services.AddScoped<IDiscoveredInstanceRepository, DiscoveredInstanceRepository>();
    builder.Services.AddScoped<IAuditLogRepository,    AuditLogRepository>();
    builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
    builder.Services.AddScoped<INotificationService,
        DicomMigrator.Infrastructure.Services.Notifications.NotificationService>();
    builder.Services.AddSingleton<DicomMigrator.Infrastructure.Data.AuditLogBuffer>();
    builder.Services.AddScoped<ILocalConfigRepository, LocalConfigRepository>();

    // Discovery Engine (RF-020)
    builder.Services.AddScoped<IDiscoveryJobRepository,      DiscoveryJobRepository>();
    builder.Services.AddScoped<IDiscoveredStudyRepository,   DiscoveredStudyRepository>();

    // ── Servicios DICOM (mismas implementaciones que el Tester, adaptadas) ───
    builder.Services.AddScoped<IDimseService,    DimseService>();
    builder.Services.AddScoped<IDicomWebService, DicomWebService>();

    // ── HttpClient con socket pooling para QIDO/WADO ────────────────────────
    // IHttpClientFactory reusa HttpMessageHandler internamente; evita agotar
    // puertos efímeros con descubrimientos QIDO de miles de particiones.
    builder.Services.AddHttpClient("dicomweb-tls");
    builder.Services.AddHttpClient("dicomweb-relaxed")
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        });

    // ── Servicios de migración (nuevos) ──────────────────────────────────────
    builder.Services.AddScoped<IDiscoveryService,    DiscoveryService>();
    builder.Services.AddScoped<IVerificationService, VerificationService>();
    builder.Services.AddScoped<IInstanceCaptureService, DicomMigrator.Infrastructure.Services.Migration.InstanceCaptureService>();
    builder.Services.AddScoped<IMigrationPopulateService, DicomMigrator.Infrastructure.Services.Migration.MigrationPopulateService>();
    builder.Services.AddScoped<IConnectionHealthService, DicomMigrator.Infrastructure.Services.Migration.ConnectionHealthService>();
    builder.Services.AddSingleton<IMigrationWorker,  MigrationWorker>();
    builder.Services.AddSingleton<IWindowScheduler,  WindowScheduler>();
    builder.Services.AddSingleton<IDiscoveryEngine,  DiscoveryEngine>();

    // ── Servicios web (mismos que el Tester) ─────────────────────────────────
    builder.Services.AddSingleton<LocalConfigState>();
    builder.Services.AddSingleton<LogLevelService>();

    // ── fo-dicom en el contenedor de la aplicación (v218) ─────────────────────
    // Sin esto, fo-dicom se inicializa con su contenedor interno por defecto y sus
    // trazas NO llegan a Serilog: no había ninguna traza del diálogo DICOM real
    // (asociación, presentation contexts, C-STORE recibidos), solo lo que escribía
    // el código de la aplicación alrededor de cada llamada.
    // Ojo: además de registrar los servicios hay que puentear el setup GLOBAL con este
    // contenedor mediante DicomSetupBuilder.UseServiceProvider(app.Services), más abajo.
    builder.Services.AddFellowOakDicom();

    // Volcado de PDUs y de datasets DIMSE. NO son niveles de log sino opciones de
    // fo-dicom, así que se leen al arrancar y cambiarlas exige reiniciar el servicio.
    // Ambas por defecto en false.
    //   · DicomPduLogging     → una línea por cada PDU P-DATA-TF enviado o recibido.
    //                           Muy verboso; es lo que hace falta para diagnosticar
    //                           una asociación que se cae o un C-MOVE que no entrega.
    //   · DicomDatasetLogging → vuelca los datasets de comando y de datos.
    //                           ⚠ CONTIENE DATOS DE PACIENTE. Activar solo en pruebas,
    //                           nunca de forma permanente en producción.
    builder.Services.Configure<DicomServiceOptions>(o =>
    {
        o.LogDataPDUs      = builder.Configuration.GetValue("Diagnostics:DicomPduLogging", false);
        o.LogDimseDatasets = builder.Configuration.GetValue("Diagnostics:DicomDatasetLogging", false);
    });

    // ── Window Scheduler como hosted service ─────────────────────────────────
    builder.Services.AddHostedService<WindowSchedulerHostedService>();

    // ── Mantenimiento periódico de BD (purga de AuditLogs) ───────────────────
    builder.Services.AddHostedService<DatabaseMaintenanceHostedService>();

    // ── Auto-reanudación tras auto-pausa por errores de conexión ─────────────
    builder.Services.AddHostedService<AutoResumeHostedService>();
    builder.Services.AddHostedService<LicenseMonitorHostedService>();   // reevaluación periódica (OPS-5)
    builder.Services.AddHostedService<DicomMigrator.Web.Services.AuditLogFlushService>();
    builder.Services.AddHostedService<DicomMigrator.Web.Services.NotificationDispatcherHostedService>();

    var app = builder.Build();

    // ── Puente del setup GLOBAL de fo-dicom con este contenedor (v218) ────────
    // AddFellowOakDicom() por sí solo no basta: fo-dicom mantiene un setup estático que
    // usan los caminos de código que no reciben el IServiceProvider por inyección. Sin
    // esta línea, esos caminos siguen usando el contenedor interno y sus trazas nunca
    // llegan a Serilog. Debe ejecutarse justo después de construir el host.
    DicomSetupBuilder.UseServiceProvider(app.Services);

    // ── Modo de mantenimiento offline ────────────────────────────────────────
    // Se atiende ANTES de inicializar la base y de reanudar procesos (OPS-1). Antes iba
    // después: ejecutaba todo el arranque (liberar bloqueos de estudios en curso y
    // reanudar migraciones y verificaciones) y, con el servicio en marcha, lanzaba un
    // segundo juego de workers en otro proceso sobre los mismos estudios. Solo necesita
    // la conexión a la base. Termina SIN levantar el servidor web. En PostgreSQL el mantenimiento de
    // espacio lo hace autovacuum; este modo ejecuta un VACUUM + ANALYZE explícito
    // bajo demanda, útil tras borrados masivos.
    //   DicomMigrator.exe --maintenance       → VACUUM + ANALYZE
    //   DicomMigrator.exe --maintenance-full  → igual (la "Fase D" de FKs era
    //                                            específica de SQLite y ya no aplica)
    var maintenanceMode = args.Any(a => string.Equals(a, "--maintenance", StringComparison.OrdinalIgnoreCase));
    var maintenanceFull = args.Any(a => string.Equals(a, "--maintenance-full", StringComparison.OrdinalIgnoreCase));
    if (maintenanceMode || maintenanceFull)
    {
        using var scope = app.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        var maint  = scope.ServiceProvider
            .GetRequiredService<DicomMigrator.Infrastructure.Data.DatabaseMaintenance>();

        logger.LogInformation("=== MODO MANTENIMIENTO (PostgreSQL) ===");
        try
        {
            // VACUUM (recupera espacio) — en Postgres no requiere fichero ni PRAGMAs.
            logger.LogInformation("Ejecutando VACUUM...");
            await maint.RunVacuumAsync(string.Empty);

            // ANALYZE — refresca estadísticas del planificador.
            logger.LogInformation("Ejecutando ANALYZE...");
            await maint.OptimizeAsync();

            // REINDEX de índices inflados — VACUUM no encoge un B-tree; solo REINDEX
            // devuelve el espacio. Va después de ANALYZE porque la estimación del tamaño
            // ideal usa pg_stats. CONCURRENTLY: no bloquea al servicio si está en marcha.
            logger.LogInformation("Reconstruyendo índices inflados (REINDEX CONCURRENTLY)...");
            var reindexed = await maint.ReindexBloatedAsync();
            logger.LogInformation("Índices reconstruidos: {N}.", reindexed);

            logger.LogInformation("✓ Mantenimiento finalizado correctamente.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error durante el mantenimiento.");
            Environment.ExitCode = 1;
        }

        Log.CloseAndFlush();
        return; // No se levanta el servidor web
    }


    // ── Base de datos ─────────────────────────────────────────────────────────
    using (var scope = app.Services.CreateScope())
    {
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var logger  = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        try
        {
            await using var db = await factory.CreateDbContextAsync();

            // ── Esperar a PostgreSQL (OPS-2) ──────────────────────────────────
            // Tras un corte de luz o un reinicio del equipo, PostgreSQL puede tardar en
            // aceptar conexiones (arranque o recuperación). Se espera un tiempo acotado:
            // Windows da ~30 s a un servicio para arrancar, así que no se puede esperar
            // minutos aquí. Si no responde, el proceso sale con código 1 y la acción de
            // recuperación del servicio (reiniciar al minuto, ver el instalador) vuelve a
            // intentarlo hasta que PostgreSQL esté listo.
            var waitSeconds = Math.Clamp(builder.Configuration.GetValue("Database:StartupWaitSeconds", 20), 0, 25);
            var dbDeadline  = DateTime.UtcNow.AddSeconds(waitSeconds);
            for (var attempt = 1; !await db.Database.CanConnectAsync(); attempt++)
            {
                if (DateTime.UtcNow >= dbDeadline)
                    throw new InvalidOperationException(
                        $"PostgreSQL no acepta conexiones tras esperar {waitSeconds} s. El servicio se " +
                        "reiniciará y lo volverá a intentar (recuperación del servicio de Windows).");
                logger.LogWarning("PostgreSQL aún no acepta conexiones (intento {N}); se reintenta en 3 s.", attempt);
                await Task.Delay(TimeSpan.FromSeconds(3));
            }

            // PostgreSQL: aplicar las migraciones EF pendientes. Migrate() crea el
            // esquema en una base vacía y lo evoluciona en bases existentes, todo a
            // partir de las migraciones versionadas en Infrastructure/Migrations.
            // Los índices de rendimiento están en el modelo, así que las migraciones
            // los crean (con el dueño del esquema, sin problemas de permisos).
            await db.Database.MigrateAsync();
            logger.LogInformation("Base de datos PostgreSQL migrada al último esquema.");

            // ── Primer administrador ─────────────────────────────────────────
            // Si no hay ningún usuario, se crea uno con contraseña inicial y la
            // marca de cambio obligatorio: no se puede usar la aplicación sin
            // cambiarla. La contraseña inicial es configurable por si el equipo
            // de despliegue prefiere no usar la de por defecto.
            var userRepo = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            if (await userRepo.CountAsync() == 0)
            {
                var authSvc  = scope.ServiceProvider.GetRequiredService<UserAuthService>();
                var initial  = builder.Configuration["Auth:InitialAdminPassword"] ?? "admin";
                var admin    = new AppUser
                {
                    UserName           = "admin",
                    DisplayName        = "Administrador",
                    Role               = AppRoles.Administrador,
                    IsActive           = true,
                    MustChangePassword = true,
                };
                admin.PasswordHash = authSvc.Hash(admin, initial);
                await userRepo.AddAsync(admin);

                logger.LogWarning("No había usuarios: creado 'admin' con contraseña inicial. " +
                                  "DEBE cambiarse en el primer acceso.");
            }

            // ── Evaluación de licencia al arrancar ───────────────────────────────
            // Deja el veredicto en la caché ANTES de la auto-reanudación, para que las
            // migraciones huérfanas que se reanudan pasen también por la verja.
            try
            {
                var licSvc = scope.ServiceProvider.GetRequiredService<ILicenseService>();
                var snap   = await licSvc.EvaluateAsync();
                if (snap.IsValid)
                    logger.LogInformation("Licencia válida · cliente '{C}' · edición {E} · caduca {Exp} · serie {S}.",
                        snap.Customer, snap.Edition, snap.ExpiresUtc?.ToString("yyyy-MM-dd") ?? "nunca", snap.Serial);
                else
                    logger.LogWarning("Licencia NO válida ({V}): {R}. Las migraciones quedarán bloqueadas " +
                        "hasta instalar una licencia válida (menú Licencia).", snap.Verdict, snap.Reason);
            }
            catch (Exception exLic)
            {
                logger.LogError(exLic, "No se pudo evaluar la licencia al arrancar.");
            }

            // ── Reanudación de migraciones/verificaciones huérfanas ──────────────
            // El control de los workers vive en memoria del proceso. Si el proceso se
            // detuvo (parada del servicio, caída) con una migración en curso, ésta
            // queda con Status="Running" en la BD pero sin workers reales. En un
            // despliegue de INSTANCIA ÚNICA, cualquier cosa "Running" recién arrancada
            // es necesariamente huérfana (no hay otra instancia ejecutándola), así que
            // la relanzamos. El lock atómico de adquisición evita reprocesar estudios
            // ya migrados (los workers solo toman los que siguen "Pending").
            try
            {
                var migRepo = scope.ServiceProvider.GetRequiredService<IMigrationRepository>();
                var studyRepo = scope.ServiceProvider.GetRequiredService<IStudyRepository>();
                var worker  = scope.ServiceProvider.GetRequiredService<IMigrationWorker>();
                var verSvc  = scope.ServiceProvider.GetRequiredService<IVerificationService>();
                var capSvc  = scope.ServiceProvider.GetRequiredService<IInstanceCaptureService>();
                var popSvc  = scope.ServiceProvider.GetRequiredService<IMigrationPopulateService>();

                // Reanudar poblados desde inventario (v225) huérfanos: quedaron en
                // Running al cortarse el servicio. El import es idempotente (salta lo ya
                // insertado), así que basta con relanzarlo con el job de origen guardado.
                foreach (var m in await migRepo.GetPopulatingAsync())
                {
                    if (m.PopulateSourceJobId is int jobId)
                    {
                        logger.LogInformation("Reanudando poblado huérfano · migración {Id} ('{Name}') tras reinicio.", m.Id, m.Name);
                        await popSvc.StartAsync(m.Id, jobId);
                    }
                    else
                    {
                        // Sin job de origen no se puede reanudar: marcarlo Failed para que
                        // no quede eternamente "poblando" en la UI.
                        await migRepo.FinishPopulateAsync(m.Id, "Failed", "Interrumpido por reinicio (sin lote de origen para reanudar).");
                    }
                }

                var all = await migRepo.GetAllAsync();
                foreach (var m in all)
                {
                    if (m.Status == "Running" && m.PopulateStatus == "Running")
                    {
                        // Estado heredado de antes de CONC-5 (migración arrancada durante el
                        // poblado). StartAsync ya no lo permite y lanzaría, cortando este bucle
                        // para las demás migraciones: se pausa y se reanuda a mano al terminar.
                        await studyRepo.ReleaseOrphanLocksAsync(m.Id);
                        await migRepo.UpdateStatusAsync(m.Id, "Paused");
                        logger.LogWarning("Migración {Id} ('{Name}') estaba en marcha con el poblado sin terminar: " +
                            "se deja en pausa; reanúdala cuando termine el poblado.", m.Id, m.Name);
                    }
                    else if (m.Status == "Running")
                    {
                        // Liberar locks huérfanos (estudios 'Queued'/'Migrating' o con lock
                        // de verificación) que quedaron de la ejecución anterior, para que
                        // los workers los vuelvan a tomar de inmediato sin esperar el
                        // timeout de 10 min.
                        await studyRepo.ReleaseOrphanLocksAsync(m.Id);
                        logger.LogInformation("Reanudando migración huérfana {Id} ('{Name}') tras reinicio.", m.Id, m.Name);
                        await worker.StartAsync(m.Id);
                    }
                    if (m.VerificationStatus == "Running")
                    {
                        if (m.Status != "Running")  // evitar liberar dos veces si ya se hizo arriba
                            await studyRepo.ReleaseOrphanLocksAsync(m.Id);
                        logger.LogInformation("Reanudando verificación huérfana {Id} ('{Name}') tras reinicio.", m.Id, m.Name);
                        await verSvc.StartVerificationAsync(m.Id);
                    }
                }

                // Reanudar capturas de UIDs (Nivel 2) huérfanas: viven en el job de
                // descubrimiento, no en la migración.
                var jobRepo = scope.ServiceProvider.GetRequiredService<IDiscoveryJobRepository>();
                var discEngine = scope.ServiceProvider.GetRequiredService<IDiscoveryEngine>();
                foreach (var j in await jobRepo.GetAllAsync())
                {
                    if (j.CaptureStatus == "Running")
                    {
                        logger.LogInformation("Reanudando captura Nivel 2 huérfana · job {Id} ('{Name}') tras reinicio.", j.Id, j.Name);
                        await capSvc.StartCaptureAsync(j.Id);
                    }

                    // Descubrimientos que estaban en marcha (DISC-4): antes se quedaban
                    // 'Running' sin workers tras un reinicio. StartAsync rescata sus
                    // particiones huérfanas y continúa donde lo dejó. Uno que falle no
                    // impide reanudar los demás.
                    if (j.Status == "Running")
                    {
                        try
                        {
                            logger.LogInformation("Reanudando descubrimiento huérfano · job {Id} ('{Name}') tras reinicio.", j.Id, j.Name);
                            await discEngine.StartAsync(j.Id);
                        }
                        catch (Exception exJob)
                        {
                            logger.LogWarning(exJob, "No se pudo reanudar el descubrimiento {Id} al arrancar; se deja en pausa.", j.Id);
                            try { await jobRepo.UpdateStatusAsync(j.Id, "Paused"); } catch { /* sigue Running: reanudar a mano */ }
                        }
                    }
                }
            }
            catch (Exception exResume)
            {
                logger.LogWarning(exResume, "No se pudieron reanudar migraciones en curso al arrancar (no crítico).");
            }
        }
        catch (Exception ex)
        {
            var logger2 = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
            logger2.LogError(ex, "Error al inicializar la base de datos.");
            throw; // Detener el arranque si la BD no está disponible
        }
    }

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Error");
        app.UseHsts();
    }

    // Solo redirigir a HTTPS si hay un endpoint HTTPS configurado. En un despliegue
    // HTTP (p. ej. tras un proxy inverso que termina TLS, o en desarrollo local en el
    // puerto 5200), activar la redirección sin puerto HTTPS provoca el aviso
    // "Failed to determine the https port for redirect" y no redirige a nada útil.
    var hasHttps =
        !string.IsNullOrEmpty(builder.Configuration["Kestrel:Endpoints:Https:Url"])
        || !string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_HTTPS_PORT"])
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_HTTPS_PORT"));
    if (hasHttps)
        app.UseHttpsRedirection();

    app.UseStaticFiles();
    app.UseSerilogRequestLogging();
    app.UseAuthentication();
    // Con el cambio de contraseña pendiente, solo se puede cambiarla o cerrar sesión (UI-17,
    // SEC-5). Va ANTES de UseAuthorization: si no, la política de las exportaciones rechaza
    // primero y el rechazo redirige a AccessDeniedPath (/login), en vez de responder 403.
    app.UsePendingPasswordChangeGate();
    app.UseAuthorization();
    app.UseAntiforgery();

    // Cierre de sesión. POST (no GET) porque modifica estado.
    app.MapPost("/logout", async (HttpContext ctx, IUserRepository users) =>
    {
        // Cambiar el sello invalida TODAS las sesiones de este usuario, también una
        // cookie copiada o abierta en otro equipo: cerrar sesión deja de ser solo borrar
        // la cookie de este navegador (SEC-2).
        if (int.TryParse(ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid))
            await users.RotateSecurityStampAsync(uid);
        await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Redirect("/login");
    });

    app.MapRazorComponents<DicomMigrator.Web.Components.App>()
        .AddInteractiveServerRenderMode();

    // ── Streaming CSV export endpoint ─────────────────────────────────────────
    // Streams the discovered-study inventory directly to the HTTP response
    // without holding the full result set in memory or routing through SignalR.
    // Replaces the previous Blazor-side approach (StringBuilder + base64 + JS download)
    // which OOM'd / broke SignalR with large inventories.
    app.MapGet("/migrations/{migrationId:int}/export.csv",
        async (int migrationId,
               IMigrationRepository migrationRepo,
               IStudyRepository studyRepo,
               HttpContext ctx,
               string? status,
               string? modality,
               string? uid,
               string? patientId,
               string? accession,
               CancellationToken ct) =>
    {
        var migration = await migrationRepo.GetByIdAsync(migrationId);
        if (migration is null) return Results.NotFound();

        var safeName = migration.Name;
        foreach (var c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
        var filename = $"migration_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

        var filter = new StudyFilter
        {
            Status           = status,
            Modality         = modality,
            StudyInstanceUid = uid,
            PatientId        = patientId,
            AccessionNumber  = accession,
        };

        ctx.Response.ContentType = "text/csv; charset=utf-8";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{filename}\"";
        await ctx.Response.Body.WriteAsync(new byte[] { 0xEF, 0xBB, 0xBF }, ct);

        await using var writer = new StreamWriter(ctx.Response.Body,
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = false,
        };

        await writer.WriteLineAsync(
            "StudyInstanceUID,PatientID,AccessionNumber,StudyDate,Modality,Status," +
            "SrcSeries,SrcInstances,TgtSeries,TgtInstances,MigRetries,VerifyRetries," +
            "VerifyMissing,VerifyExtra,VerifiedBy,LastError," +
            "DiscoveryDate,MigrationDate,VerificationDate");

        int flushEvery = 0;
        await foreach (var s in studyRepo.StreamForExportAsync(migrationId, filter, ct))
        {
            await writer.WriteLineAsync(string.Join(',', new[]
            {
                CsvField(s.StudyInstanceUid), CsvField(s.PatientId), CsvField(s.AccessionNumber),
                CsvField(s.StudyDate), CsvField(s.ModalitiesInStudy), CsvField(s.MigrationStatus),
                s.SourceSeriesCount?.ToString() ?? "", s.SourceInstanceCount?.ToString() ?? "",
                s.TargetSeriesCount?.ToString() ?? "", s.TargetInstanceCount?.ToString() ?? "",
                s.RetryCount.ToString(), s.VerifyRetryCount.ToString(),
                s.VerifyMissingCount.ToString(), s.VerifyExtraCount.ToString(),
                CsvField(s.VerifiedBy), CsvField(s.LastError),
                s.DiscoveryDate.ToString("yyyy-MM-dd HH:mm:ss"),
                s.MigrationDate?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                s.VerificationDate?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
            }));
            if (++flushEvery >= 500) { await writer.FlushAsync(ct); flushEvery = 0; }
        }
        await writer.FlushAsync(ct);
        return Results.Empty;

        // Escapado común y neutralización de fórmulas (SEC-8): ver CsvText.
        static string CsvField(string? v) => CsvText.Field(v);
    }).RequireAuthorization(PendingPasswordChange.PasswordChangedPolicy);   // datos de paciente: sesión y contraseña ya cambiada

    // Exportar RESUMEN de todas las migraciones a Excel (.xlsx), una fila por migración,
    // con contadores y métricas de tiempo. Genera el fichero con ClosedXML.
    app.MapGet("/migrations/export.xlsx",
        async (IMigrationRepository migrationRepo,
               IStudyRepository studyRepo,
               INodeRepository nodeRepo,
               HttpContext ctx,
               CancellationToken ct) =>
    {
        var migrations = await migrationRepo.GetAllAsync();
        var nodes = await nodeRepo.GetAllAsync();
        string NodeName(int id) => nodes.FirstOrDefault(n => n.Id == id)?.Alias ?? id.ToString();

        static string Fmt(double seconds)
        {
            if (seconds <= 0) return "";
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}h {t.Minutes}m {t.Seconds}s"
                : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.Seconds}s";
        }

        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.Worksheets.Add("Resumen migraciones");

        var headers = new[]
        {
            "Migración", "Origen", "Destino", "Estado", "Verificación",
            "Total", "Pendientes", "En curso", "Migrados", "Fallos mig.",
            "Verificados", "Fallos verif.", "Reintentos",
            "Inst. origen", "Inst. destino",
            "T. migración (reloj)", "T. verificación (reloj)",
            "T. migración (acum.)", "T. verificación (acum.)",
            "Creada", "Migración iniciada", "Migración finalizada",
            "Verificación iniciada", "Verificación finalizada",
        };
        for (int c = 0; c < headers.Length; c++)
            ws.Cell(1, c + 1).Value = headers[c];

        var headerRange = ws.Range(1, 1, 1, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromArgb(0x1F, 0x4E, 0x78);
        headerRange.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
        headerRange.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
        headerRange.Style.Alignment.WrapText = true;

        int row = 2;
        long tTotal = 0, tPendientes = 0, tEnCurso = 0, tMig = 0, tFail = 0, tVer = 0, tVerFail = 0,
             tReintentos = 0, tSrcInst = 0, tTgtInst = 0;
        // Sumas de instancias y primeras/últimas fechas de TODAS las migraciones en una sola
        // consulta agregada (BD-4); antes se recorrían todos sus estudios uno a uno.
        var totals = await studyRepo.GetExportTotalsAsync(ct);
        foreach (var m in migrations)
        {
            var st = await studyRepo.GetStatsAsync(m.Id);
            var tot = totals.GetValueOrDefault(m.Id);
            long srcInst = tot?.SourceInstances ?? 0, tgtInst = tot?.TargetInstances ?? 0;
            DateTime? migStart = tot?.MigrationStart, migEnd = tot?.MigrationEnd,
                      verStart = tot?.VerificationStart, verEnd = tot?.VerificationEnd;

            static string D(DateTime? d) => d?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";

            int col = 1;
            ws.Cell(row, col++).Value = m.Name;
            ws.Cell(row, col++).Value = NodeName(m.OriginNodeId);
            ws.Cell(row, col++).Value = NodeName(m.DestNodeId);
            ws.Cell(row, col++).Value = m.Status;
            ws.Cell(row, col++).Value = m.VerificationStatus;
            ws.Cell(row, col++).Value = st.Total;
            ws.Cell(row, col++).Value = st.Pending + st.RetryPending;
            ws.Cell(row, col++).Value = st.Queued + st.Migrating;
            ws.Cell(row, col++).Value = st.Migrated + st.Verified + st.VerificationPending;
            ws.Cell(row, col++).Value = st.Failed;
            ws.Cell(row, col++).Value = st.Verified;
            ws.Cell(row, col++).Value = st.VerifyFailed;
            ws.Cell(row, col++).Value = st.RetryPending + st.VerifyRetryPending;
            ws.Cell(row, col++).Value = srcInst;
            ws.Cell(row, col++).Value = tgtInst;
            ws.Cell(row, col++).Value = Fmt(st.WallMigrationSeconds);
            ws.Cell(row, col++).Value = Fmt(st.WallVerificationSeconds);
            ws.Cell(row, col++).Value = Fmt(st.TotalMigrationSeconds);
            ws.Cell(row, col++).Value = Fmt(st.TotalVerificationSeconds);
            ws.Cell(row, col++).Value = m.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            ws.Cell(row, col++).Value = D(migStart);
            ws.Cell(row, col++).Value = D(migEnd);
            ws.Cell(row, col++).Value = D(verStart);
            ws.Cell(row, col++).Value = D(verEnd);

            tTotal += st.Total; tMig += st.Migrated + st.Verified + st.VerificationPending;
            tPendientes += st.Pending + st.RetryPending;
            tEnCurso += st.Queued + st.Migrating;
            tVer += st.Verified; tFail += st.Failed; tVerFail += st.VerifyFailed;
            tReintentos += st.RetryPending + st.VerifyRetryPending;
            tSrcInst += srcInst; tTgtInst += tgtInst;
            row++;
        }

        // Fila de totales (suma de Total, Pendientes, En curso, Migrados, Fallos mig.,
        // Verificados, Fallos verif., Reintentos, Inst. origen e Inst. destino)
        if (migrations.Count > 0)
        {
            ws.Cell(row, 1).Value = "TOTAL";
            ws.Cell(row, 6).Value = tTotal;
            ws.Cell(row, 7).Value = tPendientes;
            ws.Cell(row, 8).Value = tEnCurso;
            ws.Cell(row, 9).Value = tMig;
            ws.Cell(row, 10).Value = tFail;
            ws.Cell(row, 11).Value = tVer;
            ws.Cell(row, 12).Value = tVerFail;
            ws.Cell(row, 13).Value = tReintentos;
            ws.Cell(row, 14).Value = tSrcInst;
            ws.Cell(row, 15).Value = tTgtInst;

            var totalRange = ws.Range(row, 1, row, headers.Length);
            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromArgb(0xD9, 0xEA, 0xD3);
        }

        int lastRow = migrations.Count > 0 ? row : 1;

        // Formato numérico (#,##0) en contadores e instancias (cols F..O)
        if (lastRow >= 2)
            ws.Range(2, 6, lastRow, 15).Style.NumberFormat.Format = "#,##0";

        // Bordes finos y centrado vertical en toda la tabla
        var table = ws.Range(1, 1, lastRow, headers.Length);
        table.Style.Border.InsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
        table.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
        table.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;

        // Anchos de columna del maquetado (0 = ancho por defecto; I y K quedan a defecto)
        double[] widths = { 26, 17, 16, 12, 15, 8, 13, 11, 0, 14, 0, 16, 13, 15, 16,
                            23, 26, 23, 26, 19, 21, 23, 24, 26 };
        for (int c = 0; c < widths.Length; c++)
            if (widths[c] > 0) ws.Column(c + 1).Width = widths[c];

        ws.SheetView.FreezeRows(1);

        var filename = $"resumen_migraciones_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{filename}\"";
        ctx.Response.ContentType =
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        await ms.CopyToAsync(ctx.Response.Body, ct);
        return Results.Empty;
    }).RequireAuthorization(PendingPasswordChange.PasswordChangedPolicy);   // datos de paciente: sesión y contraseña ya cambiada

    // Composición del lote de una migración (pestaña Gráficas) a Excel, con las tartas como
    // gráficos nativos de Excel. Sale de MigrationComposition: no recorre los estudios.
    app.MapGet("/migrations/{id:int}/composicion.xlsx",
        async (int id, IMigrationRepository migrationRepo, IStudyRepository studyRepo) =>
    {
        var migration = await migrationRepo.GetByIdAsync(id);
        if (migration is null) return Results.NotFound();
        var rows = await studyRepo.GetCompositionAsync(id);
        if (rows.Count == 0)
        {
            // Sin composición guardada (migraciones anteriores a la pestaña): como la pestaña.
            await studyRepo.RecomputeCompositionAsync(id);
            rows = await studyRepo.GetCompositionAsync(id);
        }
        var bytes = DicomMigrator.Web.Services.CompositionExcel.Build(migration.Name, rows);
        var safeName = migration.Name;
        foreach (var c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
        // Results.File codifica bien el nombre (filename*) aunque lleve tildes o eñes.
        return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"composicion_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
    }).RequireAuthorization(PendingPasswordChange.PasswordChangedPolicy);

    // Estudios que el filtro deja fuera, con el motivo. Las reglas no van en la URL.
    app.MapGet("/discovery/{jobId:int}/excluidos.csv",
        async (int jobId, string? k, IDiscoveredStudyRepository studyRepo, HttpContext ctx, CancellationToken ct) =>
    {
        var rules = DicomMigrator.Web.Services.ExcludedCsvTokens.Find(k, jobId);
        if (rules is null) return Results.NotFound("La descarga ha caducado. Vuelve a pulsar «CSV de excluidos».");

        ctx.Response.ContentType = "text/csv; charset=utf-8";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"excluidos_{jobId}_{DateTime.Now:yyyyMMdd_HHmmss}.csv\"";
        await using var writer = new StreamWriter(ctx.Response.Body, new System.Text.UTF8Encoding(true));
        await writer.WriteLineAsync("StudyInstanceUID,PatientID,IssuerOfPatientID,PatientName,PatientBirthDate,PatientSex," +
            "AccessionNumber,StudyDate,StudyTime,Modalities,Series,Instances,StudyDescription,InstitutionName,RetrieveAETitle,Motivo");
        var n = 0;
        await foreach (var (s, reason) in studyRepo.StreamExcludedAsync(jobId, rules, ct))
        {
            await writer.WriteLineAsync(string.Join(',', new[]
            {
                CsvText.Field(s.StudyInstanceUid), CsvText.Field(s.PatientId), CsvText.Field(s.IssuerOfPatientId),
                CsvText.Field(s.PatientName), CsvText.Field(s.PatientBirthDate), CsvText.Field(s.PatientSex),
                CsvText.Field(s.AccessionNumber), CsvText.Field(s.StudyDate), CsvText.Field(s.StudyTime),
                CsvText.Field(s.ModalitiesInStudy),
                s.NumberOfStudyRelatedSeries?.ToString() ?? "", s.NumberOfStudyRelatedInstances?.ToString() ?? "",
                CsvText.Field(s.StudyDescription), CsvText.Field(s.InstitutionName), CsvText.Field(s.RetrieveAETitle),
                CsvText.Field(reason),
            }));
            if (++n % 500 == 0) await writer.FlushAsync(ct);
        }
        await writer.FlushAsync(ct);
        return Results.Empty;
    }).RequireAuthorization(PendingPasswordChange.PasswordChangedPolicy);

    app.MapGet("/discovery/{jobId:int}/export.csv",
        async (int jobId,
               IDiscoveryJobRepository jobRepo,
               IDiscoveredStudyRepository studyRepo,
               HttpContext ctx,
               CancellationToken ct) =>
    {
        var job = await jobRepo.GetByIdAsync(jobId);
        if (job is null) return Results.NotFound();

        // Sanitize filename — strip characters illegal on Windows/macOS
        var safeName = job.Name;
        foreach (var c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
        var filename = $"discovery_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

        ctx.Response.ContentType = "text/csv; charset=utf-8";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{filename}\"";

        // UTF-8 BOM so Excel opens it with the right encoding
        await ctx.Response.Body.WriteAsync(new byte[] { 0xEF, 0xBB, 0xBF }, ct);

        await using var writer = new StreamWriter(ctx.Response.Body,
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = false,
        };

        await writer.WriteLineAsync(
            "StudyInstanceUID,PatientID,IssuerOfPatientID,PatientName,PatientBirthDate,PatientSex," +
            "AccessionNumber,StudyDate,StudyTime," +
            "Modalities,Series,Instances,StudyDescription,InstitutionName,RetrieveAETitle,DiscoveryDate");

        int flushEvery = 0;
        await foreach (var s in studyRepo.StreamForExportAsync(
            new DiscoveredStudyFilter { DiscoveryJobId = jobId }, ct))
        {
            await writer.WriteLineAsync(string.Join(',', new[]
            {
                CsvField(s.StudyInstanceUid), CsvField(s.PatientId), CsvField(s.IssuerOfPatientId),
                CsvField(s.PatientName), CsvField(s.PatientBirthDate), CsvField(s.PatientSex),
                CsvField(s.AccessionNumber), CsvField(s.StudyDate), CsvField(s.StudyTime),
                CsvField(s.ModalitiesInStudy),
                s.NumberOfStudyRelatedSeries?.ToString() ?? "",
                s.NumberOfStudyRelatedInstances?.ToString() ?? "",
                CsvField(s.StudyDescription), CsvField(s.InstitutionName), CsvField(s.RetrieveAETitle),
                s.DiscoveryDate.ToString("yyyy-MM-dd HH:mm:ss"),
            }));
            // Flush every 500 rows so the client starts receiving immediately
            if (++flushEvery >= 500) { await writer.FlushAsync(ct); flushEvery = 0; }
        }
        await writer.FlushAsync(ct);
        return Results.Empty;

        // Escapado común y neutralización de fórmulas (SEC-8): ver CsvText.
        static string CsvField(string? v) => CsvText.Field(v);
    }).RequireAuthorization(PendingPasswordChange.PasswordChangedPolicy);   // datos de paciente: sesión y contraseña ya cambiada

    // Al cerrar la aplicación: primero cancelar los workers en curso para que el proceso
    // pueda terminar con agilidad (los estudios a medias se reanudan al reiniciar), y
    // luego refrescar estadísticas del planificador.
    app.Lifetime.ApplicationStopping.Register(() =>
    {
        // 1) Cancelar workers de migración y verificación de inmediato. Esto evita que el
        //    apagado se alargue esperando operaciones C-MOVE/QIDO en vuelo y supere el
        //    plazo que Windows concede al servicio (que provocaba OperationCanceledException).
        try { app.Services.GetRequiredService<IMigrationWorker>().CancelAllForShutdown(); }
        catch { /* el cierre nunca debe fallar aquí */ }
        try
        {
            // IVerificationService es Scoped (su estado de cancelación es static y
            // compartido), así que se resuelve dentro de un scope.
            using var vscope = app.Services.CreateScope();
            vscope.ServiceProvider.GetRequiredService<IVerificationService>().CancelAllForShutdown();
        }
        catch { /* idem */ }

        // 2) Mantenimiento ligero (no debe bloquear el cierre; si falla, se ignora).
        try
        {
            using var scope = app.Services.CreateScope();
            var maint = scope.ServiceProvider
                .GetRequiredService<DicomMigrator.Infrastructure.Data.DatabaseMaintenance>();
            maint.OptimizeAsync().GetAwaiter().GetResult();
        }
        catch { /* el cierre nunca debe fallar por mantenimiento */ }
    });

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "DicomMigrator terminó inesperadamente");
    // Código distinto de 0: el servicio de Windows lo trata como un fallo y aplica su
    // acción de recuperación (reiniciar). Con 0 parecía una parada normal (OPS-2).
    Environment.ExitCode = 1;
}
finally { Log.CloseAndFlush(); }
