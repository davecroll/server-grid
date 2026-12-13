using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace ServerGrid.EntityFrameworkCore;

/// <summary>
/// Case-insensitive text matching through SQL LIKE. The default lowers both sides (<c>lower(col) LIKE lower(pattern)</c>),
/// which works on every provider. A provider's own case-insensitive LIKE avoids lowering the column, e.g. Npgsql's ILIKE:
/// <c>options.UseLike((s, p, e) =&gt; EF.Functions.ILike(s, p, e))</c>.
/// Wildcards in user input are escaped with a backslash.
/// </summary>
public sealed class LikeStringMatcher : IStringMatcher
{
    private const string Escape = "\\";
    private readonly Expression<Func<string, string, string, bool>> _like;
    private readonly bool _lowerCase;

    public static LikeStringMatcher Default { get; } = new((s, p, e) => EF.Functions.Like(s.ToLower(), p, e), lowerCase: true);

    /// <param name="like">Template taking (column, pattern, escape character).</param>
    /// <param name="lowerCase">Lower-case the pattern (use when the template lowers the column instead of matching case-insensitively).</param>
    public LikeStringMatcher(Expression<Func<string, string, string, bool>> like, bool lowerCase = false)
    {
        _like = like;
        _lowerCase = lowerCase;
    }

    public Expression Build(Expression member, string term, StringMatchKind kind, Func<object, Type, Expression> parameter)
    {
        var escaped = term.Replace(Escape, Escape + Escape).Replace("%", Escape + "%").Replace("_", Escape + "_");
        if (_lowerCase) escaped = escaped.ToLowerInvariant();
        var pattern = kind switch
        {
            StringMatchKind.Contains => "%" + escaped + "%",
            StringMatchKind.StartsWith => escaped + "%",
            StringMatchKind.EndsWith => "%" + escaped,
            _ => escaped,
        };
        var body = ParameterRebinder.Rebind(_like, member, parameter(pattern, typeof(string)), Expression.Constant(Escape));
        return body;
    }

    private sealed class ParameterRebinder(IReadOnlyDictionary<ParameterExpression, Expression> map) : ExpressionVisitor
    {
        public static Expression Rebind(LambdaExpression template, params Expression[] arguments) =>
            new ParameterRebinder(template.Parameters.Zip(arguments).ToDictionary(p => p.First, p => p.Second)).Visit(template.Body);

        protected override Expression VisitParameter(ParameterExpression node) => map.TryGetValue(node, out var e) ? e : node;
    }
}
