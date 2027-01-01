using System.Reflection;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;

namespace Zentriq.Api.Infrastructure;

/// <summary>
/// The optional device filter of a request: <c>deviceDepartment</c> and <c>deviceLocation</c> (ID or none), <c>deviceCategory</c> and
/// <c>deviceOs</c> (windows, linux, macos, or a system name). The names do not collide with the filters the lists already had.
/// A filter reveals attributes of devices, so it needs assets.view; the endpoint's own permission applies as well.
/// </summary>
public sealed record DeviceQuery(DeviceFilter Filter)
{
    public static readonly string[] Names = ["deviceDepartment", "deviceLocation", "deviceCategory", "deviceOs"];

    public static ValueTask<DeviceQuery?> BindAsync(HttpContext http, ParameterInfo _)
    {
        var q = http.Request.Query;
        if (DeviceFilter.Parse(q["deviceDepartment"], q["deviceLocation"], q["deviceCategory"], q["deviceOs"], out var filter) is { } why)
            throw new BadHttpRequestException(why);
        if (filter.Active && !http.User.HasClaim(ZentriqClaims.Permission, Permissions.AssetsView))
            throw new BadHttpRequestException("Filtering by device needs the permission to see the IT asset inventory.", StatusCodes.Status403Forbidden);
        return ValueTask.FromResult<DeviceQuery?>(new DeviceQuery(filter));
    }

    public static implicit operator DeviceFilter(DeviceQuery q) => q.Filter;
}
