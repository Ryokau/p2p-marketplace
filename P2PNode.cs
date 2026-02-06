using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using P2PMarketplace.Core;
using P2PMarketplace.Discovery;
using P2PMarketplace.Network;
using P2PMarketplace.Protocol;
using P2PMarketplace.Storage;

namespace P2PMarketplace;

public record ChatMessage
{
    public byte[] SenderNodeId { get; init; } = Array.Empty<byte>();
    public string Message { get; init; } = string.Empty;
    public DateTime ReceivedAt { get; init; }
}

public record SearchResultItem
{
    public string ProductId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public string Currency { get; init; } = "BRL";
    public byte[] OwnerNodeId { get; init; } = Array.Empty<byte>();
    public IPEndPoint? OwnerEndpoint { get; init; }
}

public sealed class P2PNode : IAsyncDisposable
{
    private readonly SecurityLayer _security;
    private readonly UdpTransceiver _transceiver;
    private readonly ProtocolHandler _protocol;
    private readonly NodeDiscovery _discovery;
    private readonly StorageVault _storage;
    
    private CancellationTokenSource? _cts;
    private Task? _maintenanceTask;
    
    private readonly ConcurrentDictionary<string, List<SearchResultItem>> _pendingSearches = new();
    private readonly ConcurrentDictionary<string, byte[]> _knownX25519Keys = new();

    public event Func<SearchResultItem, Task>? OnProductFound;
    public event Func<ChatMessage, Task>? OnMessageReceived;
    public event Func<AnnounceProductPayload, byte[], Task>? OnProductAnnounced;

    public byte[] NodeId => _discovery.NodeId;
    public string NodeIdHex => Convert.ToHexString(NodeId);

    public P2PNode(string? dbPath = null)
    {
        _storage = new StorageVault(null!, dbPath);
        _security = new SecurityLayer();
        _transceiver = new UdpTransceiver();
        _protocol = new ProtocolHandler(_security, _transceiver);
        _discovery = new NodeDiscovery(_security, _transceiver, _protocol);
        
        _storage = new StorageVault(_security, dbPath);
        
        SetupEventHandlers();
    }

    public async Task StartAsync(int port = 0, CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        
        await _storage.InitializeAsync();
        
        var (ed25519, x25519) = await _storage.LoadIdentityAsync();
        if (ed25519 == null || x25519 == null)
        {
            var keys = _security.ExportPrivateKeys();
            await _storage.SaveIdentityAsync(keys.Ed25519Private, keys.X25519Private);
        }
        
        await _transceiver.StartAsync(port, cancellationToken);
        await _discovery.StartAsync(cancellationToken);
        
        _maintenanceTask = MaintenanceLoopAsync(_cts.Token);
    }

    public async Task BootstrapAsync(IEnumerable<IPEndPoint>? bootstrapNodes = null)
    {
        var savedNodes = await _storage.GetKnownNodesAsync();
        var endpoints = savedNodes.Select(n => new IPEndPoint(IPAddress.Parse(n.IpAddress), n.Port)).ToList();
        
        if (bootstrapNodes != null)
            endpoints.AddRange(bootstrapNodes);
        
        if (endpoints.Count == 0)
            endpoints.AddRange(NodeDiscovery.DefaultBootstrapNodes);
        
        await _discovery.BootstrapAsync(endpoints.Distinct());
    }

    public async Task<string> PublishProductAsync(LocalProduct product)
    {
        var productId = await _storage.SaveLocalProductAsync(product);
        
        var announcePayload = new AnnounceProductPayload
        {
            ProductId = productId,
            Title = product.Title,
            Description = product.Description,
            Price = product.Price,
            Currency = product.Currency,
            Tags = product.Tags
        };
        
        var nodes = _discovery.GetKnownNodes();
        var endpoints = nodes.Select(n => n.Endpoint).ToList();
        
        await _protocol.SendAnnounceProductAsync(endpoints, announcePayload);
        
        return productId;
    }

    public async Task<List<SearchResultItem>> SearchAsync(string query, int maxResults = 20, TimeSpan? timeout = null)
    {
        var queryId = new byte[16];
        RandomNumberGenerator.Fill(queryId);
        var queryIdHex = Convert.ToHexString(queryId);
        
        _pendingSearches[queryIdHex] = new List<SearchResultItem>();
        
        var localResults = await _storage.SearchLocalProductsAsync(query);
        foreach (var local in localResults)
        {
            _pendingSearches[queryIdHex].Add(new SearchResultItem
            {
                ProductId = local.Id,
                Title = local.Title,
                Price = local.Price,
                Currency = local.Currency,
                OwnerNodeId = NodeId
            });
        }
        
        var nodes = _discovery.GetKnownNodes();
        var endpoints = nodes.Select(n => n.Endpoint).ToList();
        
        await _protocol.SendSearchQueryAsync(endpoints, query, queryId, ttl: 7);
        
        await Task.Delay(timeout ?? TimeSpan.FromSeconds(5));
        
        _pendingSearches.TryRemove(queryIdHex, out var results);
        
        return results?.Take(maxResults).ToList() ?? new List<SearchResultItem>();
    }

    public async Task SendMessageAsync(byte[] recipientNodeId, string message)
    {
        var node = _discovery.RoutingTable.GetNode(recipientNodeId);
        if (node == null)
            throw new InvalidOperationException("Node não encontrado na routing table");
        
        if (node.X25519PublicKey.Length == 0)
        {
            await _protocol.SendHandshakeAsync(node.Endpoint);
            await Task.Delay(500);
            node = _discovery.RoutingTable.GetNode(recipientNodeId);
        }
        
        if (node == null || node.X25519PublicKey.Length == 0)
            throw new InvalidOperationException("Não foi possível obter chave pública do peer");
        
        await _protocol.SendPeerChatAsync(node.Endpoint, recipientNodeId, node.X25519PublicKey, message);
    }

    public async Task ConnectToPeerAsync(IPEndPoint endpoint, TimeSpan? timeout = null)
    {
        await _transceiver.PunchHoleAsync(endpoint, timeout ?? TimeSpan.FromSeconds(10));
        await _protocol.SendHandshakeAsync(endpoint);
        await _protocol.SendPingAsync(endpoint);
    }

    public IReadOnlyList<NodeInfo> GetConnectedPeers()
    {
        return _discovery.GetKnownNodes();
    }

    public async Task<List<LocalProduct>> GetMyProductsAsync()
    {
        return await _storage.GetAllLocalProductsAsync();
    }

    public async Task DeleteProductAsync(string productId)
    {
        await _storage.DeleteLocalProductAsync(productId);
    }

    public int LocalPort => _transceiver.LocalPort;

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        
        if (_maintenanceTask != null)
        {
            try { await _maintenanceTask; }
            catch (OperationCanceledException) { }
        }
        
        foreach (var node in _discovery.GetKnownNodes())
        {
            await _storage.SaveKnownNodeAsync(
                node.NodeId,
                node.Endpoint.Address.ToString(),
                node.Endpoint.Port
            );
        }
        
        await _discovery.DisposeAsync();
        await _transceiver.DisposeAsync();
        await _storage.DisposeAsync();
        
        _cts?.Dispose();
    }

    private void SetupEventHandlers()
    {
        _protocol.OnSearchQueryReceived += HandleSearchQueryAsync;
        _protocol.OnSearchResultReceived += HandleSearchResultAsync;
        _protocol.OnPeerChatReceived += HandlePeerChatAsync;
        _protocol.OnAnnounceProductReceived += HandleAnnounceProductAsync;
        _protocol.OnHandshakeReceived += HandleHandshakeAsync;
    }

    private async Task HandleSearchQueryAsync(Packet packet, SearchQueryPayload payload, IPEndPoint endpoint)
    {
        if (payload.VisitedNodes.Contains(NodeIdHex)) return;
        
        var localResults = await _storage.SearchLocalProductsAsync(payload.Query);
        
        if (localResults.Count > 0)
        {
            var products = localResults.Select(p => new ProductResult
            {
                ProductId = p.Id,
                Title = p.Title,
                Price = p.Price,
                Currency = p.Currency,
                OwnerNodeId = NodeId,
                OwnerEndpoint = new NodeEndpoint
                {
                    NodeId = NodeId,
                    IpAddress = _transceiver.LocalEndPoint?.Address.ToString() ?? "",
                    Port = _transceiver.LocalPort
                }
            }).ToList();
            
            await _protocol.SendSearchResultAsync(endpoint, payload.QueryId, products);
        }
        
        if (payload.Ttl > 1)
        {
            var nodes = _discovery.GetKnownNodes()
                .Where(n => !payload.VisitedNodes.Contains(Convert.ToHexString(n.NodeId)))
                .Take(3);
            
            foreach (var node in nodes)
            {
                await _protocol.ForwardSearchQueryAsync(node.Endpoint, payload);
            }
        }
    }

    private Task HandleSearchResultAsync(Packet packet, SearchResultPayload payload, IPEndPoint endpoint)
    {
        var queryIdHex = Convert.ToHexString(payload.QueryId);
        
        if (!_pendingSearches.TryGetValue(queryIdHex, out var results)) 
            return Task.CompletedTask;
        
        foreach (var product in payload.Products)
        {
            var item = new SearchResultItem
            {
                ProductId = product.ProductId,
                Title = product.Title,
                Price = product.Price,
                Currency = product.Currency,
                OwnerNodeId = product.OwnerNodeId,
                OwnerEndpoint = product.OwnerEndpoint != null 
                    ? new IPEndPoint(IPAddress.Parse(product.OwnerEndpoint.IpAddress), product.OwnerEndpoint.Port) 
                    : null
            };
            
            results.Add(item);
            OnProductFound?.Invoke(item);
        }
        
        return Task.CompletedTask;
    }

    private async Task HandlePeerChatAsync(Packet packet, PeerChatPayload payload, IPEndPoint endpoint)
    {
        if (!payload.RecipientNodeId.SequenceEqual(NodeId)) return;
        
        var senderKey = _knownX25519Keys.GetValueOrDefault(Convert.ToHexString(packet.SenderId));
        if (senderKey == null) return;
        
        try
        {
            var decrypted = _security.Decrypt(payload.EncryptedMessage, senderKey);
            var message = Encoding.UTF8.GetString(decrypted);
            
            var chatMessage = new ChatMessage
            {
                SenderNodeId = packet.SenderId,
                Message = message,
                ReceivedAt = DateTime.UtcNow
            };
            
            if (OnMessageReceived != null)
                await OnMessageReceived(chatMessage);
        }
        catch { }
    }

    private async Task HandleAnnounceProductAsync(Packet packet, AnnounceProductPayload payload, IPEndPoint endpoint)
    {
        var product = new LocalProduct
        {
            Id = payload.ProductId,
            Title = payload.Title,
            Description = payload.Description,
            Price = payload.Price,
            Currency = payload.Currency,
            Tags = payload.Tags
        };
        
        await _storage.CacheRemoteProductAsync(packet.SenderId, product);
        
        if (OnProductAnnounced != null)
            await OnProductAnnounced(payload, packet.SenderId);
    }

    private Task HandleHandshakeAsync(Packet packet, EncryptedHandshakePayload payload, IPEndPoint endpoint)
    {
        _knownX25519Keys[Convert.ToHexString(packet.SenderId)] = payload.X25519PublicKey;
        return Task.CompletedTask;
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(5), ct);
                await _transceiver.SendKeepAlivesAsync();
                await _storage.CleanExpiredCacheAsync();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }
}
