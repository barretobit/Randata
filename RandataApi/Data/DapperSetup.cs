using System.Data;
using Dapper;

namespace RandataApi.Data;

public static class DapperSetup
{
    public static void Configure()
    {
        // The database names its columns like asset_type, the models like AssetType.
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.AddTypeHandler(new DateOnlyHandler());
    }

    // DATE columns arrive as a DateTime at midnight.
    private sealed class DateOnlyHandler : SqlMapper.TypeHandler<DateOnly>
    {
        public override DateOnly Parse(object value) => DateOnly.FromDateTime((DateTime)value);

        public override void SetValue(IDbDataParameter parameter, DateOnly value) => parameter.Value = value;
    }
}
