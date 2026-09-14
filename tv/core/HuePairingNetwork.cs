using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace TizenHueSync.Core
{
    public sealed class LinkButtonNotPressedException : BridgeException
    { public LinkButtonNotPressedException() : base("Press the round link button on your Hue Bridge.") { } }

    // Intentionally not used as a status DTO.
    public sealed class BridgeCredentials
    {
        public string Username { get; }
        public string ClientKey { get; }
        public BridgeCredentials(string username, string clientKey) { Username = username; ClientKey = clientKey; }
    }

    public sealed class PairingBridge
    {
        public string Id { get; }
        public string Ip { get; }
        public string Name { get; }
        [JsonConstructor]
        public PairingBridge(string id, string ip, string name)
        {
            Id = id; Ip = ip;
            Name = new string((string.IsNullOrWhiteSpace(name) ? "Hue Bridge" : name)
                .Where(c => !char.IsControl(c)).Take(48).ToArray());
        }
    }

    public interface IHuePairingNetwork
    {
        PairingBridge[] Discover(CancellationToken token);
        PairingBridge Probe(string ip, CancellationToken token);
        BridgeCredentials Pair(BridgeSettings bridge, Action<string> savePin, CancellationToken token);
        EntertainmentArea[] Areas(BridgeSettings bridge, CancellationToken token);
    }

    public sealed class HuePairingNetwork : IHuePairingNetwork
    {
        public PairingBridge[] Discover(CancellationToken token) { return BridgeDiscovery.All(token); }
        public PairingBridge Probe(string ip, CancellationToken token)
        {
            return BridgeDiscovery.Probe(ip, token)
                ?? throw new BridgeConnectionException("No Hue Bridge answered at that address. Check its IP in the Hue app.");
        }
        public BridgeCredentials Pair(BridgeSettings settings, Action<string> savePin, CancellationToken token)
        {
            using (var bridge = new BridgeClient(settings, new BridgeTrust(settings.Id, settings.CertificateSha256, savePin)))
            {
                bridge.VerifyIdentity(token);
                return bridge.Pair(token);
            }
        }
        public EntertainmentArea[] Areas(BridgeSettings settings, CancellationToken token)
        {
            using (var bridge = new BridgeClient(settings, new BridgeTrust(settings.Id, settings.CertificateSha256, null)))
            {
                bridge.VerifyIdentity(token);
                return EntertainmentArea.FromBridge(bridge.Areas(token));
            }
        }
    }
}
