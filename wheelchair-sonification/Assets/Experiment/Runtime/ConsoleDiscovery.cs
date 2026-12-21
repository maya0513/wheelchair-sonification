using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace WheelchairSonification.Runtime
{
    // Finds the operator console on the same Wi-Fi by UDP: broadcast plus a
    // unicast query to every host in the local /24, because some access
    // points drop broadcast between wireless clients. The
    // console answers by unicast to the query sender, so receiving the reply
    // needs no multicast lock. Discovery only yields an address; the pairing
    // approval still gates the HTTP channel, and no command is accepted here.
    public static class ConsoleDiscovery
    {
        public const int DiscoveryPort = 8766;
        public const string QueryMagic = "wheelchair-sonification/discover/1";
        public const string ReplyMagic = "wheelchair-sonification/console/1";

        public static string BuildQuery(string nonce) => QueryMagic + " " + nonce;

        public static string NewNonce()
        {
            byte[] bytes = new byte[8];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        public static bool TryParseReply(
            string text,
            string nonce,
            string sourceAddress,
            out string endpoint
        )
        {
            endpoint = null;
            if (text == null || !AndroidLanGateway.PrivateV4(sourceAddress))
                return false;
            var parts = text.Trim().Split(' ');
            if (parts.Length != 3 || parts[0] != ReplyMagic || parts[1] != nonce)
                return false;
            if (!int.TryParse(parts[2], out int port) || port < 1 || port > 65535)
                return false;
            endpoint = "http://" + sourceAddress + ":" + port;
            return true;
        }

        public static string DirectedBroadcast(string address, int prefixLength)
        {
            if (
                !IPAddress.TryParse(address, out var ip)
                || ip.AddressFamily != AddressFamily.InterNetwork
                || prefixLength < 0
                || prefixLength > 32
            )
                return null;
            var bytes = ip.GetAddressBytes();
            for (int i = 0; i < 4; i++)
            {
                int bits = prefixLength - i * 8;
                byte mask =
                    bits >= 8 ? (byte)0xFF : bits <= 0 ? (byte)0 : (byte)(0xFF << (8 - bits));
                bytes[i] = (byte)(bytes[i] | ~mask);
            }
            return new IPAddress(bytes).ToString();
        }

        // Discovery wins over the gateway guess so the lab Wi-Fi works; the
        // gateway remains as a fallback for the PC hotspot, where the console
        // is the gateway itself.
        public static string ChooseEndpoint(
            string endpointOverride,
            string discovered,
            string gateway
        ) => endpointOverride ?? discovered ?? gateway;

        // Every host in the /24 around a local address, excluding the
        // address itself and the network/broadcast ends. Some access
        // points drop broadcast between wireless clients while unicast
        // still passes, so discovery also asks each host directly.
        public static string[] SubnetHosts(string address)
        {
            if (
                !IPAddress.TryParse(address, out var ip)
                || ip.AddressFamily != AddressFamily.InterNetwork
                || !AndroidLanGateway.PrivateV4(address)
            )
                return Array.Empty<string>();
            var bytes = ip.GetAddressBytes();
            var hosts = new List<string>();
            for (int last = 1; last <= 254; last++)
            {
                if (last == bytes[3])
                    continue;
                hosts.Add(bytes[0] + "." + bytes[1] + "." + bytes[2] + "." + last);
            }
            return hosts.ToArray();
        }

        public static async Task<string> DiscoverAsync(
            IEnumerable<string> broadcastAddresses,
            IEnumerable<string> localAddresses = null,
            int timeoutMs = 700
        )
        {
            string nonce = NewNonce();
            using var client = new UdpClient();
            client.EnableBroadcast = true;
            client.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            byte[] query = Encoding.UTF8.GetBytes(BuildQuery(nonce));
            var targets = new HashSet<string> { "255.255.255.255" };
            if (broadcastAddresses != null)
                foreach (var address in broadcastAddresses)
                    if (!string.IsNullOrEmpty(address))
                        targets.Add(address);
            if (localAddresses != null)
                foreach (var address in localAddresses)
                    foreach (var host in SubnetHosts(address))
                        targets.Add(host);
            foreach (var target in targets)
            {
                try
                {
                    client.Send(
                        query,
                        query.Length,
                        new IPEndPoint(IPAddress.Parse(target), DiscoveryPort)
                    );
                }
                catch (Exception)
                { /* Other targets may still reach the console. */
                }
            }
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                var receive = client.ReceiveAsync();
                var finished = await Task.WhenAny(receive, Task.Delay(deadline - DateTime.UtcNow));
                if (finished != receive)
                    break;
                UdpReceiveResult result;
                try
                {
                    result = await receive;
                }
                catch (Exception)
                {
                    break;
                }
                string text = Encoding.UTF8.GetString(result.Buffer);
                if (
                    TryParseReply(
                        text,
                        nonce,
                        result.RemoteEndPoint.Address.ToString(),
                        out string endpoint
                    )
                )
                    return endpoint;
            }
            return null;
        }
    }
}
