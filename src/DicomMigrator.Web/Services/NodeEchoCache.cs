using System.Collections.Concurrent;
using DicomMigrator.Core.Models;

namespace DicomMigrator.Web.Services;

/// <summary>
/// Último C-ECHO de cada nodo, para que la pantalla Nodos DICOM (mapa y tabla) muestre el
/// estado de las conexiones sin tener que volver a probarlas cada vez que se entra.
///
/// Vive en memoria (singleton): se comparte entre usuarios y pestañas, y un reinicio del
/// servicio lo vacía (los nodos vuelven a «sin probar»). No se guarda en la base de datos.
/// </summary>
public sealed class NodeEchoCache
{
    public sealed record Entry(bool Success, long DurationMs, string? Error, DateTime At);

    private readonly ConcurrentDictionary<int, Entry> _last = new();

    public Entry? Get(int nodeId) => _last.TryGetValue(nodeId, out var e) ? e : null;

    public void Set(int nodeId, EchoResult r) =>
        _last[nodeId] = new Entry(r.Success, r.DurationMs, r.ErrorMessage?.Split('\n')[0], DateTime.UtcNow);

    /// <summary>Al borrar o cambiar la dirección de un nodo, su resultado anterior ya no vale.</summary>
    public void Forget(int nodeId) => _last.TryRemove(nodeId, out _);
}
