using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace CoopMarket.Services.Validation;

public static class UriValidationHelper
{
    private static readonly IPNetwork LoopbackIPv4Network = IPNetwork.Parse("127.0.0.0/8");

    private static readonly IPNetwork[] UnconditionallyBlockedIPv4Networks =
    [
        IPNetwork.Parse("0.0.0.0/8"),       // Unspecified / "this network"
        IPNetwork.Parse("169.254.0.0/16"),  // Link-local (including cloud metadata 169.254.169.254)
        IPNetwork.Parse("224.0.0.0/4"),     // Multicast
        IPNetwork.Parse("240.0.0.0/4"),     // Reserved and limited broadcast (255.255.255.255)
        IPNetwork.Parse("192.0.0.0/24")     // IETF protocol assignments
    ];

    private static readonly IPNetwork[] AllowlistOverridableIPv4Networks =
    [
        IPNetwork.Parse("10.0.0.0/8"),      // RFC 1918 private
        IPNetwork.Parse("172.16.0.0/12"),   // RFC 1918 private
        IPNetwork.Parse("192.168.0.0/16"),  // RFC 1918 private
        IPNetwork.Parse("100.64.0.0/10"),   // Carrier-Grade NAT / Shared Address Space (RFC 6598)
        IPNetwork.Parse("198.18.0.0/15")    // Network interconnect benchmarking (RFC 2544)
    ];

    private static readonly IPNetwork[] UnconditionallyBlockedIPv6Networks =
    [
        IPNetwork.Parse("::/128"),          // Unspecified (::)
        IPNetwork.Parse("fe80::/10"),       // Link-local
        IPNetwork.Parse("ff00::/8"),        // Multicast
        IPNetwork.Parse("2001::/32")        // Teredo
    ];

    private static readonly IPNetwork[] AllowlistOverridableIPv6Networks =
    [
        IPNetwork.Parse("fc00::/7"),        // Unique-local
        IPNetwork.Parse("fec0::/10")        // Deprecated site-local
    ];

    private static readonly byte[] Nat64Prefix = [0x00, 0x64, 0xFF, 0x9B];
    private static readonly byte[] SixToFourPrefix = [0x20, 0x02];

    public static bool IsValidHttpOrHttpsUri(string? uri, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        string trimmed = uri.Trim();
        if (trimmed.Length > maxLength)
            return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
            return false;

        return parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps;
    }

    public static bool IsValidBackChannelLogoutUri(
        string? uri,
        int maxLength,
        BackChannelLogoutPolicy? policy = null)
    {
        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;
        if (!TryParseAllowedLogoutUri(uri, maxLength, effectivePolicy, out Uri? parsed))
            return false;

        return IsAllowedLogoutHost(parsed.DnsSafeHost, effectivePolicy);
    }

    public static bool IsLocalhostHost(string? host)
    {
        string normalized = BackChannelLogoutPolicy.NormalizeHost(host);
        return string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedBackChannelLogoutIpAddress(
        IPAddress address,
        BackChannelLogoutPolicy? policy = null,
        string? host = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;
        bool isAllowlistedHost = effectivePolicy.IsHostAllowed(host) ||
                                 effectivePolicy.IsHostAllowed(address.ToString());

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
            return IsAllowedIPv4Address(address, effectivePolicy.AllowLoopback, isAllowlistedHost);

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return IsAllowedIPv6Address(address, effectivePolicy.AllowLoopback, isAllowlistedHost);

        return false;
    }

    public static bool TryNormalizeCorsOrigin(string? origin, int maxLength, out string normalizedOrigin)
    {
        normalizedOrigin = string.Empty;
        if (!IsValidHttpOrHttpsUri(origin, maxLength))
            return false;

        var parsed = new Uri(origin!.Trim(), UriKind.Absolute);
        if (!string.IsNullOrEmpty(parsed.UserInfo)
            || parsed.AbsolutePath != "/"
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment))
            return false;

        normalizedOrigin = parsed.GetLeftPart(UriPartial.Authority);
        return normalizedOrigin.Length <= maxLength;
    }

    private static bool TryParseAllowedLogoutUri(
        string? uri,
        int maxLength,
        BackChannelLogoutPolicy policy,
        [NotNullWhen(true)] out Uri? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        string trimmed = uri.Trim();
        if (trimmed.Length > maxLength || !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? candidate))
            return false;

        if (!IsAllowedLogoutScheme(candidate.Scheme, policy.RequireHttps))
            return false;

        if (!string.IsNullOrEmpty(candidate.UserInfo) || HasAuthorityUserInfoMarker(trimmed))
            return false;

        parsed = candidate;
        return true;
    }

    private static bool IsAllowedLogoutScheme(string scheme, bool requireHttps) =>
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        (!requireHttps && string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));

    private static bool IsAllowedLogoutHost(string dnsSafeHost, BackChannelLogoutPolicy policy)
    {
        string host = BackChannelLogoutPolicy.NormalizeHost(dnsSafeHost);
        if (host.Length == 0)
            return false;

        if (IsLocalhostHost(host))
            return policy.AllowLoopback || policy.IsHostAllowed(host);

        if (IPAddress.TryParse(host, out IPAddress? ipAddress))
            return IsAllowedBackChannelLogoutIpAddress(ipAddress, policy, host);

        return true;
    }

    private static bool HasAuthorityUserInfoMarker(string uri)
    {
        int schemeSeparator = uri.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0)
            return false;

        int authorityStart = schemeSeparator + 3;
        int authorityEnd = uri.IndexOfAny(['/', '?', '#'], authorityStart);
        ReadOnlySpan<char> authority = authorityEnd < 0
            ? uri.AsSpan(authorityStart)
            : uri.AsSpan(authorityStart, authorityEnd - authorityStart);

        return authority.Contains('@');
    }

    private static bool IsAllowedIPv4Address(IPAddress address, bool allowLoopback, bool isAllowlistedHost)
    {
        if (LoopbackIPv4Network.Contains(address))
            return allowLoopback || isAllowlistedHost;

        if (IsInAnyNetwork(address, UnconditionallyBlockedIPv4Networks))
            return false;

        if (IsInAnyNetwork(address, AllowlistOverridableIPv4Networks))
            return isAllowlistedHost;

        return true;
    }

    private static bool IsAllowedIPv6Address(IPAddress address, bool allowLoopback, bool isAllowlistedHost)
    {
        if (IPAddress.IsLoopback(address))
            return allowLoopback || isAllowlistedHost;

        if (IsInAnyNetwork(address, UnconditionallyBlockedIPv6Networks))
            return false;

        if (IsInAnyNetwork(address, AllowlistOverridableIPv6Networks))
            return isAllowlistedHost;

        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out _))
            return false;

        if (TryExtractEmbeddedIPv4(bytes, out IPAddress? embeddedIPv4))
            return IsAllowedIPv4Address(embeddedIPv4, allowLoopback, isAllowlistedHost);

        return true;
    }

    private static bool TryExtractEmbeddedIPv4(ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out IPAddress? ipv4)
    {
        // Deprecated IPv4-compatible IPv6 (::/96) and NAT64 well-known prefix (64:ff9b::/96).
        if (bytes[..12].IndexOfAnyExcept((byte)0) < 0 ||
            (bytes[..4].SequenceEqual(Nat64Prefix) && bytes[4..12].IndexOfAnyExcept((byte)0) < 0))
        {
            ipv4 = new IPAddress(bytes[12..16]);
            return true;
        }

        // 6to4 (2002::/16) embeds an IPv4 address in bytes 2..6.
        if (bytes[..2].SequenceEqual(SixToFourPrefix))
        {
            ipv4 = new IPAddress(bytes[2..6]);
            return true;
        }

        ipv4 = null;
        return false;
    }

    private static bool IsInAnyNetwork(IPAddress address, ReadOnlySpan<IPNetwork> networks)
    {
        foreach (IPNetwork network in networks)
        {
            if (network.Contains(address))
                return true;
        }

        return false;
    }
}