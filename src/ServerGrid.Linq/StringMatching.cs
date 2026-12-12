using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid.Linq;

public enum StringMatchKind { Contains, StartsWith, EndsWith, Equals }

/// <summary>
/// Builds case-insensitive text comparisons. Pluggable because providers differ: LINQ-to-Objects wants
/// <see cref="StringComparison.OrdinalIgnoreCase"/>, databases want LIKE/ILIKE (see ServerGrid.EntityFrameworkCore).
/// </summary>
public interface IStringMatcher
{
    /// <summary>A boolean expression testing <paramref name="member"/> (never null here) against <paramref name="term"/>.</summary>
    Expression Build(Expression member, string term, StringMatchKind kind, Func<object, Type, Expression> parameter);
}

/// <summary>Ordinal, case-insensitive comparisons. For in-memory data.</summary>
public sealed class OrdinalIgnoreCaseMatcher : IStringMatcher
{
    public static OrdinalIgnoreCaseMatcher Instance { get; } = new();

    private static readonly MethodInfo ContainsCmp = typeof(string).GetMethod(nameof(string.Contains), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo StartsWithCmp = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo EndsWithCmp = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo EqualsCmp = typeof(string).GetMethod(nameof(string.Equals), [typeof(string), typeof(string), typeof(StringComparison)])!;

    public Expression Build(Expression member, string term, StringMatchKind kind, Func<object, Type, Expression> parameter)
    {
        var value = parameter(term, typeof(string));
        var cmp = Expression.Constant(StringComparison.OrdinalIgnoreCase);
        return kind switch
        {
            StringMatchKind.Contains => Expression.Call(member, ContainsCmp, value, cmp),
            StringMatchKind.StartsWith => Expression.Call(member, StartsWithCmp, value, cmp),
            StringMatchKind.EndsWith => Expression.Call(member, EndsWithCmp, value, cmp),
            _ => Expression.Call(EqualsCmp, member, value, cmp),
        };
    }
}

/// <summary>
/// Plain <c>string.Contains/StartsWith/EndsWith/==</c>, which every LINQ provider translates. Case sensitivity is
/// whatever the database collation gives. Prefer the EF Core LIKE matcher for real databases.
/// </summary>
public sealed class ProviderStringMatcher : IStringMatcher
{
    public static ProviderStringMatcher Instance { get; } = new();

    private static readonly MethodInfo Contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
    private static readonly MethodInfo StartsWith = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!;
    private static readonly MethodInfo EndsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string)])!;

    public Expression Build(Expression member, string term, StringMatchKind kind, Func<object, Type, Expression> parameter)
    {
        var value = parameter(term, typeof(string));
        return kind switch
        {
            StringMatchKind.Contains => Expression.Call(member, Contains, value),
            StringMatchKind.StartsWith => Expression.Call(member, StartsWith, value),
            StringMatchKind.EndsWith => Expression.Call(member, EndsWith, value),
            _ => Expression.Equal(member, value),
        };
    }
}
