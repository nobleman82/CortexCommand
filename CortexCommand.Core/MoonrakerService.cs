using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace CortexCommand.Core.Services
{
    /// <summary>
    /// Der MoonrakerService fungiert als Adapter zwischen der Cortex Command Suite 
    /// und der Moonraker-API des 3D-Druckers.
    /// </summary>
    public class MoonrakerService : IDisposable
    {
        private readonly ClientWebSocket _webSocket = new();
        private readonly Uri _serverUri;
        private CancellationTokenSource _cts = new();

        // Events für das UI-Binding
        public event Action<string>? OnMessageReceived;
        public event Action<bool>? OnConnectionStateChanged;
        public event Action<double>? OnProgressChanged;

        public MoonrakerService(string ipAddress)
        {
            _serverUri = new Uri($"ws://{ipAddress}/websocket");
        }

        /// <summary>
        /// Startet die Verbindung zum Moonraker-Server.
        /// </summary>
        public async Task ConnectAsync()
        {
            try
            {
                await _webSocket.ConnectAsync(_serverUri, _cts.Token);
                OnConnectionStateChanged?.Invoke(true);
                _ = ReceiveLoopAsync(); // Startet den Hintergrund-Listener
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Verbindungsfehler: {ex.Message}");
                OnConnectionStateChanged?.Invoke(false);
            }
        }

        /// <summary>
        /// Sendet einen einfachen G-Code Befehl an den Drucker.
        /// </summary>
        public async Task SendGCodeAsync(string gcode)
        {
            var request = new
            {
                jsonrpc = "2.0",
                method = "printer.gcode.script",
                @params = new { script = gcode },
                id = Guid.NewGuid().ToString()
            };

            await SendAsync(request);
        }

        /// <summary>
        /// Löst einen sofortigen Not-Halt aus.
        /// </summary>
        public async Task EmergencyStopAsync()
        {
            var request = new
            {
                jsonrpc = "2.0",
                method = "printer.emergency_stop",
                id = "emergency-stop"
            };
            await SendAsync(request);
        }

        /// <summary>
        /// Abonniert Status-Updates (z.B. Temperatur, Fortschritt).
        /// </summary>
        public async Task SubscribeToPrinterObjectsAsync()
        {
            var request = new
            {
                jsonrpc = "2.0",
                method = "printer.objects.subscribe",
                @params = new
                {
                    objects = new Dictionary<string, object?>
                    {
                        { "gcode_move", null },
                        { "toolhead", null },
                        { "extruder", null },
                        { "heater_bed", null },
                        { "display_status", null }
                    }
                },
                id = "subscribe-all"
            };
            await SendAsync(request);
        }

        private async Task SendAsync(object payload)
        {
            if (_webSocket.State != WebSocketState.Open) return;

            var json = JsonSerializer.Serialize(payload);
            var buffer = Encoding.UTF8.GetBytes(json);
            await _webSocket.SendAsync(new ArraySegment<byte>(buffer), WebSocketMessageType.Text, true, _cts.Token);
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[1024 * 8];
            try
            {
                while (_webSocket.State == WebSocketState.Open && !_cts.Token.IsCancellationRequested)
                {
                    var result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    OnMessageReceived?.Invoke(message);

                    // Hier findet das Parsing der Status-Updates statt
                    ParseMoonrakerMessage(message);
                }
            }
            catch (Exception)
            {
                OnConnectionStateChanged?.Invoke(false);
            }
        }

        private void ParseMoonrakerMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);

                // Beispiel: Fortschritt extrahieren
                if (doc.RootElement.TryGetProperty("params", out var paramsProp) &&
                    paramsProp.ValueKind == JsonValueKind.Array && paramsProp.GetArrayLength() > 0)
                {
                    var firstParam = paramsProp[0];
                    if (firstParam.TryGetProperty("display_status", out var status))
                    {
                        if (status.TryGetProperty("progress", out var progress))
                        {
                            OnProgressChanged?.Invoke(progress.GetDouble() * 100);
                        }
                    }
                }
            }
            catch
            {
                // Ignoriere Parsing-Fehler bei unerwarteten Nachrichtenformaten
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _webSocket.Dispose();
            _cts.Dispose();
        }
    }
}