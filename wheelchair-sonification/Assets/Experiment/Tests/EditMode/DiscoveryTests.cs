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
