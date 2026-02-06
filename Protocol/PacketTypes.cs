namespace P2PMarketplace.Protocol;

public enum PacketType : byte
{
    Ping = 0x01,
    Pong = 0x02,
    FindNode = 0x03,
    FindNodeReply = 0x04,
    
    AnnounceProduct = 0x10,
    SearchQuery = 0x11,
    SearchResult = 0x12,
    
    PeerChat = 0x20,
    
    EncryptedHandshake = 0x30,
    HandshakeResponse = 0x31,
    
    HolePunchRequest = 0x40,
    HolePunchRelay = 0x41
}

public record Packet
{
    public PacketType Type { get; init; }
    public byte[] SenderId { get; init; } = Array.Empty<byte>();
    public byte[] Payload { get; init; } = Array.Empty<byte>();
    public byte[] Signature { get; init; } = Array.Empty<byte>();
    public long Timestamp { get; init; }
    public byte[] Nonce { get; init; } = Array.Empty<byte>();
}

public record PingPayload
{
    public byte[] TargetNodeId { get; init; } = Array.Empty<byte>();
}

public record FindNodePayload
{
    public byte[] TargetId { get; init; } = Array.Empty<byte>();
}

public record FindNodeReplyPayload
{
    public List<NodeEndpoint> Nodes { get; init; } = new();
}

public record NodeEndpoint
{
    public byte[] NodeId { get; init; } = Array.Empty<byte>();
    public string IpAddress { get; init; } = string.Empty;
    public int Port { get; init; }
    public byte[] X25519PublicKey { get; init; } = Array.Empty<byte>();
}

public record AnnounceProductPayload
{
    public string ProductId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public string Currency { get; init; } = "BRL";
    public List<string> Tags { get; init; } = new();
    public byte[] ImageHash { get; init; } = Array.Empty<byte>();
}

public record SearchQueryPayload
{
    public string Query { get; init; } = string.Empty;
    public int MaxResults { get; init; } = 20;
    public int Ttl { get; init; } = 7;
    public byte[] QueryId { get; init; } = Array.Empty<byte>();
    public HashSet<string> VisitedNodes { get; init; } = new();
}

public record SearchResultPayload
{
    public byte[] QueryId { get; init; } = Array.Empty<byte>();
    public List<ProductResult> Products { get; init; } = new();
}

public record ProductResult
{
    public string ProductId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public string Currency { get; init; } = "BRL";
    public byte[] OwnerNodeId { get; init; } = Array.Empty<byte>();
    public NodeEndpoint? OwnerEndpoint { get; init; }
}

public record PeerChatPayload
{
    public byte[] RecipientNodeId { get; init; } = Array.Empty<byte>();
    public byte[] EncryptedMessage { get; init; } = Array.Empty<byte>();
    public string MessageId { get; init; } = string.Empty;
}

public record EncryptedHandshakePayload
{
    public byte[] X25519PublicKey { get; init; } = Array.Empty<byte>();
    public byte[] Ed25519PublicKey { get; init; } = Array.Empty<byte>();
}

public record HolePunchRequestPayload
{
    public byte[] TargetNodeId { get; init; } = Array.Empty<byte>();
    public string RequesterIp { get; init; } = string.Empty;
    public int RequesterPort { get; init; }
}

public record HolePunchRelayPayload
{
    public byte[] RequesterNodeId { get; init; } = Array.Empty<byte>();
    public string RequesterIp { get; init; } = string.Empty;
    public int RequesterPort { get; init; }
}
