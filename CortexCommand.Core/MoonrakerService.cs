using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace CortexCommand.Core.Services
{
    public class MoonrakerService : IDisposable
    {
        private ClientWebSocket? _webSocket;
        private Uri _serverUri;
        private CancellationTokenSource _cts = new();

        public event Action<string>? OnMessageReceived;
        public event Action<bool>? OnConnectionStateChanged;
        public event Action<double>? OnProgressChanged;
        public event Action<double, double>? OnNozzleTempChanged; // Aktuell, Target
        public event Action<double, double>? OnBedTempChanged;    // Aktuell, Target

        public bool IsConnected => _webSocket?.State == WebSocketState.Open;

        public MoonrakerService(string ipAddress)
        {
            _serverUri = BuildUri(ipAddress, 7125);
        }

        private Uri BuildUri(string ip, int port)
        {
            string cleanIp = ip.Replace("ws://", "").Replace("http://", "").TrimEnd('/');
            string finalAddr = cleanIp.Contains(":") ? cleanIp : $"{cleanIp}:{port}";
            return new Uri($"ws://{finalAddr}/websocket");
        }

        public async Task<bool> ConnectAsync(string ip, int port)
        {
            _serverUri = BuildUri(ip, port);
            return await ConnectAsync();
        }

        public async Task<bool> ConnectAsync()
        {
            _webSocket?.Dispose();
            _webSocket = new ClientWebSocket();

            try
            {
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _webSocket.ConnectAsync(_serverUri, timeoutCts.Token);

                _ = ReceiveLoopAsync();
                await SubscribeToPrinterObjectsAsync();

                OnConnectionStateChanged?.Invoke(true);
                return true;
            }
            catch
            {
                OnConnectionStateChanged?.Invoke(false);
                return false;
            }
        }

        public async Task JogAsync(string axis, double distance, int speed = 3000)
        {
            // Sicherstellen, dass wir relativ fahren für das Jogging
            await SendGCodeAsync("G91");
            await SendGCodeAsync($"G1 {axis.ToUpper()}{distance.ToString("F2", CultureInfo.InvariantCulture)} F{speed}");
            await SendGCodeAsync("G90");
        }

        public async Task SendGCodeAsync(string gcode)
        {
            var request = new
            {
                jsonrpc = "2.0",
                method = "printer.gcode.script",
                @params = new { script = gcode },
                id = "cmd_" + Guid.NewGuid().ToString().Substring(0, 8)
            };
            await SendAsync(request);
        }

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
                        { "display_status", null },
                        { "toolhead", null },
                        { "extruder", null },
                        { "heater_bed", null }
                    }
                },
                id = "sub_status"
            };
            await SendAsync(request);
        }

        private async Task SendAsync(object payload)
        {
            if (!IsConnected) return;
            var json = JsonSerializer.Serialize(payload);
            var buffer = Encoding.UTF8.GetBytes(json);
            try
            {
                await _webSocket!.SendAsync(new ArraySegment<byte>(buffer), WebSocketMessageType.Text, true, _cts.Token);
            }
            catch { OnConnectionStateChanged?.Invoke(false); }
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[1024 * 32];
            try
            {
                while (IsConnected && !_cts.Token.IsCancellationRequested)
                {
                    var result = await _webSocket!.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    OnMessageReceived?.Invoke(message);
                    ParseMoonrakerMessage(message);
                }
            }
            catch { }
            finally { OnConnectionStateChanged?.Invoke(false); }
        }

        private void ParseMoonrakerMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("params", out var paramsProp) && paramsProp.ValueKind == JsonValueKind.Array)
                {
                    var data = paramsProp[0];

                    if (data.TryGetProperty("extruder", out var extruder))
                    {
                        double cur = extruder.TryGetProperty("temperature", out var t) ? t.GetDouble() : 0;
                        double tar = extruder.TryGetProperty("target", out var tg) ? tg.GetDouble() : 0;
                        if (cur > 0) OnNozzleTempChanged?.Invoke(cur, tar);
                    }

                    if (data.TryGetProperty("heater_bed", out var bed))
                    {
                        double cur = bed.TryGetProperty("temperature", out var t) ? t.GetDouble() : 0;
                        double tar = bed.TryGetProperty("target", out var tg) ? tg.GetDouble() : 0;
                        if (cur > 0) OnBedTempChanged?.Invoke(cur, tar);
                    }

                    if (data.TryGetProperty("display_status", out var ds) && ds.TryGetProperty("progress", out var p))
                    {
                        OnProgressChanged?.Invoke(p.GetDouble() * 100);
                    }
                }
            }
            catch { }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _webSocket?.Dispose();
            _cts.Dispose();
        }
    }
}