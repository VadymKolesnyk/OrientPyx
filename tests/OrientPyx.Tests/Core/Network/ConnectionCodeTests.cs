using System.Net;
using OrientPyx.DataAccess.Network.Discovery;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Tests.Core.Network;

/// <summary>The spoken connection code and the choice of the host address it carries.</summary>
public sealed class ConnectionCodeTests
{
    [Theory]
    [InlineData("7E4L-J25G-QSJ8")]
    [InlineData("7e4l j25g qsj8")]
    [InlineData("7E4LJ25GQSJ8")]
    public void Decode_CodeWithL_IsRead(string code)
    {
        var decoded = ConnectionCode.Decode(code);

        Assert.NotNull(decoded);
        Assert.Equal("172.20.160.1", decoded.Value.Address.ToString());
        Assert.Equal(47832, decoded.Value.Port);
    }

    [Fact]
    public void EveryAddressOfTheUsualNetworks_RoundTrips()
    {
        string[] networks = ["192.168.0", "192.168.1", "192.168.43", "192.168.137", "172.20.10", "10.0.0"];
        foreach (var network in networks)
        {
            for (var last = 1; last < 255; last++)
            {
                foreach (var port in new[] { 47832, 47852 })
                {
                    var ip = IPAddress.Parse($"{network}.{last}");
                    var code = ConnectionCode.Encode(ip, port);
                    Assert.True(ConnectionCode.Decode(code) is { } decoded && decoded.Address.Equals(ip) && decoded.Port == port,
                        $"{ip}:{port} → {code}");
                }
            }
        }
    }

    [Theory]
    [InlineData("7E4L-J25G-QSJ9")] // a wrong checksum
    [InlineData("7E4I-J25G-QSJ8")] // I is not in the alphabet
    [InlineData("7E41-J25G-QSJ8")]
    [InlineData("7E4L-J25G")]
    [InlineData("")]
    [InlineData(null)]
    public void Decode_WrongCode_IsNull(string? code) => Assert.Null(ConnectionCode.Decode(code));

    [Theory]
    [InlineData("7E4L-J25G-QSJ8", false)]
    [InlineData("7E4L-J25G-QSJ9", true)]
    [InlineData("7E41-J25G-QSJ8", true)]
    [InlineData("7E4L-J25G", false)] // still being typed
    [InlineData("192.168.1.152:47832", false)]
    [InlineData("", false)]
    public void InvalidCodeHint_OnlyForAWholeWrongCode(string text, bool expected)
        => Assert.Equal(expected, NetworkViewModel.IsInvalidCode(text, c => ConnectionCode.Decode(c)?.ToString()));

    [Fact]
    public void Order_WiFiWithTheRouterBeforeVirtualAdapters()
    {
        // The host of the 2026-12-26 report: the code carried the Hyper-V address, which no station can reach.
        var ordered = LocalNetwork.Order(
        [
            Nic("172.20.160.1", "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter"),
            Nic("192.168.56.1", "Ethernet 2", "VirtualBox Host-Only Ethernet Adapter"),
            Nic("169.254.3.4", "Ethernet 4", "Realtek PCIe GbE Family Controller"),
            Nic("10.8.0.2", "OpenVPN", "TAP-Windows Adapter V9", gateway: true),
            Nic("192.168.100.1", "Ethernet 3", "Realtek USB GbE Family Controller"),
            Nic("192.168.1.152", "Wi-Fi", "Intel(R) Wi-Fi 6 AX201", gateway: true),
        ]);

        Assert.Equal(
            ["192.168.1.152", "192.168.100.1", "10.8.0.2", "172.20.160.1", "192.168.56.1", "169.254.3.4"],
            ordered.Select(a => a.Ip.ToString()));
    }

    [Theory]
    [InlineData("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", false, true)]
    [InlineData("vEthernet (External)", "Hyper-V Virtual Ethernet Adapter", true, false)] // carries the real LAN address
    [InlineData("Local Area Connection* 2", "Microsoft Wi-Fi Direct Virtual Adapter", false, false)] // the mobile hotspot
    [InlineData("Wi-Fi", "Intel(R) Wi-Fi 6 AX201", true, false)]
    [InlineData("en0", "en0", true, false)]
    [InlineData("utun3", "utun3", true, true)]
    public void VirtualAdapters_AreRecognised(string name, string description, bool gateway, bool expected)
        => Assert.Equal(expected, LocalNetwork.IsVirtualAdapter(name, description, gateway));

    private static LocalNetwork.Address Nic(string ip, string name, string description, bool gateway = false)
        => new(IPAddress.Parse(ip), IPAddress.Parse("255.255.255.0"), name, gateway,
            LocalNetwork.IsVirtualAdapter(name, description, gateway));
}
