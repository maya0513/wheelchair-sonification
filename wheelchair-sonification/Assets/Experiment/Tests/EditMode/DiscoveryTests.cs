using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using WheelchairSonification.Runtime;

namespace WheelchairSonification.Tests
{
    public sealed class DiscoveryTests
    {
        [Test]
        public void ReplyWithMatchingNonceYieldsEndpoint()
        {
            Assert.That(
                ConsoleDiscovery.TryParseReply(
                    "wheelchair-sonification/console/1 0123456789abcdef 8765",
                    "0123456789abcdef",
                    "192.168.11.5",
                    out string endpoint
                ),
                Is.True
            );
            Assert.That(endpoint, Is.EqualTo("http://192.168.11.5:8765"));
        }

        [Test]
        public void ReplyIsRejectedWhenNonceMagicPortOrSourceIsWrong()
        {
            const string nonce = "0123456789abcdef";
            Assert.That(
                ConsoleDiscovery.TryParseReply(
                    "wheelchair-sonification/console/1 fedcba9876543210 8765",
                    nonce,
                    "192.168.11.5",
                    out _
                ),
                Is.False
            );
            Assert.That(
                ConsoleDiscovery.TryParseReply(
                    "wheelchair-sonification/console/2 " + nonce + " 8765",
                    nonce,
                    "192.168.11.5",
                    out _
                ),
                Is.False
            );
            Assert.That(
                ConsoleDiscovery.TryParseReply(
                    "wheelchair-sonification/console/1 " + nonce + " 0",
                    nonce,
                    "192.168.11.5",
                    out _
                ),
                Is.False
            );
            Assert.That(
                ConsoleDiscovery.TryParseReply(
                    "wheelchair-sonification/console/1 " + nonce + " 8765",
                    nonce,
                    "203.0.113.9",
                    out _
                ),
                Is.False
            );
            Assert.That(ConsoleDiscovery.TryParseReply(null, nonce, "192.168.11.5", out _), Is.False);
        }

        [Test]
        public void DirectedBroadcastFollowsPrefixLength()
        {
            Assert.That(
                ConsoleDiscovery.DirectedBroadcast("192.168.11.5", 24),
                Is.EqualTo("192.168.11.255")
            );
            Assert.That(
                ConsoleDiscovery.DirectedBroadcast("172.20.3.4", 16),
                Is.EqualTo("172.20.255.255")
            );
            Assert.That(
                ConsoleDiscovery.DirectedBroadcast("10.42.0.1", 32),
                Is.EqualTo("10.42.0.1")
            );
            Assert.That(ConsoleDiscovery.DirectedBroadcast("192.168.11.5", 33), Is.Null);
            Assert.That(ConsoleDiscovery.DirectedBroadcast("not-an-address", 24), Is.Null);
        }

        [Test]
        public void SubnetHostsCoverTheLocalSlash24ExceptSelfAndEnds()
        {
            var hosts = ConsoleDiscovery.SubnetHosts("192.168.11.6");
            Assert.That(hosts.Length, Is.EqualTo(253));
            Assert.That(hosts, Does.Contain("192.168.11.1"));
            Assert.That(hosts, Does.Contain("192.168.11.53"));
            Assert.That(hosts, Does.Contain("192.168.11.254"));
            Assert.That(hosts, Does.Not.Contain("192.168.11.6"));
            Assert.That(hosts, Does.Not.Contain("192.168.11.0"));
            Assert.That(hosts, Does.Not.Contain("192.168.11.255"));
            Assert.That(ConsoleDiscovery.SubnetHosts("203.0.113.9"), Is.Empty);
            Assert.That(ConsoleDiscovery.SubnetHosts("not-an-address"), Is.Empty);
            Assert.That(ConsoleDiscovery.SubnetHosts(null), Is.Empty);
        }

        [Test]
        public void TargetsFromGatewaySeedCoverTheConsoleHost()
        {
            // Own addresses unreadable: the gateway seed alone must still
            // scan the subnet, including a console at 192.168.11.53.
            var targets = ConsoleDiscovery.Targets(
                new[] { "192.168.11.255" },
                new[] { "192.168.11.1" }
            );
            Assert.That(targets, Does.Contain("192.168.11.53"));
            Assert.That(targets, Does.Contain("192.168.11.255"));
            Assert.That(targets, Does.Contain("255.255.255.255"));
            Assert.That(targets, Does.Not.Contain("192.168.11.1"));
            Assert.That(
                ConsoleDiscovery.Targets(null, null),
                Is.EqualTo(new[] { "255.255.255.255" })
            );
        }

        [Test]
        public async Task ReplyAfterReceiveErrorIsStillAccepted()
        {
            // Nonexistent scan targets answer with ICMP errors that fault
            // the receive; the console's reply after them must still land.
            const string nonce = "0123456789abcdef";
            int calls = 0;
            Task<UdpReceiveResult> Receive()
            {
                calls++;
                if (calls <= 3)
                    return Task.FromException<UdpReceiveResult>(
                        new SocketException((int)SocketError.ConnectionReset)
                    );
                return Task.FromResult(
                    new UdpReceiveResult(
                        Encoding.UTF8.GetBytes(
                            "wheelchair-sonification/console/1 " + nonce + " 8765"
                        ),
                        new IPEndPoint(IPAddress.Parse("192.168.11.53"), 8766)
                    )
                );
            }
            string endpoint = await ConsoleDiscovery.ReceiveReplyAsync(
                Receive,
                nonce,
                DateTime.UtcNow.AddSeconds(5)
            );
            Assert.That(endpoint, Is.EqualTo("http://192.168.11.53:8765"));
            Assert.That(calls, Is.EqualTo(4));
        }

        [Test]
        public void FailureStatusNamesDestinationAndHowItWasChosen()
        {
            Assert.That(
                ConsoleDiscovery.FailureStatus(
                    "http://192.168.11.53:8765",
                    "http://192.168.11.53:8765"
                ),
                Is.EqualTo("PCとの通信を確認できません（192.168.11.53、検出）。")
            );
            Assert.That(
                ConsoleDiscovery.FailureStatus("http://10.42.0.1:8765", null),
                Is.EqualTo("PCとの通信を確認できません（10.42.0.1、ゲートウェイ経由）。")
            );
            Assert.That(
                ConsoleDiscovery.FailureStatus(
                    "http://192.168.11.99:8765",
                    "http://192.168.11.53:8765",
                    "http://192.168.11.99:8765"
                ),
                Is.EqualTo("PCとの通信を確認できません（192.168.11.99、指定先）。")
            );
            Assert.That(
                ConsoleDiscovery.FailureStatus(null, null),
                Is.EqualTo("PCとの通信を確認できません。")
            );
            Assert.That(
                ConsoleDiscovery.FailureStatus("http://203.0.113.9:8765", null),
                Is.EqualTo("PCとの通信を確認できません。")
            );
        }

        [Test]
        public void EndpointChoicePrefersOverrideThenDiscoveryThenGateway()
        {
            Assert.That(
                ConsoleDiscovery.ChooseEndpoint("override", "discovered", "gateway"),
                Is.EqualTo("override")
            );
            Assert.That(
                ConsoleDiscovery.ChooseEndpoint(null, "discovered", "gateway"),
                Is.EqualTo("discovered")
            );
            Assert.That(
                ConsoleDiscovery.ChooseEndpoint(null, null, "gateway"),
                Is.EqualTo("gateway")
            );
            Assert.That(ConsoleDiscovery.ChooseEndpoint(null, null, null), Is.Null);
        }
    }
}
