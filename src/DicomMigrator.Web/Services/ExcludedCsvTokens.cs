using System.Collections.Concurrent;
using System.Security.Cryptography;
using DicomMigrator.Core.Models;

namespace DicomMigrator.Web.Services;

/// <summary>
/// Descargas del CSV de estudios excluidos. Las reglas pueden llevar datos de pacientes, así
/// que no van en la URL: la pantalla las guarda aquí y la URL solo lleva una clave al azar,
/// válida unos minutos.
/// </summary>
public static class ExcludedCsvTokens
{
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, (int JobId, InventoryFilter Rules, DateTime Expires)> _items = new();

    public static string Create(int jobId, InventoryFilter rules)
    {
        foreach (var kv in _items.Where(k => k.Value.Expires < DateTime.UtcNow)) _items.TryRemove(kv.Key, out _);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _items[key] = (jobId, rules.Clone(), DateTime.UtcNow + Life);
        return key;
    }

    public static InventoryFilter? Find(string? key, int jobId) =>
        key is not null && _items.TryGetValue(key, out var v) && v.JobId == jobId && v.Expires >= DateTime.UtcNow
            ? v.Rules : null;
}
