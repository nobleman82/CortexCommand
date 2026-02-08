using System.Text.Json;

namespace CortexCommand.Core.Services
{
    /// <summary>
    /// Basis-Interface für alle Entitäten in Cortex Command.
    /// </summary>
    public interface IEntity
    {
        Guid Id { get; set; }
        DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// Definiert, wie Daten physisch gespeichert werden (Datei oder Browser-Speicher).
    /// </summary>
    public interface IStorageProvider
    {
        Task SaveAsync<T>(string key, List<T> data);
        Task<List<T>> LoadAsync<T>(string key);
    }

    /// <summary>
    /// Der DatabaseService verwaltet CRUD-Operationen basierend auf einem IStorageProvider.
    /// </summary>
    /// <typeparam name="T">Die Entität, die verwaltet werden soll.</typeparam>
    public class DatabaseService<T> where T : class, IEntity
    {
        private readonly IStorageProvider _storageProvider;
        private readonly string _storageKey;
        private List<T> _cache = new();

        public DatabaseService(IStorageProvider storageProvider)
        {
            _storageProvider = storageProvider;
            _storageKey = $"cortex_{typeof(T).Name.ToLower()}s";
        }

        public async Task<List<T>> GetAllAsync()
        {
            if (!_cache.Any())
            {
                _cache = await _storageProvider.LoadAsync<T>(_storageKey);
            }
            return _cache;
        }

        public async Task<T> CreateAsync(T entity)
        {
            entity.Id = Guid.NewGuid();
            entity.CreatedAt = DateTime.UtcNow;

            var data = await GetAllAsync();
            data.Add(entity);

            await _storageProvider.SaveAsync(_storageKey, data);
            return entity;
        }

        public async Task UpdateAsync(T entity)
        {
            var data = await GetAllAsync();
            var index = data.FindIndex(e => e.Id == entity.Id);
            if (index != -1)
            {
                data[index] = entity;
                await _storageProvider.SaveAsync(_storageKey, data);
            }
        }

        public async Task<bool> DeleteAsync(Guid id)
        {
            var data = await GetAllAsync();
            var item = data.FirstOrDefault(e => e.Id == id);
            if (item == null) return false;

            data.Remove(item);
            await _storageProvider.SaveAsync(_storageKey, data);
            return true;
        }
    }

    /// <summary>
    /// Implementierung für den Datei-Speicher (JSON).
    /// Funktioniert auf Ubuntu (Server) und Windows (WPF).
    /// </summary>
    public class ServerFileStorageProvider : IStorageProvider
    {
        private readonly string _basePath;

        public ServerFileStorageProvider()
        {
            _basePath = Path.Combine(Directory.GetCurrentDirectory(), "Data");
            if (!Directory.Exists(_basePath))
            {
                Directory.CreateDirectory(_basePath);
            }
        }

        public async Task SaveAsync<T>(string key, List<T> data)
        {
            var filePath = Path.Combine(_basePath, $"{key}.json");
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(filePath, json);
        }

        public async Task<List<T>> LoadAsync<T>(string key)
        {
            var filePath = Path.Combine(_basePath, $"{key}.json");
            if (!File.Exists(filePath)) return new List<T>();

            try
            {
                var json = await File.ReadAllTextAsync(filePath);
                return JsonSerializer.Deserialize<List<T>>(json) ?? new List<T>();
            }
            catch { return new List<T>(); }
        }
    }

    /// <summary>
    /// Modell für Maschinenkonfigurationen.
    /// </summary>
    public class MachineConfig : IEntity
    {
        public Guid Id { get; set; }
        public DateTime CreatedAt { get; set; }

        public string Name { get; set; } = string.Empty;
        public string IpAddress { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 8080;
        public string MachineType { get; set; } = "CNC"; // CNC, Laser, 3D-Printer
        public string Description { get; set; } = string.Empty;

        // Status (nicht gespeichert, nur zur Laufzeit)
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsOnline { get; set; }
    }
}