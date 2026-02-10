using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace CortexCommand.Core.Services
{
    public class CortexGRBLService : IDisposable
    {
        private ClientWebSocket _webSocket;
        private CancellationTokenSource _cts;
        private Uri _serverUri;

        // Wir halten eine Instanz des Status dauerhaft vor, um Werte zu erhalten
        private readonly GrblStatus _lastKnownStatus = new GrblStatus();

        public event Action<GrblStatus> OnStatusUpdated;
        public event Action<string> OnErrorReceived;
        public event Action<bool> OnConnectionChanged;


        public bool IsConnected => _webSocket?.State == WebSocketState.Open;

        public CortexGRBLService(string defaultUrl = "ws://localhost:7125")
        {
            _serverUri = new Uri(defaultUrl);
        }

        // 1. Änderung: Task<bool> statt Task
        public async Task<bool> ConnectAsync(string ip, int port)
        {
            string wsUrl = $"ws://{ip}:{port}";
            _serverUri = new Uri(wsUrl);
            return await ConnectAsync(); // Gibt das Ergebnis weiter
        }

        // 2. Änderung: Task<bool> statt Task
        public async Task<bool> ConnectAsync()
        {
            if (IsConnected)
            {
                await DisconnectAsync();
            }

            _webSocket = new ClientWebSocket();
            _cts = new CancellationTokenSource();

            try
            {
                // Wir setzen ein Timeout, damit der Connect nicht ewig hängt
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, timeoutCts.Token);

                await _webSocket.ConnectAsync(_serverUri, combinedCts.Token);

                OnConnectionChanged?.Invoke(true);
                _ = Task.Run(ReceiveLoop, _cts.Token);

                return true; // Verbindung erfolgreich
            }
            catch (Exception ex)
            {
                OnErrorReceived?.Invoke($"Verbindungsfehler ({_serverUri}): {ex.Message}");
                OnConnectionChanged?.Invoke(false);

                return false; // Verbindung fehlgeschlagen
            }
        }

        public async Task DisconnectAsync()
        {
            if (_webSocket != null)
            {
                _cts?.Cancel();
                if (_webSocket.State == WebSocketState.Open)
                {
                    await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Wechsel der Maschine", CancellationToken.None);
                }
                _webSocket.Dispose();
                _webSocket = null;
                OnConnectionChanged?.Invoke(false);
            }
        }

        public async Task SendCommandAsync(string gcode)
        {
            if (!IsConnected) return;

            var message = JsonSerializer.Serialize(new { command = gcode });
            var bytes = Encoding.UTF8.GetBytes(message);
            await _webSocket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[1024 * 8];
            try
            {
                while (_webSocket?.State == WebSocketState.Open && !_cts.Token.IsCancellationRequested)
                {
                    var result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        OnConnectionChanged?.Invoke(false);
                    }
                    else
                    {
                        var jsonString = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        ParseIncomingMessage(jsonString);
                    }
                }
            }
            catch (Exception)
            {
                OnConnectionChanged?.Invoke(false);
            }
        }

        private void ParseIncomingMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeProp)) return;
                var type = typeProp.GetString();

                if (type == "status")
                {
                    var data = root.GetProperty("data");

                    // Felder einzeln aktualisieren, ohne die gesamte Instanz zu überschreiben
                    _lastKnownStatus.Raw = data.GetProperty("raw").GetString();
                    _lastKnownStatus.State = data.GetProperty("state").GetString();
                    _lastKnownStatus.Feed = data.GetProperty("feed").GetInt32();
                    _lastKnownStatus.Spindle = data.GetProperty("spindle").GetInt32();

                    var mpos = data.GetProperty("mpos");
                    _lastKnownStatus.MPos.X = mpos.GetProperty("x").GetDouble();
                    _lastKnownStatus.MPos.Y = mpos.GetProperty("y").GetDouble();
                    _lastKnownStatus.MPos.Z = mpos.GetProperty("z").GetDouble();

                    var wpos = data.GetProperty("wpos");
                    _lastKnownStatus.WPos.X = wpos.GetProperty("x").GetDouble();
                    _lastKnownStatus.WPos.Y = wpos.GetProperty("y").GetDouble();
                    _lastKnownStatus.WPos.Z = wpos.GetProperty("z").GetDouble();

                    var lim = data.GetProperty("limits");
                    _lastKnownStatus.Limits.X = lim.GetProperty("x").GetBoolean();
                    _lastKnownStatus.Limits.Y = lim.GetProperty("y").GetBoolean();
                    _lastKnownStatus.Limits.Z = lim.GetProperty("z").GetBoolean();
                    _lastKnownStatus.Limits.Probe = lim.GetProperty("probe").GetBoolean();

                    _lastKnownStatus.IsSettingUpdate = false;

                    OnStatusUpdated?.Invoke(_lastKnownStatus);
                }
                else if (type == "grbl_raw")
                {
                    // Bei Rohdaten nur den Text aktualisieren, Koordinaten bleiben erhalten
                    _lastKnownStatus.Raw = root.GetProperty("data").GetString();
                    _lastKnownStatus.IsSettingUpdate = _lastKnownStatus.Raw.StartsWith("$") || _lastKnownStatus.Raw.StartsWith("[");

                    OnStatusUpdated?.Invoke(_lastKnownStatus);
                }
                else if (type == "error")
                {
                    OnErrorReceived?.Invoke(root.GetProperty("data").GetString());
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Parsing Fehler: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _webSocket?.Dispose();
        }
    }

    // --- Datenmodelle (bleiben identisch) ---

    public class CoordinateSet
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public class LimitStatus
    {
        public bool X { get; set; }
        public bool Y { get; set; }
        public bool Z { get; set; }
        public bool Probe { get; set; }
    }

    public class GrblStatus
    {
        public string State { get; set; } = "Unknown";
        public string Raw { get; set; }
        public int Feed { get; set; }
        public int Spindle { get; set; }
        public bool IsSettingUpdate { get; set; }
        public CoordinateSet MPos { get; set; } = new CoordinateSet();
        public CoordinateSet WPos { get; set; } = new CoordinateSet();
        public LimitStatus Limits { get; set; } = new LimitStatus();
    }
}