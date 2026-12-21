using System;
using System.Collections.Generic;
using System.Net;
using UnityEngine;

namespace WheelchairSonification.Runtime
{
    public static class AndroidLanGateway
    {
        public static bool PrivateV4(string value)
        {
            if (
                !IPAddress.TryParse(value, out var address)
                || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            )
                return false;
            var a = address.GetAddressBytes();
            return a[0] == 10
                || a[0] == 192 && a[1] == 168
                || a[0] == 172 && a[1] >= 16 && a[1] <= 31;
        }

        public static string Endpoint()
        {
            string gateway = GatewayAddress();
            return gateway == null ? null : "http://" + gateway + ":8765";
        }

        // The Wi-Fi gateway address. Its /24 is the local subnet, so it
        // also seeds the discovery scan when the headset's own addresses
        // cannot be read.
        public static string GatewayAddress()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var manager = activity.Call<AndroidJavaObject>(
                    "getSystemService",
                    "connectivity"
                );
                foreach (var network in manager.Call<AndroidJavaObject[]>("getAllNetworks"))
                {
                    using (network)
                    using (
                        var capabilities = manager.Call<AndroidJavaObject>(
                            "getNetworkCapabilities",
                            network
                        )
                    )
                    {
                        if (capabilities == null || !capabilities.Call<bool>("hasTransport", 1))
                            continue; // Wi-Fi, even without Internet validation.
                        using var properties = manager.Call<AndroidJavaObject>(
                            "getLinkProperties",
                            network
                        );
                        using var routes = properties.Call<AndroidJavaObject>("getRoutes");
                        for (int i = 0; i < routes.Call<int>("size"); i++)
                        {
                            using var route = routes.Call<AndroidJavaObject>("get", i);
                            if (!route.Call<bool>("hasGateway"))
                                continue;
                            using var gateway = route.Call<AndroidJavaObject>("getGateway");
                            string address = gateway.Call<string>("getHostAddress");
                            if (PrivateV4(address))
                                return address;
                        }
                    }
                }
            }
            catch (Exception)
            { /* State is reported as unavailable; no Internet or simulated fallback. */
            }
#endif
            return null;
        }
        // Directed broadcast addresses of the Wi-Fi interfaces, so discovery
        // queries reach the whole subnet even where 255.255.255.255 is not
        // forwarded between clients.
        public static string[] WifiBroadcastAddresses() => WifiAddresses(true);

        // The headset's own private Wi-Fi addresses, so discovery can ask
        // every host in the same /24 by unicast where broadcast is dropped.
        public static string[] WifiLocalAddresses() => WifiAddresses(false);

        static string[] WifiAddresses(bool broadcast)
        {
            var addresses = new List<string>();
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var manager = activity.Call<AndroidJavaObject>(
                    "getSystemService",
                    "connectivity"
                );
                foreach (var network in manager.Call<AndroidJavaObject[]>("getAllNetworks"))
                {
                    using (network)
                    using (
                        var capabilities = manager.Call<AndroidJavaObject>(
                            "getNetworkCapabilities",
                            network
                        )
                    )
                    {
                        if (capabilities == null || !capabilities.Call<bool>("hasTransport", 1))
                            continue; // Wi-Fi only, as in Endpoint().
                        using var properties = manager.Call<AndroidJavaObject>(
                            "getLinkProperties",
                            network
                        );
                        using var links = properties.Call<AndroidJavaObject>("getLinkAddresses");
                        for (int i = 0; i < links.Call<int>("size"); i++)
                        {
                            using var link = links.Call<AndroidJavaObject>("get", i);
                            using var address = link.Call<AndroidJavaObject>("getAddress");
                            string host = address.Call<string>("getHostAddress");
                            int prefix = link.Call<int>("getPrefixLength");
                            string found = !PrivateV4(host)
                                ? null
                                : broadcast
                                    ? ConsoleDiscovery.DirectedBroadcast(host, prefix)
                                    : host;
                            if (found != null && !addresses.Contains(found))
                                addresses.Add(found);
                        }
                    }
                }
            }
            catch (Exception)
            { /* Discovery still tries 255.255.255.255 and the gateway. */
            }
#endif
            return addresses.ToArray();
        }

    }
}