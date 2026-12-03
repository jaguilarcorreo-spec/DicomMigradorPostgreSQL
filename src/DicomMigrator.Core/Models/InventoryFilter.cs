using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DicomMigrator.Core.Models;

// ══════════════════════════════════════════════════════════════════════════════
// FILTRO DE ESTUDIOS al crear una migración desde el inventario de un descubrimiento
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>Una regla: acción + campo + condición + valor.</summary>
public class InventoryRule
{
    public string Action { get; set; } = InventoryFilter.Exclude;
    public string Field  { get; set; } = "AccessionNumber";
    public string Op     { get; set; } = "starts";
    public string Value  { get; set; } = "";
}

/// <summary>
/// Conjunto de reglas. Un estudio entra en el lote si no coincide con NINGUNA regla «Excluir»
/// y, si hay reglas «Incluir», cumple todas o alguna según <see cref="MatchAll"/>. Excluir
/// manda siempre. Un campo vacío solo coincide con «está vacío».
/// Se guarda como JSON en Migrations.InventoryFilter: el poblado lo lee de ahí, también al
/// reanudarse tras un reinicio.
/// </summary>
public class InventoryFilter
{
    public const string Exclude = "exclude";
    public const string Include = "include";
    public const int MaxRules = 20;
    public const int MaxValueLength = 1000;

    public bool MatchAll { get; set; } = true;
    public List<InventoryRule> Rules { get; set; } = [];

    /// <summary>Recuentos al crear la migración (informativos).</summary>
    public int Total    { get; set; }
    public int Included { get; set; }

    public static readonly IReadOnlyList<(string Key, string Label)> Fields =
    [
        ("AccessionNumber", "AN"), ("PatientId", "PatientID"), ("IssuerOfPatientId", "Emisor PatientID"),
        ("PatientName", "Nombre del paciente"), ("PatientBirthDate", "Fecha de nacimiento"), ("PatientSex", "Sexo"),
        ("StudyInstanceUid", "StudyInstanceUID"), ("StudyDate", "Fecha de estudio"), ("StudyTime", "Hora de estudio"),
        ("ModalitiesInStudy", "Modalidades"), ("StudyDescription", "Descripción"), ("InstitutionName", "Institución"),
        ("RetrieveAETitle", "AE de recuperación"),
        ("NumberOfStudyRelatedSeries", "N.º de series"), ("NumberOfStudyRelatedInstances", "N.º de imágenes"),
    ];

    private static readonly (string Key, string Label)[] AllOps =
    [
        ("starts", "empieza por"), ("ends", "termina en"), ("contains", "contiene"), ("equals", "es igual a"),
        ("regex", "expresión regular"), ("gt", "mayor que"), ("lt", "menor que"), ("empty", "está vacío"),
    ];

    public static bool IsNumber(string field) => field is "NumberOfStudyRelatedSeries" or "NumberOfStudyRelatedInstances";
    public static bool IsDate(string field)   => field is "StudyDate" or "PatientBirthDate";

    /// <summary>Condiciones válidas para un campo.</summary>
    public static IEnumerable<(string Key, string Label)> OpsFor(string field) => AllOps.Where(o =>
        IsNumber(field) ? o.Key is "equals" or "gt" or "lt" or "empty"
                        : o.Key is not ("gt" or "lt") || IsDate(field));

    /// <summary>Valores de la regla: separados por comas, salvo en una expresión regular.</summary>
    public static List<string> Values(InventoryRule r) => r.Op == "regex"
        ? [r.Value]
        : r.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(v => IsDate(r.Field) ? Regex.Replace(v, "[-/]", "") : v).ToList();

    /// <summary>Error de la regla, o null si es válida. La sintaxis de las expresiones
    /// regulares la comprueba PostgreSQL al calcular.</summary>
    public static string? Validate(InventoryRule r)
    {
        if (r.Action is not (Exclude or Include)) return "acción desconocida";
        if (Fields.All(f => f.Key != r.Field)) return "campo desconocido";
        if (OpsFor(r.Field).All(o => o.Key != r.Op)) return "condición no válida para este campo";
        if (r.Op == "empty") return null;
        if (r.Value.Length > MaxValueLength) return $"el valor pasa de {MaxValueLength} caracteres";
        if (r.Value.Contains('\0')) return "el valor contiene un carácter no válido";
        if (string.IsNullOrWhiteSpace(r.Value) || Values(r).Count == 0) return "falta el valor";
        if (IsNumber(r.Field) && Values(r).Any(v => !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return "el valor debe ser un número";
        if (r.Op is "gt" or "lt" && Values(r).Count != 1) return "indica un solo valor";
        if (r.Op is "gt" or "lt" && IsDate(r.Field) && !Regex.IsMatch(Values(r)[0], @"^[0-9]{8}$"))
            return "la fecha debe ser AAAAMMDD o AAAA-MM-DD";
        return null;
    }

    /// <summary>Primer error del conjunto, o null.</summary>
    public string? Validate()
    {
        if (Rules.Count == 0) return "Añade al menos una regla o desmarca el filtro.";
        if (Rules.Count > MaxRules) return $"Como máximo {MaxRules} reglas.";
        for (var i = 0; i < Rules.Count; i++)
            if (Validate(Rules[i]) is string e) return $"Regla {i + 1}: {e}.";
        return null;
    }

    public static string Describe(InventoryRule r)
    {
        var f = Fields.FirstOrDefault(x => x.Key == r.Field).Label ?? r.Field;
        var o = AllOps.FirstOrDefault(x => x.Key == r.Op).Label ?? r.Op;
        return $"{(r.Action == Exclude ? "Excluir" : "Incluir")} · {f} {o}{(r.Op == "empty" ? "" : " " + r.Value)}";
    }

    /// <summary>Texto del motivo devuelto por la consulta: 0 = entra; i+1 = regla i;
    /// <see cref="NoIncludeReason"/> = no cumple ninguna regla «Incluir».</summary>
    public string DescribeReason(int reason) =>
        reason == NoIncludeReason ? "No cumple ninguna regla «Incluir»"
        : reason < 1 || reason > Rules.Count ? ""
        : (Rules[reason - 1].Action == Include ? "No cumple: " : "") + Describe(Rules[reason - 1]);

    public const int NoIncludeReason = 1000;

    public InventoryFilter Clone() => Parse(ToJson())!;
    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Lee el filtro guardado. Null si la migración no tiene. Un texto ilegible o con
    /// reglas no válidas LANZA: poblar sin filtro metería en el lote estudios descartados.</summary>
    public static InventoryFilter? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var f = JsonSerializer.Deserialize<InventoryFilter>(json)
            ?? throw new InvalidOperationException("El filtro de estudios guardado no se puede leer.");
        return f;
    }
}

/// <summary>Resultado de «Calcular»: qué entra y qué no.</summary>
public class InventoryPreview
{
    public int  Total       { get; set; }
    public int  Included    { get; set; }
    public long IncludedInstances { get; set; }
    public int  Excluded => Total - Included;
    /// <summary>Estudios que coinciden con cada regla por sí sola (mismo orden).</summary>
    public List<int> RuleMatches { get; set; } = [];
    public List<DiscoveredStudy> SampleIn { get; set; } = [];
    public List<(DiscoveredStudy Study, string Reason)> SampleOut { get; set; } = [];
    public string? DateFrom { get; set; }
    public string? DateTo   { get; set; }
}
