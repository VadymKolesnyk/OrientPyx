using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OrientPyx.DataAccess.Network.Discovery;

/// <summary>Enumerates this machine's usable IPv4 addresses (and their subnet broadcasts).</summary>
public static class LocalNetwork
{
    /// <summary>One IPv4 interface address with its subnet mask.</summary>
    public sealed record Address(IPAddress Ip, IPAddress Mask, string InterfaceName, bool HasGateway = false, bool IsVirtual = false)
    {
        /// <summary>True for an APIPA (169.254.x.x) address — "no DHCP answered", not a usable LAN.</summary>
        public bool IsLinkLocal => Ip.GetAddressBytes() is [169, 254, ..];

        /// <summary>The directed broadcast of this subnet (<c>ip | ~mask</c>).</summary>
        public IPAddress Broadcast
        {
            get
            {
                var ip = Ip.GetAddressBytes();
                var mask = Mask.GetAddressBytes();
                var result = new byte[4];
                for (var i = 0; i < 4; i++)
                    result[i] = (byte)(ip[i] | ~mask[i]);
                return new IPAddress(result);
            }
        }
    }

    // Adapters other computers of the hall cannot reach: virtual machines and VPNs. «Wi-Fi Direct Virtual Adapter» is
    // deliberately not here — it is the Windows mobile hotspot, which stations do connect to.
    private static readonly string[] VirtualMarkers =
        ["VirtualBox", "VMware", "vmnet", "vboxnet", "docker", "TAP-", "Wintun", "WireGuard", "OpenVPN", "utun", "VPN", "Tailscale", "ZeroTier"];

    /// <summary>
    /// The IPv4 addresses of every interface that is up and not loopback, the one stations most likely reach first
    /// (<see cref="Order"/>): the host's connection code carries only the first address.
    /// </summary>
    public static IReadOnlyList<Address> Addresses()
    {
        var result = new List<Address>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var properties = nic.GetIPProperties();
                var hasGateway = HasIPv4Gateway(properties);
                var isVirtual = IsVirtualAdapter(nic.Name, nic.Description, hasGateway);
                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    if (IPAddress.IsLoopback(unicast.Address))
                        continue;
                    var mask = unicast.IPv4Mask ?? IPAddress.Parse("255.255.255.0");
                    result.Add(new Address(unicast.Address, mask, nic.Name, hasGateway, isVirtual));
                }
            }
        }
        catch
        {
            // Enumeration can fail on exotic adapters; a partial list is still useful.
        }
        return Order(result);
    }

    /// <summary>Real adapters before virtual ones, those with a gateway (the hall's router) first; link-local last.</summary>
    internal static IReadOnlyList<Address> Order(IEnumerable<Address> addresses)
        => addresses
            .OrderBy(a => a.IsLinkLocal)
            .ThenBy(a => a.IsVirtual)
            .ThenByDescending(a => a.HasGateway)
            .ThenBy(a => a.Ip.ToString(), StringComparer.Ordinal)
            .ToList();

    /// <summary>True for an adapter of a virtual machine or a VPN. A Hyper-V switch with a gateway is an external one —
    /// it carries the computer's real LAN address — so only one without a gateway («Default Switch», WSL) counts.</summary>
    internal static bool IsVirtualAdapter(string name, string description, bool hasGateway)
    {
        bool Has(string marker) => name.Contains(marker, StringComparison.OrdinalIgnoreCase)
                                   || description.Contains(marker, StringComparison.OrdinalIgnoreCase);
        return VirtualMarkers.Any(Has) || (!hasGateway && (Has("vEthernet") || Has("Hyper-V")));
    }

    private static bool HasIPv4Gateway(IPInterfaceProperties properties)
    {
        try
        {
            return properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException)
        {
            return false;
        }
    }

    /// <summary>The usable (not link-local) addresses as strings, for display and for the discovery answer.</summary>
    public static IReadOnlyList<string> UsableAddressStrings()
        => Addresses().Where(a => !a.IsLinkLocal).Select(a => a.Ip.ToString()).ToList();
}
