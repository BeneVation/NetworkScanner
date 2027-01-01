# NetworkScanner Agent

The agent is a small service on a computer that stays on. It searches the network every few minutes, records who
joined or left, sends alerts, and gives the Android app the MAC addresses that Android hides.

Install it only in networks you own or are permitted to test.

## Install

`deploy\package.ps1` builds the packages into the folder `artifacts`.

### Windows

1. Unpack `NetworkScanner.Agent-win-x64.zip`.
2. Open PowerShell as administrator in that folder and run `.\install-agent.ps1`.
   Add `-Address 192.168.1.10` when the computer is in several networks.
3. Run the command that the script prints. It shows the pairing code.

The service has its own account without administrator rights. The script opens TCP port 8443 for the local subnet
only. `.\install-agent.ps1 -Uninstall` removes the service and keeps the data.

### Linux

Use `linux-x64` for PCs and `linux-arm64` for a Raspberry Pi with a 64-bit system.

```sh
sudo mkdir -p /opt/networkscanner-agent
sudo tar -xzf NetworkScanner.Agent-linux-arm64.tar.gz -C /opt/networkscanner-agent
sudo chmod +x /opt/networkscanner-agent/NetworkScanner.Agent
sudo cp /opt/networkscanner-agent/networkscanner-agent.service /etc/systemd/system/
sudo systemctl enable --now networkscanner-agent
sudo /opt/networkscanner-agent/NetworkScanner.Agent pair --data /var/lib/networkscanner
```

### Docker, on Linux only

```sh
docker build -f deploy/Dockerfile -t networkscanner-agent .
docker run -d --name networkscanner --network host --restart unless-stopped -v networkscanner:/data networkscanner-agent
docker exec networkscanner dotnet NetworkScanner.Agent.dll pair --data /data
```

## Pair the app

1. Run the `pair` command. It shows an address, a pairing code and a check code.
2. In the app, open **More**, **Agent**, **Pair an agent** and enter the address.
3. Compare the check code in the app with the one from the command. Stop if they differ: another computer is
   answering.
4. Enter the pairing code. It works once, for 10 minutes, and is deleted after five wrong attempts.

From then on the app accepts only this agent's certificate.

## Options

| Option | Meaning | Default |
|---|---|---|
| `--address` | Own IP address. Chooses the network to watch and is the only address the agent listens on. | First network with a router |
| `--port` | TCP port | 8443 |
| `--prefix` | Prefix length to watch, for example 24 | From the network card |
| `--data` | Folder for the database | `C:\ProgramData\NetworkScanner`; on Linux set it yourself |

Give `pair` and `token` the same options as the service.

## Alerts

Set them up in the app under **Activity**, **Alerts**. **Save and test** shows which way fails.

- **Phone:** an [ntfy](https://ntfy.sh) address such as `https://ntfy.example.com/my-topic`. On the public server,
  everyone who knows the topic can read the alerts, so use your own server or a topic that cannot be guessed.
- **Webhook:** the agent sends the event as JSON with POST.
- **MQTT:** the event as JSON on the chosen topic. The connection is not encrypted and has no login.
- **Email:** an SMTP server.

A device counts as offline after four searches without an answer, because sleeping phones often stay silent.

## API

`https://<agent>:8443/api`. The description is at `/api/openapi.json`. Except for pairing, every request needs the
header `Authorization: Bearer <token>`. For other programs, make a token that can only read:

```sh
NetworkScanner.Agent token "Home Assistant"
```

| Request | Meaning |
|---|---|
| `GET /devices`, `GET /events`, `GET /people`, `GET /info` | Current data |
| `POST /discover`, `GET /discover`, `DELETE /discover` | Start, state (200 while running, otherwise 204), stop |
| `POST /ports` with `{"deviceIds": ["..."], "profile": "Quick"}` | Port scan |
| `GET /live` | WebSocket with every change |

The certificate is self-signed. Pin it instead of turning the check off.

## Data

The database holds devices, events, hashed tokens, the certificate and the mail password. On Windows the last two
are encrypted, but any program on that computer could decrypt them, so the folder is closed to normal accounts. On
Linux they are not encrypted; only the service account and root can read the folder.

The record of who is home is off by default, is deleted after 30 days, and can be deleted at any time in the app.
