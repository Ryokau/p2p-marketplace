using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using P2PMarketplace.Core;
using P2PMarketplace.Network;

namespace P2PMarketplace.Protocol;

public sealed class ProtocolHandler
{
    private readonly SecurityLayer _security;
    private readonly UdpTransceiver _transceiver;
    private readonly byte[] _nodeId;
    
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public event Func<Packet, IPEndPoint, Task>? OnPingReceived;
    public event Func<Packet, IPEndPoint, Task>? OnPongReceived;
    public event Func<Packet, FindNodePayload, IPEndPoint, Task>? OnFindNodeReceived;
    public event Func<Packet, FindNodeReplyPayload, IPEndPoint, Task>? OnFindNodeReplyReceived;
    public event Func<Packet, AnnounceProductPayload, IPEndPoint, Task>? OnAnnounceProductReceived;
    public event Func<Packet, SearchQueryPayload, IPEndPoint, Task>? OnSearchQueryReceived;
    public event Func<Packet, SearchResultPayload, IPEndPoint, Task>? OnSearchResultReceived;
    public event Func<Packet, PeerChatPayload, IPEndPoint, Task>? OnPeerChatReceived;
    public event Func<Packet, EncryptedHandshakePayload, IPEndPoint, Task>? OnHandshakeReceived;
    public event Func<Packet, HolePunchRequestPayload, IPEndPoint, Task>? OnHolePunchRequestReceived;

    public ProtocolHandler(SecurityLayer security, UdpTransceiver transceiver)
    {
        _security = security;
        _transceiver = transceiver;
        _nodeId = SecurityLayer.ComputeNodeId(security.PublicKey);
        
        _transceiver.OnPacketReceived += HandlePacketAsync;
    }

    public async Task SendPingAsync(IPEndPoint endpoint)
    {
        var payload = new PingPayload { TargetNodeId = Array.Empty<byte>() };
        var packet = CreatePacket(PacketType.Ping, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendPongAsync(IPEndPoint endpoint, byte[] targetNodeId)
    {
        var payload = new PingPayload { TargetNodeId = targetNodeId };
        var packet = CreatePacket(PacketType.Pong, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendFindNodeAsync(IPEndPoint endpoint, byte[] targetId)
    {
        var payload = new FindNodePayload { TargetId = targetId };
        var packet = CreatePacket(PacketType.FindNode, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendFindNodeReplyAsync(IPEndPoint endpoint, List<NodeEndpoint> nodes)
    {
        var payload = new FindNodeReplyPayload { Nodes = nodes };
        var packet = CreatePacket(PacketType.FindNodeReply, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendAnnounceProductAsync(IEnumerable<IPEndPoint> endpoints, AnnounceProductPayload product)
    {
        var packet = CreatePacket(PacketType.AnnounceProduct, product);
        var data = SerializePacket(packet);
        await _transceiver.BroadcastAsync(data, endpoints);
    }

    public async Task SendSearchQueryAsync(IEnumerable<IPEndPoint> endpoints, string query, byte[] queryId, int ttl = 7)
    {
        var payload = new SearchQueryPayload
        {
            Query = query,
            QueryId = queryId,
            Ttl = ttl,
            VisitedNodes = new HashSet<string> { Convert.ToHexString(_nodeId) }
        };
        
        var packet = CreatePacket(PacketType.SearchQuery, payload);
        var data = SerializePacket(packet);
        await _transceiver.BroadcastAsync(data, endpoints);
    }

    public async Task ForwardSearchQueryAsync(IPEndPoint endpoint, SearchQueryPayload originalPayload)
    {
        if (originalPayload.Ttl <= 0) return;
        
        var newPayload = originalPayload with
        {
            Ttl = originalPayload.Ttl - 1,
            VisitedNodes = new HashSet<string>(originalPayload.VisitedNodes) { Convert.ToHexString(_nodeId) }
        };
        
        var packet = CreatePacket(PacketType.SearchQuery, newPayload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendSearchResultAsync(IPEndPoint endpoint, byte[] queryId, List<ProductResult> products)
    {
        var payload = new SearchResultPayload { QueryId = queryId, Products = products };
        var packet = CreatePacket(PacketType.SearchResult, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendPeerChatAsync(IPEndPoint endpoint, byte[] recipientNodeId, byte[] recipientX25519Key, string message)
    {
        var messageBytes = Encoding.UTF8.GetBytes(message);
        var encrypted = _security.Encrypt(messageBytes, recipientX25519Key);
        
        var payload = new PeerChatPayload
        {
            RecipientNodeId = recipientNodeId,
            EncryptedMessage = encrypted,
            MessageId = Guid.NewGuid().ToString("N")
        };
        
        var packet = CreatePacket(PacketType.PeerChat, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendHandshakeAsync(IPEndPoint endpoint)
    {
        var payload = new EncryptedHandshakePayload
        {
            Ed25519PublicKey = _security.PublicKey,
            X25519PublicKey = _security.GetX25519PublicKey()
        };
        
        var packet = CreatePacket(PacketType.EncryptedHandshake, payload);
        await SendPacketAsync(packet, endpoint);
    }

    public async Task SendHolePunchRequestAsync(IPEndPoint relayEndpoint, byte[] targetNodeId, IPEndPoint myPublicEndpoint)
    {
        var payload = new HolePunchRequestPayload
        {
            TargetNodeId = targetNodeId,
            RequesterIp = myPublicEndpoint.Address.ToString(),
            RequesterPort = myPublicEndpoint.Port
        };
        
        var packet = CreatePacket(PacketType.HolePunchRequest, payload);
        await SendPacketAsync(packet, relayEndpoint);
    }

    private Packet CreatePacket<T>(PacketType type, T payload)
    {
        var nonce = new byte[16];
        RandomNumberGenerator.Fill(nonce);
        
        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        
        var dataToSign = new byte[1 + 8 + 16 + payloadBytes.Length];
        dataToSign[0] = (byte)type;
        BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).CopyTo(dataToSign, 1);
        nonce.CopyTo(dataToSign, 9);
        payloadBytes.CopyTo(dataToSign, 25);
        
        var signature = _security.Sign(dataToSign);
        
        return new Packet
        {
            Type = type,
            SenderId = _nodeId,
            Payload = payloadBytes,
            Signature = signature,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Nonce = nonce
        };
    }

    private byte[] SerializePacket(Packet packet)
    {
        return JsonSerializer.SerializeToUtf8Bytes(packet, JsonOptions);
    }

    private async Task SendPacketAsync(Packet packet, IPEndPoint endpoint)
    {
        var data = SerializePacket(packet);
        await _transceiver.SendAsync(data, endpoint);
    }

    private async Task HandlePacketAsync(ReceivedPacket received)
    {
        try
        {
            var packet = JsonSerializer.Deserialize<Packet>(received.Data, JsonOptions);
            if (packet == null) return;

            var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - packet.Timestamp;
            if (Math.Abs(age) > 300) return;

            if (_security.IsNonceUsed(packet.Nonce)) return;

            if (!VerifyPacketSignature(packet)) return;

            _security.MarkNonceUsed(packet.Nonce);

            switch (packet.Type)
            {
                case PacketType.Ping:
                    if (OnPingReceived != null)
                        await OnPingReceived(packet, received.RemoteEndPoint);
                    break;
                    
                case PacketType.Pong:
                    if (OnPongReceived != null)
                        await OnPongReceived(packet, received.RemoteEndPoint);
                    break;
                    
                case PacketType.FindNode:
                    var findPayload = JsonSerializer.Deserialize<FindNodePayload>(packet.Payload, JsonOptions);
                    if (findPayload != null && OnFindNodeReceived != null)
                        await OnFindNodeReceived(packet, findPayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.FindNodeReply:
                    var replyPayload = JsonSerializer.Deserialize<FindNodeReplyPayload>(packet.Payload, JsonOptions);
                    if (replyPayload != null && OnFindNodeReplyReceived != null)
                        await OnFindNodeReplyReceived(packet, replyPayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.AnnounceProduct:
                    var announcePayload = JsonSerializer.Deserialize<AnnounceProductPayload>(packet.Payload, JsonOptions);
                    if (announcePayload != null && OnAnnounceProductReceived != null)
                        await OnAnnounceProductReceived(packet, announcePayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.SearchQuery:
                    var searchPayload = JsonSerializer.Deserialize<SearchQueryPayload>(packet.Payload, JsonOptions);
                    if (searchPayload != null && OnSearchQueryReceived != null)
                        await OnSearchQueryReceived(packet, searchPayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.SearchResult:
                    var resultPayload = JsonSerializer.Deserialize<SearchResultPayload>(packet.Payload, JsonOptions);
                    if (resultPayload != null && OnSearchResultReceived != null)
                        await OnSearchResultReceived(packet, resultPayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.PeerChat:
                    var chatPayload = JsonSerializer.Deserialize<PeerChatPayload>(packet.Payload, JsonOptions);
                    if (chatPayload != null && OnPeerChatReceived != null)
                        await OnPeerChatReceived(packet, chatPayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.EncryptedHandshake:
                    var handshakePayload = JsonSerializer.Deserialize<EncryptedHandshakePayload>(packet.Payload, JsonOptions);
                    if (handshakePayload != null && OnHandshakeReceived != null)
                        await OnHandshakeReceived(packet, handshakePayload, received.RemoteEndPoint);
                    break;
                    
                case PacketType.HolePunchRequest:
                    var punchPayload = JsonSerializer.Deserialize<HolePunchRequestPayload>(packet.Payload, JsonOptions);
                    if (punchPayload != null && OnHolePunchRequestReceived != null)
                        await OnHolePunchRequestReceived(packet, punchPayload, received.RemoteEndPoint);
                    break;
            }
        }
        catch { }
    }

    private bool VerifyPacketSignature(Packet packet)
    {
        try
        {
            var dataToVerify = new byte[1 + 8 + 16 + packet.Payload.Length];
            dataToVerify[0] = (byte)packet.Type;
            BitConverter.GetBytes(packet.Timestamp).CopyTo(dataToVerify, 1);
            packet.Nonce.CopyTo(dataToVerify, 9);
            packet.Payload.CopyTo(dataToVerify, 25);

            return SecurityLayer.Verify(dataToVerify, packet.Signature, packet.SenderId);
        }
        catch
        {
            return false;
        }
    }
}
