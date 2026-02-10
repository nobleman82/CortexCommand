using System.Net.WebSockets;
using System.Diagnostics;

namespace CortexCommand.Core.Services;

public class CameraTunnelService : IDisposable
{
    private ClientWebSocket? _webSocket;
    private CancellationTokenSource? _cts;

    // Event für alle Blazor-Komponenten
    public event Action<string>? OnFrameReceived;

    private int _subscriberCount = 0;
    private string? _activeIp;
    private bool _isStreaming = false;

    public CameraTunnelService()
    {
        // IHttpClientFactory wird für reine WebSockets nicht mehr zwingend benötigt, 
        // es sei denn, Sie nutzen sie noch für Snapshots.
    }

    public void Subscribe(string ip, Action<string> frameHandler)
    {
        OnFrameReceived += frameHandler;
        _subscriberCount++;

        // Starte den WebSocket-Tunnel nur, wenn er noch nicht läuft oder die IP gewechselt hat
        if (!_isStreaming || _activeIp != ip)
        {
            StartTunnel(ip);
        }
    }

    public void Unsubscribe(Action<string> frameHandler)
    {
        OnFrameReceived -= frameHandler;
        _subscriberCount--;

        // Wenn keiner mehr zuschaut, Verbindung schließen
        if (_subscriberCount <= 0)
        {
            StopTunnel();
        }
    }

    private void StartTunnel(string ip)
    {
        StopTunnel();
        _activeIp = ip;
        _isStreaming = true;
        _cts = new CancellationTokenSource();

        // Starte den asynchronen Listener
        _ = Task.Run(() => RunWebSocketReceiverAsync(ip, _cts.Token));
        Debug.WriteLine($"[CAMERA] WebSocket Stream gestartet für: ws://{ip}:8080");
    }

    private async Task RunWebSocketReceiverAsync(string ip, CancellationToken ct)
    {
        try
        {
            _webSocket = new ClientWebSocket();
            // Verbindung zum Python-Server herstellen
            Uri serverUri = new Uri($"ws://{ip}:8080");

            await _webSocket.ConnectAsync(serverUri, ct);

            // 256KB Puffer reicht für ein MJPEG Frame locker aus
            var buffer = new byte[1024 * 256];

            while (_webSocket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;

                // Empfange Daten, bis eine vollständige Nachricht (ein Bild) da ist
                do
                {
                    result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (ms.Length > 0 && !ct.IsCancellationRequested)
                {
                    // Das Bild liegt nun komplett im MemoryStream
                    var frameBytes = ms.ToArray();
                    var base64 = $"data:image/jpeg;base64,{Convert.ToBase64String(frameBytes)}";

                    // Sende das Bild an alle Blazor-Abonnenten
                    OnFrameReceived?.Invoke(base64);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CAMERA] WebSocket Fehler: {ex.Message}");
        }
        finally
        {
            _isStreaming = false;
            Debug.WriteLine("[CAMERA] WebSocket Verbindung beendet.");
        }
    }

    public void StopTunnel()
    {
        _cts?.Cancel();
        _webSocket?.Dispose();
        _webSocket = null;
        _isStreaming = false;
    }

    /// <summary>
    /// Snapshot-Funktion via WebSocket (nimmt einfach das nächste eintreffende Bild)
    /// </summary>
    public async Task<string?> GetSnapshotAsync(string ip)
    {
        using var tempCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var tempWs = new ClientWebSocket();

        try
        {
            await tempWs.ConnectAsync(new Uri($"ws://{ip}:8080"), tempCts.Token);
            var buffer = new byte[1024 * 512]; // Größerer Puffer

            // 1. Wir warten kurz, bis der Stream stabil ist
            await Task.Delay(200, tempCts.Token);

            // 2. Wir versuchen, ein komplettes Bild zu lesen
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await tempWs.ReceiveAsync(new ArraySegment<byte>(buffer), tempCts.Token);
                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage && ms.Length < 1024 * 1024); // Max 1MB

            byte[] rawData = ms.ToArray();

            // 3. WICHTIGSTER TEIL: JPEG-Start finden (FF D8)
            // Wir suchen die erste Stelle im Array, wo das JPEG beginnt
            int startPos = -1;
            for (int i = 0; i < rawData.Length - 1; i++)
            {
                if (rawData[i] == 0xFF && rawData[i + 1] == 0xD8)
                {
                    startPos = i;
                    break;
                }
            }

            if (startPos != -1)
            {
                // Alles vor dem JPEG-Start wegschmeißen
                string base64 = Convert.ToBase64String(rawData, startPos, rawData.Length - startPos);
                return $"data:image/jpeg;base64,{base64}";
            }

            Debug.WriteLine($"[SNAPSHOT] Kein JPEG Header in {rawData.Length} Bytes gefunden.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SNAPSHOT] Error: {ex.Message}");
        }
        finally
        {
            if (tempWs.State == WebSocketState.Open)
                await tempWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        }
        return null;
    }

    public void Dispose() => StopTunnel();
}