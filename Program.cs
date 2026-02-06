using System.Net;
using P2PMarketplace;
using P2PMarketplace.Storage;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.Clear();

PrintHeader();

var config = AppConfig.Load();

if (args.Length == 0)
{
    config = await SelectModeAsync(config);
}
else
{
    if (args.Length >= 1 && int.TryParse(args[0], out var p))
        config.Port = p;
    
    if (args.Length >= 2)
        config.BootstrapNodes = new List<string> { args[1] };
}

await using var node = new P2PNode();
var lastSearchResults = new List<SearchResultItem>();

node.OnMessageReceived += async msg =>
{
    var senderId = Convert.ToHexString(msg.SenderNodeId);
    if (!config.IsPeerAllowed(senderId)) return;
    
    Console.WriteLine();
    PrintColor($"  💬 Message from [{senderId[..8]}...]", ConsoleColor.Cyan);
    PrintColor($"     \"{msg.Message}\"", ConsoleColor.White);
    Console.WriteLine();
    Console.Write("  > ");
    await Task.CompletedTask;
};

node.OnProductFound += async result =>
{
    PrintColor($"  📦 Found: {result.Title} - ${result.Price:F2}", ConsoleColor.Green);
    await Task.CompletedTask;
};

node.OnProductAnnounced += async (product, senderId) =>
{
    var senderHex = Convert.ToHexString(senderId);
    if (!config.IsPeerAllowed(senderHex)) return;
    
    PrintColor($"  📢 New listing: {product.Title} (from {senderHex[..8]}...)", ConsoleColor.Yellow);
    await Task.CompletedTask;
};

PrintColor($"  ⏳ Starting node in {config.Mode.ToString().ToUpper()} mode...", ConsoleColor.Gray);
await node.StartAsync(config.Port);

Console.WriteLine();
PrintColor($"  🆔 Your ID: {node.NodeIdHex[..16]}...", ConsoleColor.Magenta);
PrintColor($"  🌐 Port: {node.LocalPort}", ConsoleColor.Magenta);
PrintColor($"  🔒 Mode: {config.Mode}", ConsoleColor.Magenta);
Console.WriteLine();

switch (config.Mode)
{
    case NetworkMode.Creator:
        PrintColor("  👑 You are a BOOTSTRAP NODE!", ConsoleColor.Yellow);
        PrintColor($"  📡 Others can connect using: {GetLocalIP()}:{node.LocalPort}", ConsoleColor.Yellow);
        PrintColor("  💡 Share this address with your network users.", ConsoleColor.Gray);
        break;
        
    case NetworkMode.Private:
        PrintColor("  🔐 PRIVATE MODE - Only allowed peers can interact", ConsoleColor.Yellow);
        PrintColor($"  👥 Allowed peers: {config.AllowedPeers.Count}", ConsoleColor.Gray);
        if (config.BootstrapNodes.Count > 0)
        {
            await ConnectToBootstrap(config);
        }
        break;
        
    case NetworkMode.Public:
        if (config.BootstrapNodes.Count > 0)
        {
            await ConnectToBootstrap(config);
        }
        else
        {
            PrintColor("  ⚠️  No bootstrap nodes configured!", ConsoleColor.Yellow);
        }
        break;
}

Console.WriteLine();
PrintMenu(config.Mode);

while (true)
{
    Console.WriteLine();
    Console.Write("  > ");
    var input = Console.ReadLine()?.Trim();
    
    if (string.IsNullOrEmpty(input)) continue;
    
    var parts = input.Split(' ', 2);
    var command = parts[0].ToLower();
    var arg = parts.Length > 1 ? parts[1] : "";
    
    try
    {
        switch (command)
        {
            case "1":
            case "sell":
                Console.Write("    Product title: ");
                var title = Console.ReadLine()?.Trim() ?? "";
                
                Console.Write("    Price ($): ");
                var priceStr = Console.ReadLine()?.Trim() ?? "0";
                
                if (decimal.TryParse(priceStr, out var price) && !string.IsNullOrEmpty(title))
                {
                    var product = new LocalProduct
                    {
                        Title = title,
                        Description = "",
                        Price = price,
                        Currency = "USD"
                    };
                    var id = await node.PublishProductAsync(product);
                    PrintColor($"    ✅ Product listed! ID: {id[..8]}...", ConsoleColor.Green);
                }
                else
                {
                    PrintColor("    ❌ Invalid data.", ConsoleColor.Red);
                }
                break;
                
            case "2":
            case "search":
                Console.Write("    What are you looking for? ");
                var query = Console.ReadLine()?.Trim() ?? "";
                
                if (string.IsNullOrEmpty(query))
                {
                    PrintColor("    ❌ Enter a search term.", ConsoleColor.Red);
                    break;
                }
                
                PrintColor("    🔍 Searching the network...", ConsoleColor.Yellow);
                lastSearchResults = await node.SearchAsync(query);
                
                if (lastSearchResults.Count == 0)
                {
                    PrintColor("    😕 No results found.", ConsoleColor.Gray);
                }
                else
                {
                    PrintColor($"    📋 {lastSearchResults.Count} result(s):", ConsoleColor.Cyan);
                    for (int i = 0; i < lastSearchResults.Count; i++)
                    {
                        var r = lastSearchResults[i];
                        Console.WriteLine($"       [{i + 1}] {r.Title} - ${r.Price:F2}");
                    }
                    PrintColor("\n    💡 Type '3' to buy/contact seller", ConsoleColor.Gray);
                }
                break;
            
            case "3":
            case "buy":
                if (lastSearchResults.Count == 0)
                {
                    PrintColor("    ❌ Search for products first (option 2).", ConsoleColor.Red);
                    break;
                }
                
                Console.Write("    Enter product number: ");
                var numStr = Console.ReadLine()?.Trim() ?? "";
                
                if (!int.TryParse(numStr, out var num) || num < 1 || num > lastSearchResults.Count)
                {
                    PrintColor("    ❌ Invalid number.", ConsoleColor.Red);
                    break;
                }
                
                var selected = lastSearchResults[num - 1];
                
                PrintColor($"\n    📦 {selected.Title} - ${selected.Price:F2}", ConsoleColor.Cyan);
                PrintColor($"    👤 Seller: {Convert.ToHexString(selected.OwnerNodeId)[..8]}...", ConsoleColor.Gray);
                
                if (selected.OwnerNodeId.SequenceEqual(node.NodeId))
                {
                    PrintColor("    ⚠️  This is YOUR product!", ConsoleColor.Yellow);
                    break;
                }
                
                Console.Write("\n    Your message to seller: ");
                var buyerMessage = Console.ReadLine()?.Trim() ?? "";
                
                if (string.IsNullOrEmpty(buyerMessage))
                    buyerMessage = $"Hi! I want to buy '{selected.Title}' for ${selected.Price:F2}";
                
                if (selected.OwnerEndpoint != null)
                {
                    PrintColor("    📤 Connecting to seller...", ConsoleColor.Yellow);
                    await node.ConnectToPeerAsync(selected.OwnerEndpoint);
                    await Task.Delay(500);
                    
                    try
                    {
                        await node.SendMessageAsync(selected.OwnerNodeId, buyerMessage);
                        PrintColor("    ✅ Message sent! Wait for reply.", ConsoleColor.Green);
                    }
                    catch
                    {
                        PrintColor("    ⚠️  Retrying connection...", ConsoleColor.Yellow);
                        await node.ConnectToPeerAsync(selected.OwnerEndpoint);
                    }
                }
                else
                {
                    PrintColor("    ❌ Seller not reachable.", ConsoleColor.Red);
                }
                break;
                
            case "4":
            case "peers":
                var peers = node.GetConnectedPeers();
                PrintColor($"    👥 Connected peers: {peers.Count}", ConsoleColor.Cyan);
                foreach (var peer in peers)
                {
                    var allowed = config.IsPeerAllowed(Convert.ToHexString(peer.NodeId)) ? "✓" : "✗";
                    Console.WriteLine($"       {allowed} {Convert.ToHexString(peer.NodeId)[..8]}... @ {peer.Endpoint}");
                }
                break;
                
            case "5":
            case "myproducts":
                var myProducts = await node.GetMyProductsAsync();
                if (myProducts.Count == 0)
                {
                    PrintColor("    📭 No products listed.", ConsoleColor.Gray);
                }
                else
                {
                    PrintColor($"    📦 Your products ({myProducts.Count}):", ConsoleColor.Cyan);
                    foreach (var prod in myProducts)
                    {
                        Console.WriteLine($"       • {prod.Title} - ${prod.Price:F2}");
                    }
                }
                break;
            
            case "6":
            case "invite":
                if (config.Mode != NetworkMode.Private)
                {
                    PrintColor("    ⚠️  Invite only works in PRIVATE mode.", ConsoleColor.Yellow);
                    break;
                }
                Console.Write("    Enter peer ID to allow (first 8+ chars): ");
                var peerId = Console.ReadLine()?.Trim()?.ToUpper() ?? "";
                if (peerId.Length >= 8)
                {
                    config.AddAllowedPeer(peerId);
                    PrintColor($"    ✅ Peer {peerId} added to allowed list!", ConsoleColor.Green);
                }
                else
                {
                    PrintColor("    ❌ ID too short (min 8 chars).", ConsoleColor.Red);
                }
                break;
                
            case "7":
            case "connect":
                Console.Write("    Enter address (ip:port): ");
                var addr = Console.ReadLine()?.Trim() ?? "";
                var addrParts = addr.Split(':');
                if (addrParts.Length == 2 && IPAddress.TryParse(addrParts[0], out var ip) && int.TryParse(addrParts[1], out var pt))
                {
                    var ep = new IPEndPoint(ip, pt);
                    PrintColor($"    🔗 Connecting to {ep}...", ConsoleColor.Yellow);
                    await node.ConnectToPeerAsync(ep);
                    PrintColor("    ✅ Connected!", ConsoleColor.Green);
                }
                else
                {
                    PrintColor("    ❌ Invalid format. Use: 192.168.1.5:5000", ConsoleColor.Red);
                }
                break;
            
            case "8":
            case "myid":
                PrintColor($"    🆔 Your full ID:", ConsoleColor.Cyan);
                Console.WriteLine($"       {node.NodeIdHex}");
                PrintColor("    💡 Share this with others to let them add you.", ConsoleColor.Gray);
                break;
                
            case "9":
            case "menu":
                PrintMenu(config.Mode);
                break;
                
            case "0":
            case "exit":
                PrintColor("\n    👋 Goodbye!\n", ConsoleColor.Yellow);
                return;
            
            case "clear":
            case "cls":
                Console.Clear();
                PrintHeader();
                PrintMenu(config.Mode);
                break;
                
            default:
                PrintColor("    ❓ Unknown. Type 9 for menu.", ConsoleColor.Red);
                break;
        }
    }
    catch (Exception ex)
    {
        PrintColor($"    ❌ Error: {ex.Message}", ConsoleColor.Red);
    }
}

async Task<AppConfig> SelectModeAsync(AppConfig cfg)
{
    PrintColor("  ┌─────────────────────────────────────────┐", ConsoleColor.DarkCyan);
    PrintColor("  │         SELECT NETWORK MODE             │", ConsoleColor.DarkCyan);
    PrintColor("  ├─────────────────────────────────────────┤", ConsoleColor.DarkCyan);
    PrintColor("  │  1. PUBLIC  - Join public network       │", ConsoleColor.White);
    PrintColor("  │  2. PRIVATE - Invite-only network       │", ConsoleColor.White);
    PrintColor("  │  3. CREATOR - Be a bootstrap node       │", ConsoleColor.White);
    PrintColor("  └─────────────────────────────────────────┘", ConsoleColor.DarkCyan);
    
    Console.Write("\n  Select (1-3): ");
    var choice = Console.ReadLine()?.Trim() ?? "1";
    
    cfg.Mode = choice switch
    {
        "2" => NetworkMode.Private,
        "3" => NetworkMode.Creator,
        _ => NetworkMode.Public
    };
    
    if (cfg.Mode == NetworkMode.Creator)
    {
        Console.Write("  Port to listen on (default 5000): ");
        var portStr = Console.ReadLine()?.Trim() ?? "5000";
        cfg.Port = int.TryParse(portStr, out var p) ? p : 5000;
    }
    else if (cfg.Mode == NetworkMode.Public || cfg.Mode == NetworkMode.Private)
    {
        Console.Write("  Bootstrap node address (or Enter for default): ");
        var bootstrap = Console.ReadLine()?.Trim() ?? "";
        if (!string.IsNullOrEmpty(bootstrap))
        {
            cfg.BootstrapNodes = new List<string> { bootstrap };
        }
    }
    
    cfg.Save();
    Console.WriteLine();
    
    return await Task.FromResult(cfg);
}

async Task ConnectToBootstrap(AppConfig cfg)
{
    foreach (var addr in cfg.BootstrapNodes)
    {
        var addrParts = addr.Split(':');
        if (addrParts.Length == 2 && IPAddress.TryParse(addrParts[0], out var ip) && int.TryParse(addrParts[1], out var pt))
        {
            var ep = new IPEndPoint(ip, pt);
            PrintColor($"  🔗 Connecting to {ep}...", ConsoleColor.Yellow);
            try
            {
                await node.BootstrapAsync(new[] { ep });
                PrintColor("  ✅ Connected to network!", ConsoleColor.Green);
                return;
            }
            catch
            {
                PrintColor($"  ⚠️  Could not connect to {ep}", ConsoleColor.Yellow);
            }
        }
    }
}

string GetLocalIP()
{
    try
    {
        using var socket = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Dgram, 0);
        socket.Connect("8.8.8.8", 65530);
        var ep = socket.LocalEndPoint as IPEndPoint;
        return ep?.Address.ToString() ?? "127.0.0.1";
    }
    catch
    {
        return "127.0.0.1";
    }
}

void PrintHeader()
{
    Console.WriteLine();
    PrintColor("  ╔═══════════════════════════════════════════╗", ConsoleColor.Cyan);
    PrintColor("  ║       🛒  P2P MARKETPLACE  🛒             ║", ConsoleColor.Cyan);
    PrintColor("  ║      Buy & Sell Without Middlemen         ║", ConsoleColor.Cyan);
    PrintColor("  ╚═══════════════════════════════════════════╝", ConsoleColor.Cyan);
    Console.WriteLine();
}

void PrintMenu(NetworkMode mode)
{
    PrintColor("  ┌─────────────────────────────────────────┐", ConsoleColor.DarkCyan);
    PrintColor("  │              📋 MENU                    │", ConsoleColor.DarkCyan);
    PrintColor("  ├─────────────────────────────────────────┤", ConsoleColor.DarkCyan);
    PrintColor("  │  1. Sell a product                      │", ConsoleColor.White);
    PrintColor("  │  2. Search products                     │", ConsoleColor.White);
    PrintColor("  │  3. Buy (contact seller)                │", ConsoleColor.White);
    PrintColor("  │  4. View connected peers                │", ConsoleColor.White);
    PrintColor("  │  5. My products                         │", ConsoleColor.White);
    if (mode == NetworkMode.Private)
    {
        PrintColor("  │  6. Invite peer (add to allowed)        │", ConsoleColor.Yellow);
    }
    else
    {
        PrintColor("  │  6. -                                    │", ConsoleColor.DarkGray);
    }
    PrintColor("  │  7. Connect to peer                     │", ConsoleColor.White);
    PrintColor("  │  8. Show my ID                          │", ConsoleColor.White);
    PrintColor("  │  9. Show menu                           │", ConsoleColor.White);
    PrintColor("  │  0. Exit                                │", ConsoleColor.White);
    PrintColor("  └─────────────────────────────────────────┘", ConsoleColor.DarkCyan);
}

void PrintColor(string text, ConsoleColor color)
{
    var oldColor = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ForegroundColor = oldColor;
}
