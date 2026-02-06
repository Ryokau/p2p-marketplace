using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;

namespace P2PMarketplace.Network;

public record ReceivedPacket(byte[] Data, IPEndPoint RemoteEndPoint, DateTime ReceivedAt);

public sealed class UdpTransceiver : IAsyncDisposable
{
    private UdpClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private readonly ConcurrentDictionary<string, DateTime> _punchedHoles = new();
    private static readonly TimeSpan HolePunchTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    private static readonly IPEndPoint[] StunServers =
    {
        new(IPAddress.Parse("74.125.250.129"), 19302),   // Google STUN 1
        new(IPAddress.Parse("64.233.163.127"), 19302),   // Google STUN 2
        new(IPAddress.Parse("108.177.98.127"), 19302),   // Google STUN 3
        new(IPAddress.Parse("173.194.72.127"), 19302),   // Google STUN 4
    };

    public event Func<ReceivedPacket, Task>? OnPacketReceived;
    public int LocalPort { get; private set; }
    public IPEndPoint? LocalEndPoint { get; private set; }

    public async Task StartAsync(int port = 0, CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        
        _client = new UdpClient(port);
        _client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        
        LocalEndPoint = (IPEndPoint)_client.Client.LocalEndPoint!;
        LocalPort = LocalEndPoint.Port;

        _receiveTask = ReceiveLoopAsync(_cts.Token);
        
        await Task.CompletedTask;
    }

    public async Task SendAsync(byte[] data, IPEndPoint endpoint)
    {
        if (_client == null)
            throw new InvalidOperationException("Transceiver não iniciado");

        await _client.SendAsync(data, data.Length, endpoint);
        
        var key = endpoint.ToString();
        _punchedHoles[key] = DateTime.UtcNow;
    }

    public async Task BroadcastAsync(byte[] data, IEnumerable<IPEndPoint> endpoints)
    {
        var tasks = endpoints.Select(ep => SendAsync(data, ep));
        await Task.WhenAll(tasks);
    }

    public async Task<bool> PunchHoleAsync(IPEndPoint peerEndpoint, TimeSpan timeout)
    {
        if (_client == null)
            throw new InvalidOperationException("Transceiver não iniciado");

        var key = peerEndpoint.ToString();
        var startTime = DateTime.UtcNow;
        var punchPacket = new byte[] { 0x50, 0x55, 0x4E, 0x43, 0x48 };

        var baseDelay = 50;
        var attempt = 0;

        while (DateTime.UtcNow - startTime < timeout)
        {
            try
            {
                await _client.SendAsync(punchPacket, punchPacket.Length, peerEndpoint);

                for (int portOffset = -2; portOffset <= 2; portOffset++)
                {
                    if (portOffset == 0) continue;
                    var predictedPort = peerEndpoint.Port + portOffset;
                    if (predictedPort > 0 && predictedPort <= 65535)
                    {
                        var predictedEndpoint = new IPEndPoint(peerEndpoint.Address, predictedPort);
                        await _client.SendAsync(punchPacket, punchPacket.Length, predictedEndpoint);
                    }
                }

                if (_punchedHoles.TryGetValue(key, out var lastSeen))
                {
                    if (DateTime.UtcNow - lastSeen < HolePunchTtl)
                        return true;
                }

                attempt++;
                var delay = Math.Min(baseDelay * (1 << Math.Min(attempt, 4)), 500);
                await Task.Delay(delay);
            }
            catch (SocketException)
            {
                await Task.Delay(200);
            }
        }

        return false;
    }

    public async Task<IPEndPoint?> GetPublicEndpointAsync(TimeSpan timeout)
    {
        foreach (var stunServer in StunServers)
        {
            var result = await GetPublicEndpointFromServerAsync(stunServer, timeout);
            if (result != null) return result;
        }
        return null;
    }

    private async Task<IPEndPoint?> GetPublicEndpointFromServerAsync(IPEndPoint stunServer, TimeSpan timeout)
    {
        if (_client == null)
            throw new InvalidOperationException("Transceiver não iniciado");

        var request = new byte[20];
        request[0] = 0x00; request[1] = 0x01;
        request[4] = 0x21; request[5] = 0x12; request[6] = 0xA4; request[7] = 0x42;
        Random.Shared.NextBytes(request.AsSpan(8, 12));

        await _client.SendAsync(request, request.Length, stunServer);

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var result = await _client.ReceiveAsync(cts.Token);
            return ParseStunResponse(result.Buffer);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async Task SendKeepAlivesAsync()
    {
        var now = DateTime.UtcNow;
        var keepAlivePacket = new byte[] { 0x4B, 0x41 };
        
        foreach (var kvp in _punchedHoles)
        {
            if (now - kvp.Value > HolePunchTtl)
            {
                _punchedHoles.TryRemove(kvp.Key, out _);
                continue;
            }
            
            if (now - kvp.Value > KeepAliveInterval)
            {
                if (IPEndPoint.TryParse(kvp.Key, out var endpoint))
                {
                    try
                    {
                        await SendAsync(keepAlivePacket, endpoint);
                    }
                    catch { }
                }
            }
        }
    }

    public bool IsHolePunched(IPEndPoint endpoint)
    {
        var key = endpoint.ToString();
        if (_punchedHoles.TryGetValue(key, out var lastSeen))
            return DateTime.UtcNow - lastSeen < HolePunchTtl;
        return false;
    }

    internal void RecordPeerActivity(IPEndPoint endpoint)
    {
        _punchedHoles[endpoint.ToString()] = DateTime.UtcNow;
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        
        if (_receiveTask != null)
        {
            try { await _receiveTask; }
            catch (OperationCanceledException) { }
        }
        
        _client?.Dispose();
        _cts?.Dispose();
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _client != null)
        {
            try
            {
                var result = await _client.ReceiveAsync(ct);
                
                if (IsKeepAlivePacket(result.Buffer))
                {
                    RecordPeerActivity(result.RemoteEndPoint);
                    continue;
                }
                
                RecordPeerActivity(result.RemoteEndPoint);
                
                if (IsPunchPacket(result.Buffer))
                {
                    await _client.SendAsync(result.Buffer, result.Buffer.Length, result.RemoteEndPoint);
                    continue;
                }

                var packet = new ReceivedPacket(result.Buffer, result.RemoteEndPoint, DateTime.UtcNow);
                
                if (OnPacketReceived != null)
                {
                    try
                    {
                        await OnPacketReceived(packet);
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
        }
    }

    private static bool IsPunchPacket(byte[] data)
        => data.Length == 5 && 
           data[0] == 0x50 && data[1] == 0x55 && 
           data[2] == 0x4E && data[3] == 0x43 && data[4] == 0x48;

    private static bool IsKeepAlivePacket(byte[] data)
        => data.Length == 2 && data[0] == 0x4B && data[1] == 0x41;

    private static IPEndPoint? ParseStunResponse(byte[] response)
    {
        if (response.Length < 32) return null;
        
        int offset = 20;
        
        while (offset < response.Length - 4)
        {
            int attrType = (response[offset] << 8) | response[offset + 1];
            int attrLen = (response[offset + 2] << 8) | response[offset + 3];
            offset += 4;
            
            if (attrType == 0x0020 && attrLen >= 8)
            {
                if (response[offset + 1] == 0x01)
                {
                    int port = ((response[offset + 2] ^ 0x21) << 8) | (response[offset + 3] ^ 0x12);
                    byte[] ip = new byte[4];
                    ip[0] = (byte)(response[offset + 4] ^ 0x21);
                    ip[1] = (byte)(response[offset + 5] ^ 0x12);
                    ip[2] = (byte)(response[offset + 6] ^ 0xA4);
                    ip[3] = (byte)(response[offset + 7] ^ 0x42);
                    
                    return new IPEndPoint(new IPAddress(ip), port);
                }
            }
            else if (attrType == 0x0001 && attrLen >= 8)
            {
                if (response[offset + 1] == 0x01)
                {
                    int port = (response[offset + 2] << 8) | response[offset + 3];
                    byte[] ip = new byte[4];
                    Buffer.BlockCopy(response, offset + 4, ip, 0, 4);
                    return new IPEndPoint(new IPAddress(ip), port);
                }
            }
            
            offset += attrLen;
            if (attrLen % 4 != 0)
                offset += 4 - (attrLen % 4);
        }
        
        return null;
    }
}
