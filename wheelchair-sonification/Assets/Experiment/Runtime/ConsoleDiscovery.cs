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

        // Short failure line for the headset screen. Naming the destination
        // and how it was chosen separates the cases in one look: a gateway
        // address means discovery never answered (the PC firewall may be
        // dropping the queries), while a discovered address means discovery
        // answered but the HTTP hello did not get through.
        public static string FailureStatus(
            string endpoint,
            string discovered,
            string endpointOverride = null
        )
        {
            string host = null;
            if (
                endpoint != null
                && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                && AndroidLanGateway.PrivateV4(uri.Host)
            )
                host = uri.Host;
            if (host == null)
                return "PCとの通信を確認できません。";
            string via =
                endpointOverride != null && endpoint == endpointOverride ? "指定先"
                : endpoint == discovered ? "検出"
                : "ゲートウェイ経由";
            return "PCとの通信を確認できません（" + host + "、" + via + "）。";
        }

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

        // Every address a discovery round asks: broadcast, plus every host
        // in the /24 around each seed address. Seeds are the headset's own
        // Wi-Fi addresses and, as a fallback when those cannot be read,
        // the gateway address, whose /24 is the same subnet.
        public static string[] Targets(
            IEnumerable<string> broadcastAddresses,
            IEnumerable<string> seedAddresses
        )
        {
            var targets = new HashSet<string> { "255.255.255.255" };
            if (broadcastAddresses != null)
                foreach (var address in broadcastAddresses)
                    if (!string.IsNullOrEmpty(address))
                        targets.Add(address);
            if (seedAddresses != null)
                foreach (var address in seedAddresses)
                    foreach (var host in SubnetHosts(address))
                        targets.Add(host);
            var result = new string[targets.Count];
            targets.CopyTo(result);
            return result;
        }

        public static async Task<string> DiscoverAsync(
            IEnumerable<string> broadcastAddresses,
            IEnumerable<string> localAddresses = null,
            int timeoutMs = 2000
        )
        {
            string nonce = NewNonce();
            using var client = new UdpClient();
            client.EnableBroadcast = true;
            client.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            byte[] query = Encoding.UTF8.GetBytes(BuildQuery(nonce));
            var targets = Targets(broadcastAddresses, localAddresses);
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
            return await ReceiveReplyAsync(
                () => client.ReceiveAsync(),
                nonce,
                DateTime.UtcNow.AddMilliseconds(timeoutMs)
            );
        }

        // Waits for the console's reply until the deadline. Asking hosts
        // that do not exist brings ICMP errors back on the socket; they
        // say nothing about the console, so a receive error does not end
        // the round before its reply can arrive.
        public static async Task<string> ReceiveReplyAsync(
            Func<Task<UdpReceiveResult>> receive,
            string nonce,
            DateTime deadline
        )
        {
            while (DateTime.UtcNow < deadline)
            {
                var pending = receive();
                var finished = await Task.WhenAny(pending, Task.Delay(deadline - DateTime.UtcNow));
                if (finished != pending)
                    break;
                UdpReceiveResult result;
                try
                {
                    result = await pending;
                }
                catch (Exception)
                {
                    continue;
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
