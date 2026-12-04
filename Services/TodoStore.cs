using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Islet.Models;

namespace Islet.Services;

/// <summary>
/// Keeps the todo list in %LOCALAPPDATA%\Islet\todos.json. <see cref="Attach"/> fills the list from
/// the file and then watches it: any add, remove or edit is written shortly after, so a burst of
/// changes (ticking several todos) writes the file once.
/// </summary>
public static class TodoStore
{
    public const int CurrentVersion = 1;

    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Islet", "todos.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static ObservableCollection<TodoItem>? _items;
    private static DispatcherTimer? _saveTimer;
    private static bool _dirty;

    /// <summary>Loads the saved todos into <paramref name="items"/> and saves it whenever it changes.</summary>
    public static void Attach(ObservableCollection<TodoItem> items)
    {
        if (_items is not null) throw new InvalidOperationException("TodoStore is already attached.");
        _items = items;

        foreach (var item in Load()) items.Add(item);
        foreach (var item in items) item.PropertyChanged += OnItemChanged;
        items.CollectionChanged += OnCollectionChanged;
    }

    /// <summary>Writes pending changes now (called on exit).</summary>
    public static void Flush()
    {
        _saveTimer?.Stop();
        if (!_dirty || _items is null) return;
        _dirty = false;

        var file = new TodoFile
        {
            Version = CurrentVersion,
            Items = _items.Select(ToRecord).ToList(),
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, Json));
            File.Move(tmp, FilePath, overwrite: true);   // never leave a half-written file behind
        }
        catch (Exception ex)
        {
            App.Log($"待辦儲存失敗：{ex.Message}");
        }
    }

    private static void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (TodoItem item in e.OldItems) item.PropertyChanged -= OnItemChanged;
        if (e.NewItems is not null)
            foreach (TodoItem item in e.NewItems) item.PropertyChanged += OnItemChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset && _items is not null)
            foreach (var item in _items)
            {
                item.PropertyChanged -= OnItemChanged;   // avoid subscribing twice
                item.PropertyChanged += OnItemChanged;
            }
        ScheduleSave();
    }

    private static void OnItemChanged(object? sender, PropertyChangedEventArgs e) => ScheduleSave();

    private static void ScheduleSave()
    {
        _dirty = true;
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _saveTimer.Tick += (_, _) => Flush();
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static List<TodoItem> Load()
    {
        if (!File.Exists(FilePath)) return new List<TodoItem>();

        TodoFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TodoFile>(File.ReadAllText(FilePath), Json);
        }
        catch (Exception ex)
        {
            // Keep the broken file so nothing is lost, and start from an empty list.
            string kept = SetAsideCorrupt();
            App.Log($"待辦讀取失敗，原檔已改名為 {kept}：{ex.Message}");
            return new List<TodoItem>();
        }

        if (file?.Version > CurrentVersion)
            App.Log($"todos.json 來自較新版本（version {file.Version}），將以 version {CurrentVersion} 讀取與儲存。");

        var items = new List<TodoItem>();
        var seenIds = new HashSet<string>();
        foreach (var record in file?.Items ?? new List<TodoRecord>())
        {
            if (record is null || string.IsNullOrWhiteSpace(record.Text)) continue;
            var item = FromRecord(record, seenIds);
            seenIds.Add(item.Id);
            items.Add(item);
        }
        return items;
    }

    /// <summary>Renames todos.json to todos.corrupt.json (or a dated name if that exists); returns the new name.</summary>
    private static string SetAsideCorrupt()
    {
        try
        {
            string dir = Path.GetDirectoryName(FilePath)!;
            string target = Path.Combine(dir, "todos.corrupt.json");
            if (File.Exists(target))
                target = Path.Combine(dir, $"todos.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Move(FilePath, target);
            return Path.GetFileName(target);
        }
        catch (Exception ex)
        {
            App.Log($"無法改名損壞的 todos.json：{ex.Message}");
            return "(改名失敗)";
        }
    }

    private static TodoItem FromRecord(TodoRecord r, HashSet<string> seenIds)
    {
        string id = string.IsNullOrWhiteSpace(r.Id) || seenIds.Contains(r.Id) ? TodoItem.NewId() : r.Id;
        var item = new TodoItem
        {
            Id = id,
            CreatedAt = r.CreatedAt ?? DateTimeOffset.Now,
            Text = r.Text!.Trim(),
            Due = r.Due,
            DueHasTime = r.Due is not null && r.DueHasTime,
        };
        // Set IsDone first (it stamps CompletedAt with "now"), then restore the saved time.
        item.IsDone = r.Done;
        item.CompletedAt = r.Done ? r.CompletedAt ?? item.CreatedAt : null;
        return item;
    }

    private static TodoRecord ToRecord(TodoItem item) => new()
    {
        Id = item.Id,
        Text = item.Text,
        Done = item.IsDone,
        CreatedAt = item.CreatedAt,
        CompletedAt = item.CompletedAt,
        Due = item.Due,
        DueHasTime = item.Due is not null && item.DueHasTime,
    };

    // ---- File format (todos.json) ----------------------------------------------
    // Unknown fields are ignored and missing ones get defaults, so fields can be added later
    // without breaking older files.

    private sealed class TodoFile
    {
        public int Version { get; set; } = CurrentVersion;
        public List<TodoRecord>? Items { get; set; }
    }

    private sealed class TodoRecord
    {
        public string? Id { get; set; }
        public string? Text { get; set; }
        public bool Done { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public DateTimeOffset? Due { get; set; }
        public bool DueHasTime { get; set; }
    }
}
