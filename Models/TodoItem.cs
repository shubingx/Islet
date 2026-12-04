using Islet.ViewModels;

namespace Islet.Models;

/// <summary>
/// One todo. Saved to todos.json by <see cref="Islet.Services.TodoStore"/>; every property that is
/// saved raises PropertyChanged, which is how the store knows to write the file again.
/// </summary>
public sealed class TodoItem : ViewModelBase
{
    private string _text = "";
    private bool _isDone;
    private DateTimeOffset? _completedAt;
    private DateTimeOffset? _due;
    private bool _dueHasTime;

    /// <summary>Stable identity; two todos may have the same text.</summary>
    public string Id { get; init; } = NewId();

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    public string Text
    {
        get => _text;
        set => Set(ref _text, value);
    }

    /// <summary>Ticking it records when; unticking clears that again.</summary>
    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (!Set(ref _isDone, value)) return;
            CompletedAt = value ? DateTimeOffset.Now : null;
        }
    }

    public DateTimeOffset? CompletedAt
    {
        get => _completedAt;
        set => Set(ref _completedAt, value);
    }

    /// <summary>When it's due, as an absolute moment (never "tomorrow"); null when the todo has no time.</summary>
    public DateTimeOffset? Due
    {
        get => _due;
        set => Set(ref _due, value);
    }

    /// <summary>False when only a date was picked; <see cref="Due"/> then holds midnight of that day.</summary>
    public bool DueHasTime
    {
        get => _dueHasTime;
        set => Set(ref _dueHasTime, value);
    }

    public static string NewId() => Guid.NewGuid().ToString("N");
}
