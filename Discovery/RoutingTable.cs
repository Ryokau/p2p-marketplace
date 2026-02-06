using System.Collections.Concurrent;
using System.Net;

namespace P2PMarketplace.Discovery;

public record NodeInfo
{
    public byte[] NodeId { get; init; } = Array.Empty<byte>();
    public IPEndPoint Endpoint { get; init; } = new(IPAddress.Any, 0);
    public byte[] X25519PublicKey { get; init; } = Array.Empty<byte>();
    public byte[] Ed25519PublicKey { get; init; } = Array.Empty<byte>();
    public DateTime LastSeen { get; init; }
    public int FailedPings { get; init; }
}

public sealed class RoutingTable
{
    private const int K = 20;
    private const int IdBits = 256;
    
    private readonly byte[] _localNodeId;
    private readonly List<ConcurrentDictionary<string, NodeInfo>> _buckets;
    private readonly object _lock = new();

    public RoutingTable(byte[] localNodeId)
    {
        _localNodeId = localNodeId;
        _buckets = new List<ConcurrentDictionary<string, NodeInfo>>(IdBits);
        
        for (int i = 0; i < IdBits; i++)
            _buckets.Add(new ConcurrentDictionary<string, NodeInfo>());
    }

    public void AddOrUpdate(NodeInfo node)
    {
        if (node.NodeId.SequenceEqual(_localNodeId)) return;
        
        var bucketIndex = GetBucketIndex(node.NodeId);
        var bucket = _buckets[bucketIndex];
        var key = Convert.ToHexString(node.NodeId);
        
        if (bucket.ContainsKey(key))
        {
            bucket[key] = node with { LastSeen = DateTime.UtcNow, FailedPings = 0 };
            return;
        }
        
        if (bucket.Count < K)
        {
            bucket[key] = node with { LastSeen = DateTime.UtcNow };
        }
        else
        {
            var oldest = bucket.Values.OrderBy(n => n.LastSeen).FirstOrDefault();
            if (oldest != null && oldest.FailedPings > 2)
            {
                bucket.TryRemove(Convert.ToHexString(oldest.NodeId), out _);
                bucket[key] = node with { LastSeen = DateTime.UtcNow };
            }
        }
    }

    public void MarkFailed(byte[] nodeId)
    {
        var bucketIndex = GetBucketIndex(nodeId);
        var bucket = _buckets[bucketIndex];
        var key = Convert.ToHexString(nodeId);
        
        if (bucket.TryGetValue(key, out var node))
        {
            bucket[key] = node with { FailedPings = node.FailedPings + 1 };
        }
    }

    public void Remove(byte[] nodeId)
    {
        var bucketIndex = GetBucketIndex(nodeId);
        _buckets[bucketIndex].TryRemove(Convert.ToHexString(nodeId), out _);
    }

    public List<NodeInfo> GetClosestNodes(byte[] targetId, int count = K)
    {
        var allNodes = _buckets.SelectMany(b => b.Values).ToList();

        return allNodes
            .OrderBy(n => XorDistance(n.NodeId, targetId), ByteArrayComparer.Instance)
            .Take(count)
            .ToList();
    }

    public NodeInfo? GetNode(byte[] nodeId)
    {
        var key = Convert.ToHexString(nodeId);
        foreach (var bucket in _buckets)
        {
            if (bucket.TryGetValue(key, out var node))
                return node;
        }
        return null;
    }

    public List<NodeInfo> GetAllNodes()
    {
        return _buckets.SelectMany(b => b.Values).ToList();
    }

    public int Count => _buckets.Sum(b => b.Count);

    private int GetBucketIndex(byte[] nodeId)
    {
        var distance = XorDistance(_localNodeId, nodeId);
        
        for (int i = 0; i < distance.Length; i++)
        {
            if (distance[i] == 0) continue;
            
            for (int bit = 7; bit >= 0; bit--)
            {
                if ((distance[i] & (1 << bit)) != 0)
                    return (i * 8) + (7 - bit);
            }
        }
        
        return IdBits - 1;
    }

    private static byte[] XorDistance(byte[] id1, byte[] id2)
    {
        var result = new byte[id1.Length];
        for (int i = 0; i < id1.Length; i++)
            result[i] = (byte)(id1[i] ^ id2[i]);
        return result;
    }

    private static int ComputeDistance(byte[] id1, byte[] id2)
    {
        var distance = XorDistance(id1, id2);
        
        for (int i = 0; i < distance.Length; i++)
        {
            if (distance[i] != 0)
                return i * 8 + LeadingZeros(distance[i]);
        }
        
        return distance.Length * 8;
    }

    private static int LeadingZeros(byte b)
    {
        int count = 0;
        for (int i = 7; i >= 0; i--)
        {
            if ((b & (1 << i)) == 0) count++;
            else break;
        }
        return count;
    }

    private sealed class ByteArrayComparer : IComparer<byte[]>
    {
        public static readonly ByteArrayComparer Instance = new();

        public int Compare(byte[]? x, byte[]? y)
        {
            if (x == null && y == null) return 0;
            if (x == null) return -1;
            if (y == null) return 1;

            var len = Math.Min(x.Length, y.Length);
            for (int i = 0; i < len; i++)
            {
                if (x[i] < y[i]) return -1;
                if (x[i] > y[i]) return 1;
            }
            return x.Length.CompareTo(y.Length);
        }
    }
}
