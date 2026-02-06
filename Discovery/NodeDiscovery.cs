using System.Net;
using P2PMarketplace.Core;
using P2PMarketplace.Network;
using P2PMarketplace.Protocol;

namespace P2PMarketplace.Discovery;

public sealed class NodeDiscovery : IAsyncDisposable
{
    private readonly SecurityLayer _security;
    private readonly UdpTransceiver _transceiver;
    private readonly ProtocolHandler _protocol;
    private readonly RoutingTable _routingTable;
    private readonly byte[] _nodeId;
    
    private CancellationTokenSource? _cts;
    private Task? _maintenanceTask;
    
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    public static readonly List<IPEndPoint> DefaultBootstrapNodes = new()
    {
        new IPEndPoint(IPAddress.Parse("127.0.0.1"), 5000)
    };

    public byte[] NodeId => _nodeId;
    public RoutingTable RoutingTable => _routingTable;

    public NodeDiscovery(SecurityLayer security, UdpTransceiver transceiver, ProtocolHandler protocol)
    {
        _security = security;
        _transceiver = transceiver;
        _protocol = protocol;
        _nodeId = SecurityLayer.ComputeNodeId(security.PublicKey);
        _routingTable = new RoutingTable(_nodeId);
        
        _protocol.OnPingReceived += HandlePingAsync;
        _protocol.OnPongReceived += HandlePongAsync;
        _protocol.OnFindNodeReceived += HandleFindNodeAsync;
        _protocol.OnFindNodeReplyReceived += HandleFindNodeReplyAsync;
        _protocol.OnHandshakeReceived += HandleHandshakeAsync;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _maintenanceTask = MaintenanceLoopAsync(_cts.Token);
        await Task.CompletedTask;
    }

    public async Task BootstrapAsync(IEnumerable<IPEndPoint>? bootstrapNodes = null)
    {
        var nodes = bootstrapNodes ?? DefaultBootstrapNodes;
        
        foreach (var endpoint in nodes)
        {
            try
            {
                await _protocol.SendHandshakeAsync(endpoint);
                await _protocol.SendPingAsync(endpoint);
                await _protocol.SendFindNodeAsync(endpoint, _nodeId);
            }
            catch { }
        }
        
        await Task.Delay(1000);
        await RefreshBucketsAsync();
    }

    public async Task<List<NodeInfo>> FindNodeAsync(byte[] targetId, int maxIterations = 3)
    {
        var closest = _routingTable.GetClosestNodes(targetId);
        var queried = new HashSet<string>();
        
        for (int i = 0; i < maxIterations; i++)
        {
            var toQuery = closest
                .Where(n => !queried.Contains(Convert.ToHexString(n.NodeId)))
                .Take(3)
                .ToList();
            
            if (toQuery.Count == 0) break;
            
            var tasks = toQuery.Select(async node =>
            {
                queried.Add(Convert.ToHexString(node.NodeId));
                try
                {
                    await _protocol.SendFindNodeAsync(node.Endpoint, targetId);
                }
                catch { }
            });
            
            await Task.WhenAll(tasks);
            await Task.Delay(500);
            
            closest = _routingTable.GetClosestNodes(targetId);
        }
        
        return closest;
    }

    public async Task AnnounceAsync()
    {
        var nodes = _routingTable.GetAllNodes();
        
        foreach (var node in nodes)
        {
            try
            {
                await _protocol.SendPingAsync(node.Endpoint);
            }
            catch
            {
                _routingTable.MarkFailed(node.NodeId);
            }
        }
    }

    public IReadOnlyList<NodeInfo> GetKnownNodes()
    {
        return _routingTable.GetAllNodes();
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        
        if (_maintenanceTask != null)
        {
            try { await _maintenanceTask; }
            catch (OperationCanceledException) { }
        }
        
        _cts?.Dispose();
    }

    private async Task HandlePingAsync(Packet packet, IPEndPoint endpoint)
    {
        await _protocol.SendPongAsync(endpoint, packet.SenderId);
        
        UpdateRoutingTable(packet.SenderId, endpoint);
    }

    private Task HandlePongAsync(Packet packet, IPEndPoint endpoint)
    {
        UpdateRoutingTable(packet.SenderId, endpoint);
        return Task.CompletedTask;
    }

    private async Task HandleFindNodeAsync(Packet packet, FindNodePayload payload, IPEndPoint endpoint)
    {
        UpdateRoutingTable(packet.SenderId, endpoint);
        
        var closest = _routingTable.GetClosestNodes(payload.TargetId);
        
        var nodeEndpoints = closest.Select(n => new NodeEndpoint
        {
            NodeId = n.NodeId,
            IpAddress = n.Endpoint.Address.ToString(),
            Port = n.Endpoint.Port,
            X25519PublicKey = n.X25519PublicKey
        }).ToList();
        
        await _protocol.SendFindNodeReplyAsync(endpoint, nodeEndpoints);
    }

    private Task HandleFindNodeReplyAsync(Packet packet, FindNodeReplyPayload payload, IPEndPoint endpoint)
    {
        UpdateRoutingTable(packet.SenderId, endpoint);
        
        foreach (var nodeEp in payload.Nodes)
        {
            if (nodeEp.NodeId.SequenceEqual(_nodeId)) continue;
            
            if (IPAddress.TryParse(nodeEp.IpAddress, out var ip))
            {
                var info = new NodeInfo
                {
                    NodeId = nodeEp.NodeId,
                    Endpoint = new IPEndPoint(ip, nodeEp.Port),
                    X25519PublicKey = nodeEp.X25519PublicKey,
                    LastSeen = DateTime.UtcNow
                };
                
                _routingTable.AddOrUpdate(info);
            }
        }
        
        return Task.CompletedTask;
    }

    private Task HandleHandshakeAsync(Packet packet, EncryptedHandshakePayload payload, IPEndPoint endpoint)
    {
        var info = new NodeInfo
        {
            NodeId = packet.SenderId,
            Endpoint = endpoint,
            X25519PublicKey = payload.X25519PublicKey,
            Ed25519PublicKey = payload.Ed25519PublicKey,
            LastSeen = DateTime.UtcNow
        };
        
        _routingTable.AddOrUpdate(info);
        
        return Task.CompletedTask;
    }

    private void UpdateRoutingTable(byte[] senderId, IPEndPoint endpoint)
    {
        var existing = _routingTable.GetNode(senderId);
        
        var info = new NodeInfo
        {
            NodeId = senderId,
            Endpoint = endpoint,
            X25519PublicKey = existing?.X25519PublicKey ?? Array.Empty<byte>(),
            Ed25519PublicKey = existing?.Ed25519PublicKey ?? Array.Empty<byte>(),
            LastSeen = DateTime.UtcNow
        };
        
        _routingTable.AddOrUpdate(info);
    }

    private async Task RefreshBucketsAsync()
    {
        var random = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(random);
        
        await FindNodeAsync(random);
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RefreshInterval, ct);
                await RefreshBucketsAsync();
                await AnnounceAsync();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }
}
