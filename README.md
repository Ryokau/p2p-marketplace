# 🛒 P2P Marketplace

A fully decentralized peer-to-peer marketplace built with .NET 8. No central servers, no middlemen - just direct connections between buyers and sellers.

> **Note:** I built this as a hobby project a while back to learn about P2P networking, DHT, and end-to-end encryption. Finally decided to share it with the community. Feel free to use it, learn from it, or contribute!

## ✨ Features

- **Fully Decentralized** - No central server required
- **DHT-based Discovery** - Kademlia-like distributed hash table for peer discovery
- **End-to-End Encryption** - All messages encrypted with Ed25519 + X25519 + AES-256-GCM
- **NAT Traversal** - UDP hole punching for connections behind routers
- **Multiple Network Modes**:
  - 🌐 **Public** - Join an open network
  - 🔐 **Private** - Invite-only network
  - 👑 **Creator** - Run your own bootstrap node

## 🚀 Quick Start

### Requirements
- .NET 8.0 SDK

### Run

```bash
git clone https://github.com/YOUR_USERNAME/p2p-marketplace.git
cd p2p-marketplace
dotnet run
```

On first run, you'll be prompted to select a network mode:

```
  SELECT NETWORK MODE
  1. PUBLIC  - Join public network
  2. PRIVATE - Invite-only network  
  3. CREATOR - Be a bootstrap node
```

## 📖 Usage

### Starting Your Own Network

**Terminal 1 (Bootstrap Node):**
```bash
dotnet run
# Select option 3 (CREATOR)
# Choose port 5000
```

**Terminal 2 (Client):**
```bash
dotnet run
# Select option 1 (PUBLIC)
# Enter bootstrap address: 127.0.0.1:5000
```

### Menu Options

| Option | Description |
|--------|-------------|
| 1 | Sell a product |
| 2 | Search products |
| 3 | Buy (contact seller) |
| 4 | View connected peers |
| 5 | My products |
| 6 | Invite peer (Private mode) |
| 7 | Connect to peer manually |
| 8 | Show my Node ID |
| 9 | Show menu |
| 0 | Exit |

## 🏗️ Architecture

```
P2PMarketplace/
├── Core/
│   └── SecurityLayer.cs      # Ed25519, X25519, AES-GCM encryption
├── Network/
│   └── UdpTransceiver.cs     # UDP + NAT hole punching
├── Discovery/
│   ├── NodeDiscovery.cs      # Kademlia DHT implementation
│   └── RoutingTable.cs       # K-Buckets for peer management
├── Protocol/
│   ├── ProtocolHandler.cs    # Message handling
│   └── PacketTypes.cs        # Protocol definitions
├── Storage/
│   └── StorageVault.cs       # SQLite local storage
├── P2PNode.cs                # Main orchestrator
├── AppConfig.cs              # Configuration management
└── Program.cs                # CLI interface
```

## 🔐 Security

- **Identity**: Ed25519 keypairs (your public key = your Node ID)
- **Key Exchange**: X25519 Diffie-Hellman
- **Message Encryption**: AES-256-GCM with authenticated encryption
- **Signatures**: All packets are signed to prevent tampering

## 🛠️ Technical Details

- **Protocol**: Custom UDP-based protocol with JSON payloads
- **DHT**: Simplified Kademlia with 256-bit node IDs and XOR distance metric
- **Storage**: SQLite for local products + encrypted cache for remote products
- **TTL**: Search queries have a Time-To-Live to prevent network flooding

## 📝 Configuration

Settings are stored in `config.json`:

```json
{
  "mode": "public",
  "port": 0,
  "bootstrapNodes": ["127.0.0.1:5000"],
  "allowedPeers": []
}
```

## ⚠️ Disclaimer

This is an educational project demonstrating P2P networking concepts. Use at your own risk. Not intended for production use without additional security auditing.

## 📄 License

MIT License - Do whatever you want with it!

---

*Built with ☕ and curiosity*
