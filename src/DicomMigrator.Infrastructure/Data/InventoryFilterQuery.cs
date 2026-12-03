using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using DicomMigrator.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DicomMigrator.Infrastructure.Data;

/// <summary>
/// Traduce un <see cref="InventoryFilter"/> a expresiones que EF convierte en SQL. La vista
/// previa, el CSV de excluidos y el poblado usan las MISMAS expresiones, así que no pueden
/// discrepar. Los valores viajan siempre como parámetros.
/// </summary>
public static class InventoryFilterQuery
{
    private static readonly ParameterExpression S = Expression.Parameter(typeof(DiscoveredStudy), "s");

    public static Expression<Func<DiscoveredStudy, bool>> Matches(InventoryRule r) =>
        Expression.Lambda<Func<DiscoveredStudy, bool>>(Body(r), S);

    /// <summary>El estudio entra en el lote.</summary>
    public static Expression<Func<DiscoveredStudy, bool>> Admits(InventoryFilter f) =>
        Expression.Lambda<Func<DiscoveredStudy, bool>>(
            Expression.Equal(ReasonBody(f), Expression.Constant(0)), S);

    /// <summary>El estudio queda fuera.</summary>
    public static Expression<Func<DiscoveredStudy, bool>> Rejects(InventoryFilter f) =>
        Expression.Lambda<Func<DiscoveredStudy, bool>>(
            Expression.NotEqual(ReasonBody(f), Expression.Constant(0)), S);

    public sealed class Row
    {
        public DiscoveredStudy Study { get; set; } = null!;
        public int Reason { get; set; }
    }

    /// <summary>El estudio con su motivo (ver <see cref="ReasonBody"/>).</summary>
    public static Expression<Func<DiscoveredStudy, Row>> WithReason(InventoryFilter f) =>
        Expression.Lambda<Func<DiscoveredStudy, Row>>(Expression.MemberInit(Expression.New(typeof(Row)),
            Expression.Bind(typeof(Row).GetProperty(nameof(Row.Study))!, S),
            Expression.Bind(typeof(Row).GetProperty(nameof(Row.Reason))!, ReasonBody(f))), S);

    /// <summary>0 = entra; i+1 = lo descarta la regla i (la primera que aplica);
    /// <see cref="InventoryFilter.NoIncludeReason"/> = no cumple ninguna «Incluir».</summary>
    private static Expression ReasonBody(InventoryFilter f)
    {
        if (f.Validate() is string error) throw new InvalidOperationException("Filtro de estudios no válido. " + error);
        var rules = f.Rules.Select((r, i) => (r, code: i + 1)).ToList();
        var inc   = rules.Where(x => x.r.Action == InventoryFilter.Include).ToList();

        Expression result = Expression.Constant(0);
        if (inc.Count > 0 && f.MatchAll)
            foreach (var (r, code) in Enumerable.Reverse(inc))
                result = Expression.Condition(Body(r), result, Expression.Constant(code));
        else if (inc.Count > 0)
            result = Expression.Condition(inc.Select(x => Body(x.r)).Aggregate(Expression.OrElse),
                Expression.Constant(0), Expression.Constant(InventoryFilter.NoIncludeReason));

        foreach (var (r, code) in rules.Where(x => x.r.Action == InventoryFilter.Exclude).Reverse())
            result = Expression.Condition(Body(r), Expression.Constant(code), result);
        return result;
    }

    private static Expression Body(InventoryRule r)
    {
        var field = Expression.Property(S, r.Field);   // campo ya validado contra la lista cerrada
        if (InventoryFilter.IsNumber(r.Field)) return NumberBody(r, field);

        // Campo vacío o solo espacios: únicamente coincide con «está vacío». El coalesce evita
        // el tercer valor lógico de SQL (NULL) en las combinaciones.
        Expression text = Inline((string? x) => (x ?? "").Trim(), field);
        if (r.Op == "empty") return Inline((string x) => x == "", text);

        var any = InventoryFilter.Values(r).Select(v => Inline(TextTest(r, v), text)).Aggregate(Expression.OrElse);
        return Expression.AndAlso(Inline((string x) => x != "", text), any);
    }

    private static Expression<Func<string, bool>> TextTest(InventoryRule r, string v)
    {
        if (r.Op == "regex") return x => Regex.IsMatch(x, v, RegexOptions.IgnoreCase);
        if (r.Op == "gt")    return x => string.Compare(x, v) > 0;
        if (r.Op == "lt")    return x => string.Compare(x, v) < 0;

        // Modalidades: varios valores en un campo (CT\SR); se compara cada uno.
        if (r.Field == "ModalitiesInStudy" && r.Op != "contains")
        {
            var start = r.Op is "starts" or "equals" ? @"(^|[\\/,])\s*" : "";
            var end   = r.Op is "ends"   or "equals" ? @"\s*($|[\\/,])" : "";
            var rx    = start + Regex.Replace(v, @"[^\p{L}\p{N}]", m => @"\" + m.Value) + end;
            return x => Regex.IsMatch(x, rx, RegexOptions.IgnoreCase);
        }

        var lit = v.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        var pat = r.Op switch
        {
            "starts"   => lit + "%",
            "ends"     => "%" + lit,
            "contains" => "%" + lit + "%",
            _          => lit,
        };
        return x => EF.Functions.ILike(x, pat, @"\");
    }

    private static Expression NumberBody(InventoryRule r, Expression field)
    {
        if (r.Op == "empty") return Inline((int? x) => x == null, field);
        var nums = InventoryFilter.Values(r).Select(v => int.Parse(v, NumberStyles.None, CultureInfo.InvariantCulture)).ToList();
        var n = nums[0];
        Expression<Func<int?, bool>> test = r.Op switch
        {
            "gt" => x => x != null && x.Value > n,
            "lt" => x => x != null && x.Value < n,
            _    => x => x != null && nums.Contains(x.Value),
        };
        return Inline(test, field);
    }

    /// <summary>Cuerpo de <paramref name="f"/> con su parámetro sustituido por <paramref name="arg"/>.</summary>
    private static Expression Inline<TIn, TOut>(Expression<Func<TIn, TOut>> f, Expression arg) =>
        new Swap(f.Parameters[0], arg).Visit(f.Body);

    private sealed class Swap(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
