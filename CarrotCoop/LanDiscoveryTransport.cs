using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace CarrotCoop;

/// <summary>Separate discovery channel: broadcast/multicast queries and unicast lobby replies.</summary>
internal sealed class LanDiscoveryTransport : IDisposable
{
    private static readonly IPAddress MulticastGroup = IPAddress.Parse("239.255.67.67");
    private static readonly TimeSpan HostLifetime = TimeSpan.FromSeconds(8);

    private readonly bool _auto;
    private readonly int _gamePort, _discoveryPort;
    private readonly Func<NetMode> _mode;
    private readonly Func<int> _players, _maxPlayers;
    private readonly Socket _socket;
    private readonly Thread _thread;
    private readonly List<Socket> _senders = new();
    private readonly HashSet<IPAddress> _localAddresses = new();
    private readonly HashSet<IPAddress> _broadcastAddresses = new();
    private readonly ConcurrentQueue<(LanHost Host, double At)> _responses = new();
    private readonly Dictionary<IPEndPoint, LanHost> _hosts = new();
    private double _nextQuery, _lastQuery;
    private uint _nonce;
    private volatile bool _running = true;

    internal IReadOnlyList<LanHost> Hosts
    {
        get
        {
            PruneHosts();
            var result = new List<LanHost>(_hosts.Values);
            result.Sort((a, b) => a.PingMs.CompareTo(b.PingMs));
            return result;
        }
    }

    internal LanDiscoveryTransport(NetMode mode, int gamePort, Func<NetMode> peerMode, Func<int> players, Func<int> maxPlayers)
    {
        _auto = mode == NetMode.Auto;
        _gamePort = gamePort;
        _discoveryPort = gamePort + 1;
        _mode = peerMode;
        _players = players;
        _maxPlayers = maxPlayers;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _socket.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));
        ReadNetworkAddresses();
        _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "CarrotCoop LAN discovery" };
        _thread.Start();
    }

    internal void Tick()
    {
        double now = Peer.Now;
        if (_auto && _mode() == NetMode.Host && now >= _nextQuery)
        {
            _nextQuery = now + 2;
            _lastQuery = now;
            _nonce = (uint)Random.Shared.Next(1, int.MaxValue);
            var query = LanDiscovery.EncodeQuery(_nonce);
            foreach (var sender in _senders)
                foreach (var address in _broadcastAddresses)
                    Send(sender, query, new IPEndPoint(address, _discoveryPort));
        }
        while (_responses.TryDequeue(out var response))
        {
            var host = response.Host;
            if (host.Nonce != _nonce || _localAddresses.Contains(host.EndPoint.Address)) continue;
            bool isNew = !_hosts.TryGetValue(host.EndPoint, out var old) || old.Version != host.Version;
            _hosts[host.EndPoint] = host;
            if (isNew)
                Plugin.Logger.LogInfo($"LAN game discovered: {host.Name} {host.EndPoint}, version {host.Version}, {host.Players}/{host.MaxPlayers} players, {host.PingMs} ms.");
        }
        PruneHosts();
    }

    private void ReceiveLoop()
    {
        var buffer = new byte[2048];
        while (_running)
        {
            try
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int count = _socket.ReceiveFrom(buffer, ref from);
                if (from is not IPEndPoint source) continue;
                var packet = buffer.AsSpan(0, count).ToArray();
                if (LanDiscovery.TryDecodeQuery(packet, out uint nonce))
                {
                    if (_mode() != NetMode.Host) continue;
                    var response = LanDiscovery.EncodeResponse(new LanHost
                    {
                        Nonce = nonce,
                        Version = Plugin.Version,
                        GamePort = _gamePort,
                        Name = Environment.UserName,
                        Players = _players(),
                        MaxPlayers = _maxPlayers(),
                    });
                    Send(_socket, response, source);
                }
                else if (LanDiscovery.TryDecodeResponse(packet, out var host))
                {
                    double now = Peer.Now;
                    host.EndPoint = new IPEndPoint(source.Address, host.GamePort);
                    host.LastSeen = now;
                    host.PingMs = (int)Math.Max(0, Math.Min(9999, (now - _lastQuery) * 1000));
                    _responses.Enqueue((host, now));
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { return; }
            catch (Exception e) { Plugin.Logger.LogWarning($"LAN discovery: {e.Message}"); }
        }
    }

    private void PruneHosts()
    {
        var expired = new List<IPEndPoint>();
        foreach (var (endpoint, host) in _hosts)
            if (Peer.Now - host.LastSeen > HostLifetime.TotalSeconds) expired.Add(endpoint);
        foreach (var endpoint in expired) _hosts.Remove(endpoint);
    }

    private void ReadNetworkAddresses()
    {
        _localAddresses.Add(IPAddress.Loopback);
        _broadcastAddresses.Add(IPAddress.Broadcast);
        _broadcastAddresses.Add(MulticastGroup);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var properties = nic.GetIPProperties();
                int index;
                try { index = properties.GetIPv4Properties().Index; } catch { continue; }
                foreach (var address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    _localAddresses.Add(address.Address);
                    try
                    {
                        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                            new MulticastOption(MulticastGroup, address.Address));
                    }
                    catch (SocketException) { }

                    var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
                    try
                    {
                        sender.Bind(new IPEndPoint(address.Address, 0));
                        sender.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(index));
                        sender.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 32);
                        _senders.Add(sender);
                    }
                    catch { sender.Dispose(); }
                    if (address.IPv4Mask == null) continue;
                    byte[] ip = address.Address.GetAddressBytes(), mask = address.IPv4Mask.GetAddressBytes();
                    if (ip.Length != 4 || mask.Length != 4) continue;
                    var broadcast = new byte[4];
                    for (int i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | ~mask[i]);
                    _broadcastAddresses.Add(new IPAddress(broadcast));
                }
            }
        }
        catch { }
        if (_senders.Count == 0)
        {
            var fallback = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            fallback.Bind(new IPEndPoint(IPAddress.Any, 0));
            _senders.Add(fallback);
        }
    }

    private static void Send(Socket socket, byte[] packet, EndPoint endpoint)
    {
        try { socket.SendTo(packet, endpoint); }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _running = false;
        _socket.Dispose();
        foreach (var sender in _senders) sender.Dispose();
    }
}
