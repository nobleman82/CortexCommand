using System.Net.Http;
using System.Diagnostics;
using System.Collections.Concurrent;

namespace CortexCommand.Core.Services;

public class CameraTunnelService : IDisposable
{
    private readonly IHttpClientFactory _httpClientFactory;
    private CancellationTokenSource? _cts;

    // Event für alle Abonnenten
    public event Action<string>? OnFrameReceived;

    private int _subscriberCount = 0;
    private string? _activeIp;
    private bool _isStreaming = false;

    public CameraTunnelService(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public void Subscribe(string ip, Action<string> frameHandler)
    {
        OnFrameReceived += frameHandler;
        _subscriberCount++;

        // Starte den Stream nur, wenn er noch nicht läuft oder die IP gewechselt hat
        if (!_isStreaming || _activeIp != ip)
        {
            StartTunnel(ip);
        }
    }

    public void Unsubscribe(Action<string> frameHandler)
    {
        OnFrameReceived -= frameHandler;
        _subscriberCount--;

        // Wenn keiner mehr zuschaut, Verbindung zum Drucker trennen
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
        _ = Task.Run(() => RunMjpegDecoderAsync(ip, _cts.Token));
        Debug.WriteLine($"[CAMERA] Shared Stream gestartet für: {ip}");
    }

    private async Task RunMjpegDecoderAsync(string ip, CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient();
            using var response = await client.GetAsync($"http://{ip}:8080/stream", HttpCompletionOption.ResponseHeadersRead, ct);
            using var stream = await response.Content.ReadAsStreamAsync(ct);

            var buffer = new byte[65536];
            var imageBuffer = new List<byte>();
            int read;

            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0 && !ct.IsCancellationRequested)
            {
                for (int i = 0; i < read; i++)
                {
                    imageBuffer.Add(buffer[i]);

                    if (imageBuffer.Count > 2 && imageBuffer[imageBuffer.Count - 2] == 0xFF && imageBuffer[imageBuffer.Count - 1] == 0xD9)
                    {
                        int startIndex = -1;
                        for (int j = imageBuffer.Count - 2; j >= 0; j--)
                        {
                            if (imageBuffer[j] == 0xFF && imageBuffer[j + 1] == 0xD8) { startIndex = j; break; }
                        }

                        if (startIndex != -1)
                        {
                            var frame = imageBuffer.Skip(startIndex).ToArray();
                            var base64 = $"data:image/jpeg;base64,{Convert.ToBase64String(frame)}";

                            // Sende das Bild an ALLE Abonnenten gleichzeitig
                            OnFrameReceived?.Invoke(base64);
                        }
                        imageBuffer.Clear();
                    }
                }
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[CAMERA] Stream Error: {ex.Message}"); }
        finally { _isStreaming = false; }
    }

    public void StopTunnel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _isStreaming = false;
        Debug.WriteLine("[CAMERA] Shared Stream gestoppt.");
    }

    public void Dispose() => StopTunnel();


    public async Task<string?> GetSnapshotAsync(string ip)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // 3 Sek Sicherheits-Timeout
        try
        {
            var client = _httpClientFactory.CreateClient();
            // Wir nutzen ResponseHeadersRead, um nicht auf das (nie kommende) Ende zu warten
            using var response = await client.GetAsync($"http://{ip}:8080/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            using var stream = await response.Content.ReadAsStreamAsync(cts.Token);

            var imageBuffer = new List<byte>();
            var readBuffer = new byte[4096];
            int bytesRead;

            // Wir lesen den Stream Stück für Stück, bis wir EINEN Frame haben
            while ((bytesRead = await stream.ReadAsync(readBuffer, 0, readBuffer.Length, cts.Token)) > 0)
            {
                for (int i = 0; i < bytesRead; i++)
                {
                    imageBuffer.Add(readBuffer[i]);

                    // Suchen nach dem Ende eines JPEG-Frames (FF D9)
                    if (imageBuffer.Count > 2 && imageBuffer[^2] == 0xFF && imageBuffer[^1] == 0xD9)
                    {
                        // Jetzt suchen wir den Anfang dieses Frames (FF D8) von hinten
                        int startIndex = -1;
                        for (int j = imageBuffer.Count - 2; j >= 0; j--)
                        {
                            if (imageBuffer[j] == 0xFF && imageBuffer[j + 1] == 0xD8)
                            {
                                startIndex = j;
                                break;
                            }
                        }

                        if (startIndex != -1)
                        {
                            var frame = imageBuffer.Skip(startIndex).ToArray();
                            // Frame gefunden! Wir beenden die Methode und damit auch den Stream (durch 'using')
                            return $"data:image/jpeg;base64,{Convert.ToBase64String(frame)}";
                        }
                    }
                }

                // Sicherheit: Falls der Puffer zu groß wird (kein JPEG gefunden), abbrechen
                if (imageBuffer.Count > 2 * 1024 * 1024) break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SNAPSHOT] Fehler für {ip}: {ex.Message}");
        }

        return null;
    }
}