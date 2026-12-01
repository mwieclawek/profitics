using System.Data;
using System.Globalization;
using Dapper;

namespace Profitics.Infrastructure.Analytics;

/// <summary>
/// Dapper type handler mapping <see cref="DateOnly"/> values to and from SQL Server <c>DATE</c> columns.
/// </summary>
public sealed class SqlDateOnlyTypeHandler : SqlMapper.TypeHandler<DateOnly>
{
    public static void Register()
    {
        if (!SqlMapper.HasTypeHandler(typeof(DateOnly)))
        {
            SqlMapper.AddTypeHandler(new SqlDateOnlyTypeHandler());
        }
    }

    public override void SetValue(IDbDataParameter parameter, DateOnly value)
    {
        ArgumentNullException.ThrowIfNull(parameter);

        parameter.DbType = DbType.Date;
        parameter.Value = value.ToDateTime(TimeOnly.MinValue);
    }

    public override DateOnly Parse(object value) => value switch
    {
        DateOnly dateOnly => dateOnly,
        DateTime dateTime => DateOnly.FromDateTime(dateTime),
        DateTimeOffset dateTimeOffset => DateOnly.FromDateTime(dateTimeOffset.DateTime),
        string text when DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) => parsed,
        _ => throw new DataException($"Cannot convert value of type '{value.GetType().FullName}' to DateOnly.")
    };
}
