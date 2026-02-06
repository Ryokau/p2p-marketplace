using Microsoft.Data.Sqlite;
using P2PMarketplace.Core;
using System.Text.Json;

namespace P2PMarketplace.Storage;

public record LocalProduct
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public string Currency { get; init; } = "BRL";
    public List<string> Tags { get; init; } = new();
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public record CachedProduct
{
    public string ProductId { get; init; } = string.Empty;
    public byte[] OwnerNodeId { get; init; } = Array.Empty<byte>();
    public byte[] EncryptedData { get; init; } = Array.Empty<byte>();
    public DateTime ExpiresAt { get; init; }
}

public sealed class StorageVault : IAsyncDisposable
{
    private readonly SecurityLayer _security;
    private readonly string _dbPath;
    private SqliteConnection? _connection;
    
    private static readonly TimeSpan CacheExpiration = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public StorageVault(SecurityLayer security, string? dbPath = null)
    {
        _security = security;
        _dbPath = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "P2PMarketplace",
            "storage.db"
        );
    }

    public async Task InitializeAsync()
    {
        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();
        
        await CreateTablesAsync();
    }

    public async Task<string> SaveLocalProductAsync(LocalProduct product)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var id = string.IsNullOrEmpty(product.Id) ? Guid.NewGuid().ToString("N") : product.Id;
        var now = DateTime.UtcNow;
        var tagsJson = JsonSerializer.Serialize(product.Tags);
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO local_products (id, title, description, price, currency, tags, created_at, updated_at)
            VALUES ($id, $title, $description, $price, $currency, $tags, $created_at, $updated_at)";
        
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", product.Title);
        cmd.Parameters.AddWithValue("$description", product.Description);
        cmd.Parameters.AddWithValue("$price", (double)product.Price);
        cmd.Parameters.AddWithValue("$currency", product.Currency);
        cmd.Parameters.AddWithValue("$tags", tagsJson);
        cmd.Parameters.AddWithValue("$created_at", product.CreatedAt == default ? now.ToString("O") : product.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$updated_at", now.ToString("O"));
        
        await cmd.ExecuteNonQueryAsync();
        
        return id;
    }

    public async Task<LocalProduct?> GetLocalProductAsync(string productId)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM local_products WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", productId);
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        if (!await reader.ReadAsync()) return null;
        
        return new LocalProduct
        {
            Id = reader.GetString(0),
            Title = reader.GetString(1),
            Description = reader.GetString(2),
            Price = (decimal)reader.GetDouble(3),
            Currency = reader.GetString(4),
            Tags = JsonSerializer.Deserialize<List<string>>(reader.GetString(5)) ?? new(),
            CreatedAt = DateTime.Parse(reader.GetString(6)),
            UpdatedAt = DateTime.Parse(reader.GetString(7))
        };
    }

    public async Task<List<LocalProduct>> GetAllLocalProductsAsync()
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var products = new List<LocalProduct>();
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM local_products";
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        while (await reader.ReadAsync())
        {
            products.Add(new LocalProduct
            {
                Id = reader.GetString(0),
                Title = reader.GetString(1),
                Description = reader.GetString(2),
                Price = (decimal)reader.GetDouble(3),
                Currency = reader.GetString(4),
                Tags = JsonSerializer.Deserialize<List<string>>(reader.GetString(5)) ?? new(),
                CreatedAt = DateTime.Parse(reader.GetString(6)),
                UpdatedAt = DateTime.Parse(reader.GetString(7))
            });
        }
        
        return products;
    }

    public async Task<List<LocalProduct>> SearchLocalProductsAsync(string query)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var products = new List<LocalProduct>();
        var searchTerm = $"%{query}%";
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = @"
            SELECT * FROM local_products 
            WHERE title LIKE $query OR description LIKE $query OR tags LIKE $query";
        cmd.Parameters.AddWithValue("$query", searchTerm);
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        while (await reader.ReadAsync())
        {
            products.Add(new LocalProduct
            {
                Id = reader.GetString(0),
                Title = reader.GetString(1),
                Description = reader.GetString(2),
                Price = (decimal)reader.GetDouble(3),
                Currency = reader.GetString(4),
                Tags = JsonSerializer.Deserialize<List<string>>(reader.GetString(5)) ?? new(),
                CreatedAt = DateTime.Parse(reader.GetString(6)),
                UpdatedAt = DateTime.Parse(reader.GetString(7))
            });
        }
        
        return products;
    }

    public async Task DeleteLocalProductAsync(string productId)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM local_products WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", productId);
        
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task CacheRemoteProductAsync(byte[] ownerNodeId, LocalProduct product)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var json = JsonSerializer.SerializeToUtf8Bytes(product, JsonOptions);
        var encrypted = _security.EncryptLocal(json);
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO product_cache (product_id, owner_node_id, encrypted_data, expires_at)
            VALUES ($product_id, $owner_node_id, $encrypted_data, $expires_at)";
        
        cmd.Parameters.AddWithValue("$product_id", product.Id);
        cmd.Parameters.AddWithValue("$owner_node_id", ownerNodeId);
        cmd.Parameters.AddWithValue("$encrypted_data", encrypted);
        cmd.Parameters.AddWithValue("$expires_at", DateTime.UtcNow.Add(CacheExpiration).ToString("O"));
        
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<LocalProduct?> GetCachedProductAsync(string productId)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT encrypted_data, expires_at FROM product_cache WHERE product_id = $id";
        cmd.Parameters.AddWithValue("$id", productId);
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        if (!await reader.ReadAsync()) return null;
        
        var expiresAt = DateTime.Parse(reader.GetString(1));
        if (expiresAt < DateTime.UtcNow) return null;
        
        var encrypted = (byte[])reader.GetValue(0);
        var decrypted = _security.DecryptLocal(encrypted);
        
        return JsonSerializer.Deserialize<LocalProduct>(decrypted, JsonOptions);
    }

    public async Task CleanExpiredCacheAsync()
    {
        if (_connection == null) return;
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM product_cache WHERE expires_at < $now";
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SaveKnownNodeAsync(byte[] nodeId, string ipAddress, int port)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO known_nodes (node_id, ip_address, port, last_seen)
            VALUES ($node_id, $ip_address, $port, $last_seen)";
        
        cmd.Parameters.AddWithValue("$node_id", nodeId);
        cmd.Parameters.AddWithValue("$ip_address", ipAddress);
        cmd.Parameters.AddWithValue("$port", port);
        cmd.Parameters.AddWithValue("$last_seen", DateTime.UtcNow.ToString("O"));
        
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<(byte[] NodeId, string IpAddress, int Port)>> GetKnownNodesAsync()
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var nodes = new List<(byte[], string, int)>();
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT node_id, ip_address, port FROM known_nodes ORDER BY last_seen DESC LIMIT 100";
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        while (await reader.ReadAsync())
        {
            nodes.Add((
                (byte[])reader.GetValue(0),
                reader.GetString(1),
                reader.GetInt32(2)
            ));
        }
        
        return nodes;
    }

    public async Task SaveIdentityAsync(byte[] ed25519Private, byte[] x25519Private)
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO identity (id, ed25519_private, x25519_private)
            VALUES (1, $ed25519, $x25519)";
        
        cmd.Parameters.AddWithValue("$ed25519", ed25519Private);
        cmd.Parameters.AddWithValue("$x25519", x25519Private);
        
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<(byte[]? Ed25519Private, byte[]? X25519Private)> LoadIdentityAsync()
    {
        if (_connection == null) throw new InvalidOperationException("Storage não inicializado");
        
        var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT ed25519_private, x25519_private FROM identity WHERE id = 1";
        
        await using var reader = await cmd.ExecuteReaderAsync();
        
        if (!await reader.ReadAsync()) return (null, null);
        
        return ((byte[])reader.GetValue(0), (byte[])reader.GetValue(1));
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection != null)
        {
            await _connection.CloseAsync();
            await _connection.DisposeAsync();
        }
    }

    private async Task CreateTablesAsync()
    {
        var cmd = _connection!.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS local_products (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                description TEXT,
                price REAL,
                currency TEXT,
                tags TEXT,
                created_at TEXT,
                updated_at TEXT
            );

            CREATE TABLE IF NOT EXISTS product_cache (
                product_id TEXT PRIMARY KEY,
                owner_node_id BLOB NOT NULL,
                encrypted_data BLOB NOT NULL,
                expires_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS known_nodes (
                node_id BLOB PRIMARY KEY,
                ip_address TEXT NOT NULL,
                port INTEGER NOT NULL,
                last_seen TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS identity (
                id INTEGER PRIMARY KEY,
                ed25519_private BLOB NOT NULL,
                x25519_private BLOB NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_cache_expires ON product_cache(expires_at);
            CREATE INDEX IF NOT EXISTS idx_nodes_last_seen ON known_nodes(last_seen);
        ";
        
        await cmd.ExecuteNonQueryAsync();
    }
}
