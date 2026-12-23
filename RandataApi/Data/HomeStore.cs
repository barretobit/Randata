using Dapper;
using RandataApi.Models;

namespace RandataApi.Data;

/// <summary>The homes, visits, links and users tables. Updates change only the fields that are not null.</summary>
public sealed class HomeStore(Database database)
{
    private const string HomeColumns =
        """
        id, user_id, title, street, zip, city, canton, price, size, rooms, built, renovated, house_type, floor, url,
        main_image, status, notes, realtor_name, realtor_phone, realtor_email, garage, garage_included, garage_price, updated_at
        """;

    public async Task<HomeUser?> GetUserAsync(string user)
    {
        await using var connection = await database.OpenAsync();
        return await connection.QuerySingleOrDefaultAsync<HomeUser>(
            "SELECT id, pass, combined_income FROM users WHERE user = @user", new { user });
    }

    // ---- Homes

    /// <summary>The homes of one user, last changed first.</summary>
    public async Task<List<Home>> GetHomesAsync(long userId)
    {
        await using var connection = await database.OpenAsync();
        var homes = await connection.QueryAsync<Home>(
            $"SELECT {HomeColumns} FROM homes WHERE user_id = @userId ORDER BY updated_at DESC", new { userId });
        return homes.AsList();
    }

    public async Task<Home?> GetHomeAsync(long homeId)
    {
        await using var connection = await database.OpenAsync();
        return await connection.QuerySingleOrDefaultAsync<Home>(
            $"SELECT {HomeColumns} FROM homes WHERE id = @homeId", new { homeId });
    }

    /// <summary>Adds a home and returns its id.</summary>
    public async Task<long> AddHomeAsync(NewHome home)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO homes (user_id, title, street, zip, city, canton, price, size, rooms, built, renovated, house_type,
                               floor, url, main_image, status, notes, realtor_name, realtor_phone, realtor_email,
                               garage, garage_included, garage_price)
            VALUES (@UserId, @Title, @Street, @Zip, @City, @Canton, @Price, @Size, @Rooms, @Built, @Renovated, @HouseType,
                    @Floor, @Url, @MainImage, @Status, @Notes, @RealtorName, @RealtorPhone, @RealtorEmail,
                    @Garage, COALESCE(@GarageIncluded, 0), @GaragePrice);
            SELECT LAST_INSERT_ID();
            """,
            home);
    }

    public async Task UpdateHomeAsync(long homeId, HomeFields fields)
    {
        await using var connection = await database.OpenAsync();
        var parameters = new DynamicParameters(fields);
        parameters.Add("homeId", homeId);
        await connection.ExecuteAsync(
            """
            UPDATE homes SET
                title = COALESCE(@Title, title), street = COALESCE(@Street, street), zip = COALESCE(@Zip, zip),
                city = COALESCE(@City, city), canton = COALESCE(@Canton, canton), price = COALESCE(@Price, price),
                size = COALESCE(@Size, size), rooms = COALESCE(@Rooms, rooms), built = COALESCE(@Built, built),
                renovated = COALESCE(@Renovated, renovated), house_type = COALESCE(@HouseType, house_type),
                floor = COALESCE(@Floor, floor), url = COALESCE(@Url, url), main_image = COALESCE(@MainImage, main_image),
                status = COALESCE(@Status, status), notes = COALESCE(@Notes, notes),
                realtor_name = COALESCE(@RealtorName, realtor_name), realtor_phone = COALESCE(@RealtorPhone, realtor_phone),
                realtor_email = COALESCE(@RealtorEmail, realtor_email), garage = COALESCE(@Garage, garage),
                garage_included = COALESCE(@GarageIncluded, garage_included), garage_price = COALESCE(@GaragePrice, garage_price)
            WHERE id = @homeId
            """,
            parameters);
    }

    /// <summary>Deletes a home. The database deletes its visits and links with it.</summary>
    public Task<bool> DeleteHomeAsync(long homeId) =>
        ChangeRowAsync("DELETE FROM homes WHERE id = @homeId", new { homeId });

    // ---- Visits

    /// <summary>The visits of one home, latest first, the ones without a date last.</summary>
    public async Task<List<Visit>> GetVisitsAsync(long homeId)
    {
        await using var connection = await database.OpenAsync();
        var visits = await connection.QueryAsync<Visit>(
            "SELECT id, home_id, date, time FROM visits WHERE home_id = @homeId ORDER BY date IS NULL, date DESC, time DESC",
            new { homeId });
        return visits.AsList();
    }

    /// <summary>Adds a visit and returns its id.</summary>
    public async Task<long> AddVisitAsync(long homeId, VisitFields visit)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<long>(
            "INSERT INTO visits (home_id, date, time) VALUES (@homeId, NULLIF(@Date, ''), NULLIF(@Time, '')); SELECT LAST_INSERT_ID();",
            new { homeId, visit.Date, visit.Time });
    }

    public Task<bool> UpdateVisitAsync(long homeId, long visitId, VisitFields visit) =>
        ChangeRowAsync(
            "UPDATE visits SET date = COALESCE(@Date, date), time = COALESCE(@Time, time) WHERE id = @visitId AND home_id = @homeId",
            new { homeId, visitId, visit.Date, visit.Time });

    public Task<bool> DeleteVisitAsync(long homeId, long visitId) =>
        ChangeRowAsync("DELETE FROM visits WHERE id = @visitId AND home_id = @homeId", new { homeId, visitId });

    // ---- Links

    /// <summary>The links of one home, in the order they were added.</summary>
    public async Task<List<Link>> GetLinksAsync(long homeId)
    {
        await using var connection = await database.OpenAsync();
        var links = await connection.QueryAsync<Link>(
            "SELECT id, home_id, title, url FROM links WHERE home_id = @homeId ORDER BY id", new { homeId });
        return links.AsList();
    }

    /// <summary>Adds a link and returns its id.</summary>
    public async Task<long> AddLinkAsync(long homeId, LinkFields link)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteScalarAsync<long>(
            "INSERT INTO links (home_id, title, url) VALUES (@homeId, NULLIF(@Title, ''), NULLIF(@Url, '')); SELECT LAST_INSERT_ID();",
            new { homeId, link.Title, link.Url });
    }

    public Task<bool> UpdateLinkAsync(long homeId, long linkId, LinkFields link) =>
        ChangeRowAsync(
            "UPDATE links SET title = COALESCE(@Title, title), url = COALESCE(@Url, url) WHERE id = @linkId AND home_id = @homeId",
            new { homeId, linkId, link.Title, link.Url });

    public Task<bool> DeleteLinkAsync(long homeId, long linkId) =>
        ChangeRowAsync("DELETE FROM links WHERE id = @linkId AND home_id = @homeId", new { homeId, linkId });

    /// <summary>Runs an UPDATE or DELETE of one row. Returns false when the row does not exist.</summary>
    private async Task<bool> ChangeRowAsync(string sql, object parameters)
    {
        await using var connection = await database.OpenAsync();
        return await connection.ExecuteAsync(sql, parameters) > 0;
    }
}
