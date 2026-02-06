using System.Text.Json;
using System.Text.Json.Serialization;

namespace P2PMarketplace;

public enum NetworkMode
{
    Public,
    Private,
    Creator
}

public class AppConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NetworkMode Mode { get; set; } = NetworkMode.Public;
    
    public int Port { get; set; } = 0;
    
    public List<string> BootstrapNodes { get; set; } = new() { "127.0.0.1:5000" };
    
    public List<string> AllowedPeers { get; set; } = new();
    
    public string? PrivateKey { get; set; }
    
    private static readonly string ConfigPath = Path.Combine(
        AppContext.BaseDirectory, 
        "config.json"
    );
    
    public static AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
        {
            var defaultConfig = new AppConfig();
            defaultConfig.Save();
            return defaultConfig;
        }
        
        try
        {
            var json = File.ReadAllText(ConfigPath);
            return JsonSerializer.Deserialize<AppConfig>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }
    
    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(ConfigPath, json);
    }
    
    public void AddAllowedPeer(string nodeIdPrefix)
    {
        if (!AllowedPeers.Contains(nodeIdPrefix.ToUpper()))
        {
            AllowedPeers.Add(nodeIdPrefix.ToUpper());
            Save();
        }
    }
    
    public bool IsPeerAllowed(string nodeId)
    {
        if (Mode != NetworkMode.Private) return true;
        return AllowedPeers.Any(p => nodeId.ToUpper().StartsWith(p.ToUpper()));
    }
}
