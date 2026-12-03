// ══════════════════════════════════════════════════════════════════════════════
//  NotificationService.cs  (v230)
//  Encola eventos como correos (si están activados en la config de BD), los renderiza
//  a HTML y los envía por SMTP (MailKit) desde el outbox con reintentos y backoff.
//  Los correos NO incluyen datos de paciente: solo agregados e identificadores del
//  proceso (nombre de migración/job, conteos, estado).
//
//  Estilo (v230): cabecera con DEGRADADO por evento (con color sólido de reserva para
//  Outlook de escritorio), ICONO real de la app (las tres barras de MOVE) incrustado como imagen
//  vía Content-ID (cid:movemark) — no SVG ni data-URI, porque Gmail los elimina/bloquea —,
//  pastilla de estado y tarjetas de KPIs con los conteos del proceso.
// ══════════════════════════════════════════════════════════════════════════════
using System.Net;
using DicomMigrator.Core.Interfaces;
using DicomMigrator.Core.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace DicomMigrator.Infrastructure.Services.Notifications;

public class NotificationService(
    INotificationRepository repo,
    ILogger<NotificationService> logger) : INotificationService
{
    private const int MaxAttempts = 5;

    // Icono de la app (tres barras de MOVE, blanco) en PNG, incrustado por CID en cada correo.
    // Generado desde el mismo trazado SVG de MoveLogo.razor. ~1 KB.
    private const string MoveMarkPngB64 = "iVBORw0KGgoAAAANSUhEUgAAAIQAAACECAYAAABRRIOnAAADcUlEQVR42u2dT0tUURiHLzamgZgMAwaCqEQokxAiYtSihQvRWgwM4qJAGAkXxiQVzMJF0CJaCbUMikhwEVLQokWCiz5AH6Bli5YuXLRwcXsPc4JxRpn7d3He8zzw7J37+znn3nPeq0EAAAAAAAAAAAAAAACgkDAMe8RBT+wh8bNLUBRviQ/ELfGJJ27Zz2w+e5EiNH9L7nlUgG6aazHoaxnK4iNK0KG5JmXfyjBD8F2d8aUM04Qd2WntZSiJdYKOrLlWJc2FWCHk2K5oLcMI4SZ2RGMhlgg2sUsaC7FJsInd1LgTSbDpLGoqxCiBpnZU264koaazrKkQEwSa2glNhRgm0NQOaypEwbNj7TyOyQvanjSqBJvYqtbjbsL1/YaybdnYINzYbqhbLlpKMUXAsZ3SfgS+TMiRXfZhQKZXXCXsrppr1OvL1JQpRYXQz7XiTRnainGDU9DTp5rmmgSB36P4feK8WPO4CDV7DfoC6DgmvybOiTeVO2c/Ky/oAAAAAAAAAAAAAAAAAABA0HmEftnObT4Td8RdcU+x78RXdrjGHKtfpAXNIoyLz8UD8dBjv4hr4oCvRbggPqQIHe6bIRzfynDJLgsU4HyrPn0zvCZwSvG/EHWCjuyB6mlu+9dwCTqeu2qfQLhvYOloLcNVgk3sB42FqBFsKsdZLrDVirZC7BNqKuvaCkGo6WxQCFRdCJYMlgxuKrmp5LGTx042ptiYYtlg65rDLQ63OP7m+JsBGZYKRugoA0O2DNkyhs8YPi/q8KIOAAAAAAAAAAAAAAAAAAAEDh+lF8RZcd3OWvhsw0xfiZO+/sfh9+JxCGfxS9wWh7QXYcgWAaJxZAZzNH8r/CbjRHxVNbJn7xNYHtLxQ0Up5ENcEf+QZybsaSjEZ3LMlPsul+EO+WWO+bbtd7UQ38gvF9ZcLENJPCG7XPjuYiFWyS03TpxbNuQHfkluuTLrWiHYkcyXuxQC3L2xpBC5s+BaIRpkliuTrhVigcxy48jFx85+e3wL2fPR1Z3KN2SXC7ddLcSY+Jf8MuXQ9dPOp2SYGeaX67qGQVoOubJhXcvE1EDYnPiB5DzWNlNpnjrekmtsjp087o5RjMWwOWYO3flkbsyDwI93Mxbt9jaT2OGpY+2f4gsvX9hpe19jDMNCAAAAAAAAAAAAAAAAoJB/qDatQVWsBNQAAAAASUVORK5CYII=";
    private const string LogoCid = "movemark";

    // ── Encolar ────────────────────────────────────────────────────────────────
    public async Task RaiseAsync(string eventKind, string entityName,
        IReadOnlyList<(string Label, string Value)> facts,
        int? refId = null, string? refType = null,
        IReadOnlyList<(string Label, string Value)>? kpis = null,
        CancellationToken ct = default)
    {
        try
        {
            var s = await repo.GetSettingsAsync();
            if (!s.Enabled || !s.IsEventEnabled(eventKind)) return;

            var recipients = s.RecipientList();
            if (recipients.Count == 0) return;

            var (subject, body) = Render(eventKind, entityName, facts, kpis, s.BaseUrl, refType, refId);

            await repo.AddToOutboxAsync(new NotificationOutbox
            {
                EventKind  = eventKind,
                Recipients = string.Join(",", recipients),
                Subject    = subject,
                BodyHtml   = body,
            });
        }
        catch (Exception ex)
        {
            // Una notificación NUNCA debe tumbar el proceso que la origina.
            logger.LogWarning(ex, "No se pudo encolar la notificación {Kind} de '{Name}'.", eventKind, entityName);
        }
    }

    // ── Prueba manual (botón de la UI) ──────────────────────────────────────────
    public async Task<(bool ok, string? error)> SendTestAsync(CancellationToken ct = default)
    {
        var s = await repo.GetSettingsAsync();
        if (!s.IsSmtpUsable())
            return (false, "Configura al menos host SMTP, remitente y un destinatario.");

        var body = Wrap(
            headline: "Prueba de configuración",
            lead: "Si recibes este correo, las notificaciones de MOVE están bien configuradas.",
            gradient: "linear-gradient(135deg,#0077b6,#00b4d8)", solid: "#00b4d8",
            pill: "Prueba", link: null, cta: null, ctaTextColor: "#fff",
            kpis: [], facts: new (string, string)[] { ("Servidor", s.SmtpHost ?? "—"), ("Remitente", s.FromAddress ?? "—") });

        return await SendAsync(s, s.RecipientList(), "[MOVE] Correo de prueba", body, ct);
    }

    // ── Procesado del outbox (servicio de fondo) ────────────────────────────────
    public async Task ProcessOutboxAsync(CancellationToken ct = default)
    {
        var s = await repo.GetSettingsAsync();
        if (!s.Enabled || !s.IsSmtpUsable()) return;

        var pending = await repo.GetPendingAsync(MaxAttempts);
        var now = DateTime.UtcNow;

        foreach (var item in pending)
        {
            if (ct.IsCancellationRequested) break;

            // Backoff exponencial suave: no reintentar un fallido antes de tiempo.
            if (item.LastAttemptUtc is DateTime last)
            {
                var wait = TimeSpan.FromMinutes(Math.Min(item.Attempts, 10));
                if (now - last < wait) continue;
            }

            var to = item.Recipients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var (ok, error) = await SendAsync(s, to, item.Subject, item.BodyHtml, ct);

            if (ok)
                await repo.MarkSentAsync(item.Id);
            else
            {
                var attempts = item.Attempts + 1;
                await repo.MarkAttemptAsync(item.Id, attempts, error ?? "Error desconocido", giveUp: attempts >= MaxAttempts);
            }
        }
    }

    // ── Envío SMTP (MailKit) ────────────────────────────────────────────────────
    private async Task<(bool ok, string? error)> SendAsync(
        NotificationSettings s, IEnumerable<string> to, string subject, string bodyHtml, CancellationToken ct)
    {
        try
        {
            var msg = new MimeMessage();
            msg.From.Add(MailboxAddress.Parse(s.FromAddress!));   // no-null garantizado por IsSmtpUsable()
            foreach (var addr in to)
                msg.To.Add(MailboxAddress.Parse(addr));
            msg.Subject = subject;

            // El icono de la cabecera viaja como recurso incrustado (Content-ID); el HTML
            // lo referencia con src="cid:movemark". Fiable en Gmail/Outlook/Apple Mail.
            var builder = new BodyBuilder { HtmlBody = bodyHtml };
            try
            {
                var logo = builder.LinkedResources.Add("movemark.png", Convert.FromBase64String(MoveMarkPngB64));
                logo.ContentId = LogoCid;
            }
            catch (Exception lex) { logger.LogWarning(lex, "No se pudo incrustar el icono en el correo (se envía sin él)."); }
            msg.Body = builder.ToMessageBody();

            using var client = new SmtpClient();
            // MailKit comprueba por defecto la revocación del certificado (CRL/OCSP), que
            // exige salida a internet: en despliegues on-premise aislados el envío fallaría.
            // Se mantiene la validación de la cadena; solo se omite la revocación, igual que
            // en fo-dicom (DICOM TLS) y en el HttpClient de DICOMweb.
            client.CheckCertificateRevocation = false;
            var socketOption = s.SmtpUseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(s.SmtpHost, s.SmtpPort, socketOption, ct);
            if (!string.IsNullOrWhiteSpace(s.SmtpUser))
                await client.AuthenticateAsync(s.SmtpUser, s.SmtpPassword ?? string.Empty, ct);
            await client.SendAsync(msg, ct);
            await client.DisconnectAsync(true, ct);
            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fallo al enviar correo de notificación a través de {Host}.", s.SmtpHost);
            return (false, ex.Message);
        }
    }

    // ── Render ──────────────────────────────────────────────────────────────────
    private static (string subject, string body) Render(
        string kind, string entityName,
        IReadOnlyList<(string Label, string Value)> facts,
        IReadOnlyList<(string Label, string Value)>? kpis,
        string? baseUrl, string? refType, int? refId)
    {
        // El primer elemento (emoji) se descarta: los asuntos van sin icono, por
        // petición. Se conserva en las ramas para no reordenar la tabla.
        var (_, g1, g2, solid, headline, pill, cta) = kind switch
        {
            NotificationEvents.MigrationCompleted    => ("✅", "#0077b6", "#22c55e", "#22c55e", "Migración completada",             "Migración",     "Ver la migración"),
            NotificationEvents.MigrationFailed       => ("⛔", "#7f1d1d", "#ef4444", "#ef4444", "Migración finalizada con fallos",   "Con fallos",    "Revisar los fallos"),
            NotificationEvents.VerificationCompleted => ("🔎", "#0077b6", "#22c55e", "#22c55e", "Verificación completada",           "Verificación",  "Ver la migración"),
            NotificationEvents.VerificationFailed    => ("⛔", "#7f1d1d", "#ef4444", "#ef4444", "Verificación finalizada con fallos","Con fallos",    "Revisar los fallos"),
            NotificationEvents.AutoPaused            => ("⏸", "#92400e", "#f59e0b", "#f59e0b", "Proceso auto-pausado",              "Auto-pausado",  "Ver estado"),
            NotificationEvents.DiscoveryCompleted    => ("🔍", "#0077b6", "#00b4d8", "#00b4d8", "Descubrimiento completado",         "Descubrimiento","Abrir el descubrimiento"),
            NotificationEvents.DiscoveryFailed       => ("⛔", "#7f1d1d", "#ef4444", "#ef4444", "Descubrimiento con error",          "Con error",     "Abrir el descubrimiento"),
            NotificationEvents.CaptureFinished       => ("🧬", "#5b21b6", "#a78bfa", "#a78bfa", "Enumeración de UIDs terminada",     "Enumeración",   "Abrir el descubrimiento"),
            NotificationEvents.PopulateFinished      => ("📥", "#5b21b6", "#a78bfa", "#a78bfa", "Poblado desde inventario terminado","Poblado",       "Ver la migración"),
            _                                        => ("•", "#0077b6", "#00b4d8", "#0077b6", "Aviso",                             "Aviso",         "Abrir MOVE"),
        };

        var subject = $"[MOVE] {headline} — «{entityName}»";

        string? link = null;
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            var b = baseUrl!.TrimEnd('/');
            link = refType switch
            {
                "migration" => $"{b}/migraciones",
                "discovery" => $"{b}/discovery",
                _           => b,
            };
        }

        var gradient = $"linear-gradient(135deg,{g1},{g2})";
        var ctaTextColor = solid == "#f59e0b" ? "#3a2a06" : "#fff";

        var body = Wrap(headline, $"«{entityName}»", gradient, solid, pill,
            link, link is null ? null : cta, ctaTextColor,
            kpis ?? [], facts);
        return (subject, body);
    }

    /// <summary>Plantilla HTML común de los correos (tema claro, estilo del mock: cabecera en
    /// degradado con el icono de la app, pastilla de estado, tarjetas de KPIs y tabla de detalle).</summary>
    private static string Wrap(string headline, string lead, string gradient, string solid, string pill,
        string? link, string? cta, string ctaTextColor,
        IReadOnlyList<(string Label, string Value)> kpis,
        IReadOnlyList<(string Label, string Value)> facts)
    {
        const string mono = "'IBM Plex Mono',ui-monospace,Consolas,monospace";

        // Tarjetas de KPIs (una fila de celdas iguales; tabla para que Outlook la respete).
        var kpiBlock = "";
        if (kpis.Count > 0)
        {
            var cells = string.Concat(kpis.Select(k =>
                "<td valign=\"top\" style=\"padding:0 4px\">" +
                "<div style=\"background:#f4f7fb;border:1px solid #e2e8f0;border-radius:8px;padding:10px 6px;text-align:center\">" +
                $"<div style=\"font-size:10px;color:#64748b;text-transform:uppercase;letter-spacing:.05em\">{Html(k.Label)}</div>" +
                $"<div style=\"font-family:{mono};font-size:18px;font-weight:700;color:#1e2d42;margin-top:2px\">{Html(k.Value)}</div>" +
                "</div></td>"));
            kpiBlock = $"<table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin-bottom:16px\"><tr>{cells}</tr></table>";
        }

        // Tabla de detalle (label → valor).
        var rowsBlock = "";
        if (facts.Count > 0)
        {
            var rows = string.Concat(facts.Select(f =>
                $"<tr><td style=\"padding:5px 0;border-bottom:1px solid #eef2f7;color:#64748b;width:42%\">{Html(f.Label)}</td>" +
                $"<td style=\"padding:5px 0;border-bottom:1px solid #eef2f7;color:#334155\">{Html(f.Value)}</td></tr>"));
            rowsBlock = $"<table style=\"width:100%;border-collapse:collapse;font-size:12px;margin-bottom:16px\">{rows}</table>";
        }

        var button = (link is null || cta is null) ? "" :
            $"<a href=\"{Html(link)}\" style=\"display:inline-block;background:{solid};color:{ctaTextColor};" +
            $"text-decoration:none;font-weight:600;font-size:12px;padding:9px 16px;border-radius:7px\">{Html(cta)} →</a>";

        return $@"<!doctype html><html><body style=""margin:0;background:#eef2f7;font-family:Segoe UI,Arial,sans-serif"">
<div style=""max-width:600px;margin:0 auto;border:1px solid #cbd5e1;border-radius:12px;overflow:hidden"">
  <div style=""background:{solid};background:{gradient};padding:16px 20px"">
    <table width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>
      <td width=""34"" valign=""middle"">
        <div style=""width:34px;height:34px;border-radius:8px;background:rgba(255,255,255,.16);text-align:center;line-height:34px"">
          <img src=""cid:{LogoCid}"" width=""22"" height=""22"" alt=""move"" style=""vertical-align:middle;display:inline-block"" />
        </div>
      </td>
      <td valign=""middle"" style=""padding-left:12px"">
        <div style=""color:#fff;font-weight:700;font-size:15px;letter-spacing:-.02em"">move</div>
        <div style=""color:#fff;opacity:.85;font-size:10px;font-family:{mono}"">dicom data migrator</div>
      </td>
      <td align=""right"" valign=""middle"">
        <span style=""display:inline-block;padding:3px 10px;border-radius:99px;font-size:11px;font-weight:600;background:rgba(255,255,255,.2);color:#fff"">{Html(pill)}</span>
      </td>
    </tr></table>
  </div>
  <div style=""background:#fff;color:#1e2d42;padding:20px"">
    <h3 style=""margin:0 0 4px;font-size:16px"">{Html(headline)}</h3>
    <p style=""color:#5a6b82;font-size:12.5px;margin:0 0 16px"">{Html(lead)}</p>
    {kpiBlock}
    {rowsBlock}
    {button}
  </div>
  <div style=""background:#f4f7fb;color:#94a3b8;font-size:10px;padding:12px 20px;border-top:1px solid #e2e8f0"">
    Aviso automático de MOVE. No contiene datos de paciente. Configúralos o desactívalos en Configuración → Notificaciones.
  </div>
</div></body></html>";
    }

    private static string Html(string s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
