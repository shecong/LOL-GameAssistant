using System.Net;

namespace LOL_GameApi;

internal static class LocalDashboardAccess
{
    public static bool IsAllowed(HttpContext http) =>
        IsLoopback(http.Connection.RemoteIpAddress) && IsLoopback(http.Connection.LocalIpAddress) &&
        IsLoopbackHost(http.Request.Host.Host) &&
        !http.Request.Headers.ContainsKey("Forwarded") &&
        !http.Request.Headers.ContainsKey("X-Forwarded-For") &&
        !http.Request.Headers.ContainsKey("X-Forwarded-Host") &&
        !http.Request.Headers.ContainsKey("X-Forwarded-Proto");

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host is "127.0.0.1" or "[::1]";

    private static bool IsLoopback(IPAddress? address) => address is not null &&
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
