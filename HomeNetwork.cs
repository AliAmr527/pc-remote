using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

record HomeNetwork(IPAddress Address, IPAddress Mask, string? Mac)
{
    public static IReadOnlyList<HomeNetwork> Find() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
            adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
        .Select(adapter => new { Properties = adapter.GetIPProperties(), Adapter = adapter })
        .Where(entry => entry.Properties.GatewayAddresses.Any(gateway =>
            gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
        .SelectMany(entry => entry.Properties.UnicastAddresses
            .Where(info => info.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(info.Address))
            .Select(info => new HomeNetwork(info.Address, info.IPv4Mask,
                entry.Adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                    ? string.Join(":", entry.Adapter.GetPhysicalAddress().GetAddressBytes().Select(part => part.ToString("X2")))
                    : null)))
        .DistinctBy(network => network.Address)
        .ToArray();

    public IPAddress Broadcast => new(Address.GetAddressBytes().Zip(Mask.GetAddressBytes(),
        (address, mask) => (byte)(address | ~mask)).ToArray());

    public bool Contains(IPAddress remote)
    {
        if (!IsPrivate(remote)) return false;

        var mask = Mask.GetAddressBytes();
        var local = Address.GetAddressBytes();
        var client = remote.GetAddressBytes();
        for (var index = 0; index < mask.Length; index++)
        {
            if ((local[index] & mask[index]) != (client[index] & mask[index]))
                return false;
        }
        return true;
    }

    private static bool IsPrivate(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];
}
